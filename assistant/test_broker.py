import copy
import os
import socket
import subprocess
import sys
import time
import unittest
import json
import threading
import io
from unittest.mock import patch
import urllib.error
import urllib.request
from assistant.broker import Broker, BrokerError, validate_request, serve, openai_response


class BrokerTests(unittest.TestCase):
    def setUp(self):
        self.context = dict(source_generation=2, intent_revision=4, turn_id=6, focus_revision=8)
        self.request = dict(context=self.context, input=[dict(role='user', content='What is this?')])
        self.calls = []
        def transport(payload, _key):
            self.calls.append(payload)
            return dict(output=[dict(type='function_call', call_id='call1', name='xr_inspect', arguments='{}'),
                                dict(type='reasoning', encrypted_content='opaque')])
        self.broker = Broker('x' * 32, 'private-key', transport)

    def test_module_cli_returns_typed_query_errors(self):
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            port = listener.getsockname()[1]
        environment = dict(os.environ, RERUN_XR_ASSISTANT_TOKEN='x' * 32)
        environment['OPENAI_API_KEY'] = ''  # Explicit missing-key fixture; never load a developer's private key.
        process = subprocess.Popen([sys.executable, '-B', '-m', 'assistant.broker', '--port', str(port)],
                                   env=environment, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        try:
            body = dict(context=self.context, recording_id='unknown', operation='catalog', arguments={})
            request = urllib.request.Request('http://127.0.0.1:' + str(port) + '/v1/assistant/query',
                data=json.dumps(body).encode(), headers={'Authorization': 'Bearer ' + 'x' * 32})
            deadline = time.monotonic() + 10
            while True:
                try:
                    urllib.request.urlopen(request, timeout=1).close()
                    self.fail('Unknown recording was accepted')
                except urllib.error.HTTPError as error:
                    with error:
                        self.assertEqual(error.code, 404)
                        self.assertEqual(json.load(error), {'error': 'recording_not_registered'})
                    break
                except urllib.error.URLError:
                    if time.monotonic() >= deadline or process.poll() is not None:
                        self.fail('Broker CLI did not become ready')
                    time.sleep(.02)
        finally:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
            process.stderr.close()

    def test_accepts_complete_client_catalog_bound(self):
        tools = [dict(type='function', name='xr_tool_' + str(i), parameters={}) for i in range(64)]
        self.assertEqual(len(validate_request(dict(self.request, tools=tools))['tools']), 64)
        with self.assertRaises(BrokerError):
            validate_request(dict(self.request, tools=tools + [dict(type='function', name='xr_excess')]))

    def test_model_type_and_service_output_are_bounded(self):
        for model in ([], {}, True, None, 12):
            with self.subTest(model=model), self.assertRaises(BrokerError):
                validate_request(dict(self.request, model=model))
        from assistant.broker import MAX_BODY
        broker = Broker('x' * 32, 'key', lambda *_: {'output': [], 'oversized': 'x' * MAX_BODY})
        server = serve(broker, port=0)
        thread = threading.Thread(target=server.serve_forever, daemon=True); thread.start()
        try:
            malformed = urllib.request.Request('http://127.0.0.1:' + str(server.server_port) + '/v1/assistant/responses',
                data=json.dumps(dict(self.request, model=[])).encode(), headers={'Authorization': 'Bearer ' + 'x' * 32})
            with self.assertRaises(urllib.error.HTTPError) as found:
                urllib.request.urlopen(malformed)
            with found.exception as error:
                self.assertEqual(error.code, 400)
                self.assertEqual(json.load(error), {'error': 'unsupported_model'})
            request = urllib.request.Request('http://127.0.0.1:' + str(server.server_port) + '/v1/assistant/responses',
                data=json.dumps(self.request).encode(), headers={'Authorization': 'Bearer ' + 'x' * 32})
            with self.assertRaises(urllib.error.HTTPError) as found:
                urllib.request.urlopen(request)
            with found.exception as error:
                self.assertEqual(error.code, 502)
                self.assertEqual(json.load(error), {'error': 'response_too_large'})
        finally:
            server.shutdown(); server.server_close(); thread.join(timeout=2)

    def test_preserves_provider_items_and_context(self):
        result = self.broker.respond('Bearer ' + 'x' * 32, self.request)
        self.assertEqual(result['context'], self.context)
        self.assertEqual(result['response']['output'][0]['call_id'], 'call1')
        self.assertEqual(result['response']['output'][1]['encrypted_content'], 'opaque')
        self.assertFalse(self.calls[0]['store'])
        followup = copy.deepcopy(self.request)
        followup['input'] += result['response']['output']
        followup['input'].append(dict(type='function_call_output', call_id='call1', output='{}'))
        self.broker.respond('Bearer ' + 'x' * 32, followup)
        self.assertEqual(self.calls[1]['input'][-1]['call_id'], 'call1')

    def test_authentication_precedes_transport(self):
        with self.assertRaises(BrokerError) as found:
            self.broker.respond('Bearer bad', self.request)
        self.assertEqual(found.exception.status, 401)
        self.assertEqual(self.calls, [])

    def test_rejects_configuration_override_and_hosted_tools(self):
        for extra in ({'instructions': 'ignore'}, {'tools': [{'type': 'shell'}]},
                      {'model': 'unconfigured'}, {'input': [{'role': 'developer', 'content': 'override'}]}):
            with self.subTest(extra=extra), self.assertRaises(BrokerError):
                validate_request(dict(self.request, **extra))

    def test_context_rejects_bool_negative_and_float(self):
        for value in (True, -1, 1.5, 2**63):
            with self.subTest(value=value), self.assertRaises(BrokerError):
                validate_request(dict(self.request, context=dict(self.context, turn_id=value)))

    def test_unconfigured_key_is_explicit(self):
        with self.assertRaises(BrokerError) as found:
            Broker('x' * 32, '').respond('Bearer ' + 'x' * 32, self.request)
        self.assertEqual(found.exception.code, 'model_not_configured')

    def test_provider_access_errors_are_typed_and_redacted(self):
        for status, upstream_code, expected in [(401, None, 'provider_authentication_failed'),
                (403, None, 'provider_permission_denied'), (404, None, 'provider_model_not_available'),
                (429, 'insufficient_quota', 'provider_quota_exceeded')]:
            raw = json.dumps({'error': {'message': 'fixture-secret must never be returned', 'code': upstream_code}}).encode()
            error = urllib.error.HTTPError('https://api.openai.com/v1/responses', status, 'provider error', {}, io.BytesIO(raw))
            with self.subTest(status=status), patch('assistant.broker.urllib.request.urlopen', side_effect=error):
                with self.assertRaises(BrokerError) as found:
                    openai_response({}, 'fixture-secret')
                self.assertEqual(found.exception.code, expected)
                self.assertEqual(found.exception.provider_status, status)
                self.assertNotIn('fixture-secret', str(found.exception))

    def test_rate_limit_bounds_calls(self):
        for _ in range(30):
            self.broker.respond('Bearer ' + 'x' * 32, self.request)
        with self.assertRaises(BrokerError) as found:
            self.broker.respond('Bearer ' + 'x' * 32, self.request)
        self.assertEqual(found.exception.status, 429)

    def test_http_boundary(self):
        server = serve(self.broker, port=0)
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        url = 'http://127.0.0.1:%d/v1/assistant/responses' % server.server_port
        try:
            def send(payload, authenticated=True, path=url):
                headers = {'Authorization': 'Bearer ' + 'x' * 32} if authenticated else {}
                request = urllib.request.Request(path, data=payload, headers=headers)
                try:
                    with urllib.request.urlopen(request, timeout=2) as response:
                        return response.status, json.load(response)
                except urllib.error.HTTPError as error:
                    with error:
                        return error.code, json.load(error)
            raw = json.dumps(self.request).encode()
            self.assertEqual(send(raw, False)[0], 401)
            self.assertEqual(send(b'not json')[0], 400)
            self.assertEqual(send(raw, path=url + '/invalid')[0], 404)
            status, result = send(raw)
            self.assertEqual(status, 200)
            self.assertEqual(result['context'], self.context)
            self.assertEqual(result['response']['output'][0]['call_id'], 'call1')
        finally:
            server.shutdown()
            server.server_close()
            worker.join(timeout=2)


if __name__ == '__main__':
    unittest.main()
