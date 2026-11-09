import tempfile
import unittest
from pathlib import Path

from assistant.broker import Broker, BrokerError
from assistant.queries import RecordingQueries
from assistant.semantic import prepare_semantics
from assistant.semantic.test_semantic import fixture


class QueryBoundaryTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        root = Path(self.temporary.name)
        self.package, self.bundle = root / 'package', root / 'semantic'
        fixture(self.package)
        prepare_semantics(self.package, self.bundle)
        self.queries = RecordingQueries()
        self.queries.register('recording', self.bundle, self.package)
        self.context = dict(source_generation=1, intent_revision=2, turn_id=3, focus_revision=4)
        self.broker = Broker('x' * 32, '', queries=self.queries)

    def tearDown(self):
        self.temporary.cleanup()

    def request(self, operation, arguments=None, recording='recording'):
        return self.broker.query('Bearer ' + 'x' * 32, dict(
            context=self.context, recording_id=recording, operation=operation, arguments=arguments or {}))

    def test_queries_work_without_model_key_and_remain_source_bound(self):
        result = self.request('catalog')
        binding = result['result']['binding']
        self.assertEqual(binding['source_sha256'], 'a' * 64)
        self.assertEqual(binding['store_id'], 'Recording:test:original')
        streams = self.request('measurement_streams')['result']
        self.assertEqual(streams['binding'], binding)
        self.assertEqual(len(streams['semantic_revision']), 64)
        rows = self.request('query_measurements', {'stream_ref': streams['streams'][0]['ref']})['result']
        self.assertEqual(rows['rows'][0]['time'], '1792330200551222000')
        self.assertEqual(rows['rows'][0]['values'], [1.0])
        self.assertEqual(rows['rows'][1]['values'], [2.0])

    def test_registration_does_not_grant_other_source_access(self):
        with self.assertRaises(BrokerError) as found:
            self.request('catalog', recording='other')
        self.assertEqual(found.exception.code, 'recording_not_registered')
        with self.assertRaises(ValueError):
            self.queries.register('recording', self.bundle, self.package)

    def test_only_closed_query_operations_are_allowed(self):
        for operation, arguments in [('execute_sql', {'sql': 'DROP TABLE objects'}),
                                     ('catalog', {'path': '/etc/passwd'}), ('inspect', {})]:
            with self.subTest(operation=operation), self.assertRaises(BrokerError):
                self.request(operation, arguments)

    def test_query_authentication_is_required(self):
        with self.assertRaises(BrokerError) as found:
            self.broker.query('wrong', {})
        self.assertEqual(found.exception.status, 401)


if __name__ == '__main__':
    unittest.main()
