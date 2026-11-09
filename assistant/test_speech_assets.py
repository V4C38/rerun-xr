import base64
import hashlib
import json
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
from pathlib import Path

from assistant.broker import Broker, serve
from assistant.errors import BrokerError
from assistant.speech_assets import SpeechPack


class SpeechAssetsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.payload = bytes(range(256)) * 2100
        (self.root / 'voice.onnx').write_bytes(self.payload)
        self.manifest = {'format': 'rerun-xr-speech-pack/1', 'runtime_version': '2.0.1',
                         'files': [{'path': 'voice.onnx', 'bytes': len(self.payload),
                                    'sha256': hashlib.sha256(self.payload).hexdigest()}]}
        self.write_manifest()

    def write_manifest(self):
        (self.root / 'manifest.json').write_text(json.dumps(self.manifest))

    def test_current_g2p_and_rollback_runtime_manifests(self):
        for version in ('1.13.8', '2.0.1'):
            with self.subTest(version=version):
                self.manifest['runtime_version'] = version
                self.write_manifest()
                self.assertEqual(set(SpeechPack(self.root).files), {'voice.onnx'})
        for version in ('unknown', None, ['1.13.8']):
            with self.subTest(version=version):
                self.manifest['runtime_version'] = version
                self.write_manifest()
                with self.assertRaises(ValueError):
                    SpeechPack(self.root)

    def test_large_selected_model_budget_and_early_excess_rejection(self):
        gib = 1024 ** 3
        self.assertEqual(SpeechPack.inventory_bytes([{'bytes': gib}, {'bytes': gib}]), 2 * gib)
        self.assertGreater(SpeechPack.inventory_bytes([{'bytes': 800 * 1024 ** 2}, {'bytes': 400 * 1024 ** 2}]), gib)
        for rows in ([{'bytes': gib + 1}], [{'bytes': gib}, {'bytes': gib}, {'bytes': 1}], [{'bytes': True}], [{'bytes': 0}]):
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                SpeechPack.inventory_bytes(rows)
        # No model files exist: an excessive manifest must fail before filesystem
        # lookup/hash work, while an admissible one still requires real assets.
        self.manifest['files'] = [{'path': 'missing', 'bytes': gib + 1, 'sha256': '0' * 64}]
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, 'asset size'):
            SpeechPack(self.root)

    def test_pinned_manifest_and_bounded_exact_chunks(self):
        pack = SpeechPack(self.root)
        metadata = pack.query({'operation': 'manifest'})
        self.assertEqual(hashlib.sha256(base64.b64decode(metadata['manifest_base64'])).hexdigest(), metadata['sha256'])
        actual = bytearray()
        while len(actual) < len(self.payload):
            part = pack.query({'operation': 'chunk', 'path': 'voice.onnx', 'offset': len(actual), 'limit': pack.MAX_CHUNK})
            self.assertEqual(part['offset'], len(actual))
            self.assertEqual(part['total_bytes'], len(self.payload))
            actual.extend(base64.b64decode(part['bytes_base64']))
        self.assertEqual(actual, self.payload)

    def test_arbitrary_paths_ranges_and_modified_assets_are_rejected(self):
        pack = SpeechPack(self.root)
        for path in ('../voice.onnx', '/etc/passwd', 'missing', 'voice.onnx?other'):
            with self.subTest(path=path), self.assertRaises(BrokerError):
                pack.query({'operation': 'chunk', 'path': path, 'offset': 0, 'limit': 4})
        for offset, limit in ((-1, 1), (len(self.payload), 1), (True, 1), (0, True), (0, 0), (0, pack.MAX_CHUNK+1)):
            with self.subTest(offset=offset, limit=limit), self.assertRaises(BrokerError):
                pack.query({'operation': 'chunk', 'path': 'voice.onnx', 'offset': offset, 'limit': limit})
        (self.root / 'voice.onnx').write_bytes(b'changed')
        with self.assertRaises(BrokerError):
            pack.query({'operation': 'chunk', 'path': 'voice.onnx', 'offset': 0, 'limit': 4})

    def test_inventory_integrity_duplicate_and_traversal_rejected(self):
        for change in ('corrupt', 'duplicate', 'traversal'):
            with self.subTest(change=change):
                original = json.loads(json.dumps(self.manifest))
                if change == 'corrupt': self.manifest['files'][0]['sha256'] = '0' * 64
                if change == 'duplicate': self.manifest['files'].append(dict(self.manifest['files'][0]))
                if change == 'traversal': self.manifest['files'][0]['path'] = '../voice.onnx'
                self.write_manifest()
                with self.assertRaises(ValueError): SpeechPack(self.root)
                self.manifest = original

    def test_real_http_uses_authorization_and_never_needs_model_key(self):
        broker = Broker('x' * 32, '', speech_pack=SpeechPack(self.root))
        server = serve(broker, port=0)
        thread = threading.Thread(target=server.serve_forever, daemon=True); thread.start()
        try:
            endpoint = 'http://127.0.0.1:' + str(server.server_port) + '/v1/assistant/speech'
            body = json.dumps({'operation': 'chunk', 'path': 'voice.onnx', 'offset': 3, 'limit': 17}).encode()
            request = urllib.request.Request(endpoint, data=body)
            with self.assertRaises(urllib.error.HTTPError) as found:
                urllib.request.urlopen(request)
            with found.exception as response: self.assertEqual(response.code, 401)
            request.add_header('Authorization', 'Bearer ' + 'x' * 32)
            with urllib.request.urlopen(request) as response:
                self.assertEqual(base64.b64decode(json.load(response)['bytes_base64']), self.payload[3:20])
        finally:
            server.shutdown(); server.server_close(); thread.join(timeout=2)
