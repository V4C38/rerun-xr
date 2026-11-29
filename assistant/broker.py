"""Authenticated, bounded OpenAI Responses adapter. Provider credentials stay on the host."""
from __future__ import annotations

import argparse
import hmac
import json
import os
from pathlib import Path
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from assistant.errors import BrokerError
from assistant.credentials import load_api_key

MAX_BODY = 2 * 1024 * 1024
MAX_TOOLS = 64  # Matches the client-owned AssistantToolCatalog bound.
MODELS = frozenset(('gpt-6.1-sol', 'gpt-6-astra'))
INSTRUCTIONS = Path(__file__).with_name('system-prompt.txt').read_text(encoding='utf-8')



def validate_request(value):
    if not isinstance(value, dict) or set(value) - {'model', 'input', 'tools', 'context'}:
        raise BrokerError('invalid_request')
    model = value.get('model', 'gpt-6.1-sol')
    if not isinstance(model, str) or model not in MODELS:
        raise BrokerError('unsupported_model')
    context = value.get('context')
    if not isinstance(context, dict):
        raise BrokerError('missing_context')
    for key in ('source_generation', 'intent_revision', 'turn_id', 'focus_revision'):
        if type(context.get(key)) is not int or not 0 <= context[key] <= 2**63 - 1:
            raise BrokerError('invalid_context')
    inputs, tools = value.get('input'), value.get('tools', [])
    if not isinstance(inputs, list) or not 1 <= len(inputs) <= 128:
        raise BrokerError('invalid_input')
    if not isinstance(tools, list) or len(tools) > MAX_TOOLS:
        raise BrokerError('invalid_tools')
    for item in inputs:
        if not isinstance(item, dict) or item.get('role') in ('system', 'developer'):
            raise BrokerError('invalid_input_item')
        if item.get('type') not in (None, 'message', 'function_call', 'function_call_output', 'reasoning'):
            raise BrokerError('unsupported_input_item')
    for tool in tools:
        if not isinstance(tool, dict) or tool.get('type') != 'function':
            raise BrokerError('unsupported_tool')
        name = tool.get('name', '')
        if not isinstance(name, str) or not name.startswith('xr_') or len(name) > 64:
            raise BrokerError('invalid_tool_name')
    return dict(model=model, instructions=INSTRUCTIONS, input=inputs, tools=tools,
                store=False, max_output_tokens=4096, reasoning={'effort': 'low'}, include=['reasoning.encrypted_content'])


def openai_response(payload, api_key):
    request = urllib.request.Request('https://api.openai.com/v1/responses',
        data=json.dumps(payload, allow_nan=False).encode(),
        headers={'Authorization': 'Bearer ' + api_key, 'Content-Type': 'application/json'})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            raw = response.read(MAX_BODY + 1)
    except urllib.error.HTTPError as error:
        status = error.code
        # Only closed, typed reasons cross the broker boundary. Provider messages,
        # request headers and arbitrary error strings may contain credential data.
        reasons = {400: 'provider_invalid_request', 401: 'provider_authentication_failed',
                   403: 'provider_permission_denied', 404: 'provider_model_not_available',
                   429: 'provider_rate_limited'}
        code = reasons.get(status, 'provider_unavailable')
        with error:
            try:
                reason = json.loads(error.read(8192)).get('error', {}).get('code')
                code = {'insufficient_quota': 'provider_quota_exceeded',
                        'unsupported_country_region_territory': 'provider_region_restricted'}.get(reason, code)
            except (ValueError, AttributeError, TypeError, OSError):
                pass
        failure = BrokerError(code, 429 if status == 429 else 502)
        failure.provider_status = status
        raise failure from None
    except (urllib.error.URLError, TimeoutError):
        raise BrokerError('model_unavailable', 502) from None
    if len(raw) > MAX_BODY:
        raise BrokerError('model_response_too_large', 502)
    try:
        result = json.loads(raw)
        if not isinstance(result, dict) or not isinstance(result.get('output'), list):
            raise ValueError()
        return result
    except (ValueError, UnicodeError):
        raise BrokerError('invalid_model_response', 502) from None


class Broker:
    def __init__(self, token, api_key, transport=openai_response, queries=None, speech_pack=None):
        if not isinstance(token, str) or len(token) < 32:
            raise ValueError('Broker token must contain at least 32 characters')
        self.token, self.api_key, self.transport = token, api_key, transport
        self.lock = threading.Lock()
        self.active = threading.BoundedSemaphore(2)
        self.requests = []
        self.queries = queries
        self.speech_pack = speech_pack

    def authorize(self, authorization):
        expected = ('Bearer ' + self.token).encode()
        if not isinstance(authorization, str) or not hmac.compare_digest(authorization.encode(), expected):
            raise BrokerError('unauthorized', 401)

    def query(self, authorization, value):
        self.authorize(authorization)
        if self.queries is None:
            raise BrokerError('recordings_not_configured', 503)
        if not self.active.acquire(blocking=False):
            raise BrokerError('busy', 429)
        try:
            return self.queries.query(value)
        finally:
            self.active.release()

    def speech(self, authorization, value):
        self.authorize(authorization)
        if self.speech_pack is None:
            raise BrokerError('speech_pack_not_configured', 503)
        if not self.active.acquire(blocking=False):
            raise BrokerError('busy', 429)
        try:
            return self.speech_pack.query(value)
        finally:
            self.active.release()

    def respond(self, authorization, value):
        self.authorize(authorization)
        payload = validate_request(value)
        if not self.api_key:
            raise BrokerError('model_not_configured', 503)
        with self.lock:
            now = time.monotonic()
            self.requests = [t for t in self.requests if now - t < 60]
            if len(self.requests) >= 30:
                raise BrokerError('rate_limited', 429)
            self.requests.append(now)
        if not self.active.acquire(blocking=False):
            raise BrokerError('busy', 429)
        try:
            result = self.transport(payload, self.api_key)
            return {'context': value['context'], 'response': result}
        finally:
            self.active.release()


def serve(broker, host='127.0.0.1', port=9890):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_args):
            pass

        def do_POST(self):
            try:
                if self.path not in ('/v1/assistant/responses', '/v1/assistant/query', '/v1/assistant/speech'):
                    raise BrokerError('not_found', 404)
                try:
                    size = int(self.headers.get('Content-Length', '0'))
                except ValueError:
                    raise BrokerError('invalid_length') from None
                if not 0 < size <= MAX_BODY or self.headers.get('Transfer-Encoding'):
                    raise BrokerError('invalid_length', 413)
                self.connection.settimeout(10)
                raw = self.rfile.read(size)
                if len(raw) != size:
                    raise BrokerError('incomplete_request')
                operation = {'/v1/assistant/query': broker.query, '/v1/assistant/speech': broker.speech}.get(self.path, broker.respond)
                result = operation(self.headers.get('Authorization'), json.loads(raw))
                status = 200
            except BrokerError as error:
                status, result = error.status, {'error': error.code}
                if getattr(error, 'provider_status', None) is not None:
                    result['provider_status'] = error.provider_status
            except (ValueError, UnicodeError, TimeoutError, OSError):
                status, result = 400, {'error': 'invalid_request'}
            try:
                data = bytearray()
                for chunk in json.JSONEncoder(allow_nan=False).iterencode(result):
                    encoded = chunk.encode()
                    if len(data) + len(encoded) > MAX_BODY:
                        status, data = 502, b'{"error":"response_too_large"}'
                        break
                    data.extend(encoded)
            except (ValueError, TypeError):
                status, data = 502, b'{"error":"invalid_service_response"}'
            self.send_response(status)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(data)))
            self.send_header('Cache-Control', 'no-store')
            self.end_headers()
            self.wfile.write(data)
    return ThreadingHTTPServer((host, port), Handler)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--port', type=int, default=9890)
    parser.add_argument('--recording', nargs=3, action='append', default=[], metavar=('ID', 'SEMANTIC_BUNDLE', 'PLAYBACK_PACKAGE'))
    parser.add_argument('--semantic-jobs', action='append', default=[], metavar='DIRECTORY', help='Consume native preparation job descriptors in this trusted directory')
    parser.add_argument('--semantic-allow-root', action='append', default=[], metavar='DIRECTORY', help='Explicit allowed package/source input root for semantic jobs')
    parser.add_argument('--semantic-preparer', metavar='EXECUTABLE', help='Explicit trusted native preparer for source frame trajectory specialists')
    parser.add_argument('--speech-pack', metavar='DIRECTORY', help='Serve a verified, inventoried local speech pack to paired clients')
    args = parser.parse_args()
    from assistant.queries import RecordingQueries
    queries = RecordingQueries()
    for identity, bundle, package in args.recording:
        queries.register(identity, bundle, package)
    from assistant.speech_assets import SpeechPack
    speech_pack = SpeechPack(args.speech_pack) if args.speech_pack else None
    broker = Broker(os.environ.get('RERUN_XR_ASSISTANT_TOKEN', ''), load_api_key(), queries=queries, speech_pack=speech_pack)
    worker = None
    if args.semantic_jobs:
        from assistant.semantic.jobs import SemanticJobs
        worker = SemanticJobs(args.semantic_jobs, args.semantic_allow_root, queries, preparer=args.semantic_preparer)
        worker.start()
    try:
        with serve(broker, port=args.port) as server:
            server.serve_forever()
    finally:
        if worker:
            worker.close()


if __name__ == '__main__':
    main()
