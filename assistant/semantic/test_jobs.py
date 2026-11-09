"""Native descriptor to real semantic bundle to authenticated query registration."""
import tempfile
import threading
import unittest
from pathlib import Path

from assistant.queries import RecordingQueries
from .jobs import SemanticJobs
from .package import canonical, digest, parse_json, SemanticError
from .test_semantic import fixture


class JobsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.package = self.root / "package"
        fixture(self.package)
        self.source = self.root / "original.rrd"
        self.source.write_bytes(b"original admitted fixture source bytes")
        manifest = parse_json((self.package / "manifest.json").read_bytes())
        manifest["source_sha256"] = digest(self.source)
        (self.package / "manifest.json").write_bytes(canonical(manifest))
        self.identity = digest(self.package / "manifest.json")
        self.directory = self.root / ".semantic-jobs"
        self.directory.mkdir()
        self.job = self.directory / (self.identity + ".json")
        self.descriptor = dict(format="rerun-xr-semantic-job/1", job_id=self.identity,
            package_path=str(self.package), source_path=str(self.source),
            source_sha256=digest(self.source), replay_manifest_sha256=self.identity,
            store_id=manifest["store_id"], preview_admission=False)
        self.job.write_bytes(canonical(self.descriptor))
        self.queries = RecordingQueries()
        self.worker = SemanticJobs([self.directory], [self.root], self.queries)

    def tearDown(self):
        self.worker.close()
        self.temporary.cleanup()

    def test_automatic_prepare_register_recover_without_source_mutation(self):
        source_hash = digest(self.source)
        result = self.worker.scan_once()
        self.assertEqual(result[0]["status"], "available")
        self.assertEqual(result[0]["semantic_status"], "partial")
        local = result[0]['local_knowledge']
        self.assertEqual(local['status'], 'available')
        self.assertEqual(digest(Path(local['path'])), local['sha256'])
        portable = parse_json(Path(local['path']).read_bytes())
        self.assertEqual(portable['binding']['replay_manifest_sha256'], self.identity)
        self.assertEqual(portable['semantic_revision'], result[0]['semantic_manifest_sha256'])
        self.assertEqual(self.worker.scan_once(), [])
        request = {"context": dict(source_generation=1, intent_revision=1, turn_id=1, focus_revision=1),
                   "operation": "recordings", "arguments": {}}
        self.assertEqual(self.queries.query(request)["result"]["recordings"], ["rec-" + self.identity[:32]])
        other = SemanticJobs([self.directory], [self.root], self.queries)
        self.assertEqual(other.scan_once()[0]["status"], "available")
        self.assertEqual(digest(self.source), source_hash)
        self.assertEqual(digest(self.package / "manifest.json"), self.identity)
        self.assertEqual(len(list(self.directory.glob("*.status.json"))), 1)

    def test_source_mismatch_never_registers(self):
        self.source.write_bytes(b"replaced source")
        result = self.worker.scan_once()[0]
        self.assertEqual(result["status"], "failed")
        self.assertEqual(result["error"]["code"], "source_mismatch")
        self.assertFalse((self.root / "semantics" / self.identity).exists())

    def test_explicit_roots_and_descriptor_binding_are_enforced(self):
        self.worker.allowed_roots = (self.package,)
        with self.assertRaises(SemanticError) as error:
            self.worker.process(self.job)
        self.assertEqual(error.exception.code, "path_not_allowed")
        self.worker.allowed_roots = (self.root,)
        self.descriptor["store_id"] = "different recording"
        self.job.write_bytes(canonical(self.descriptor))
        with self.assertRaises(SemanticError) as error:
            self.worker.process(self.job)
        self.assertEqual(error.exception.code, "source_mismatch")

    def test_worker_observes_new_jobs_while_serving(self):
        self.worker.interval = 0.01
        event = threading.Event()
        original = self.queries.register
        def register(*args, **kwargs):
            original(*args, **kwargs)
            event.set()
        self.queries.register = register
        self.worker.start()
        self.assertTrue(event.wait(5))
        self.worker.close()
        self.assertFalse(self.worker.thread.is_alive())

    def test_malformed_query_type_returns_a_typed_error(self):
        from assistant.errors import BrokerError
        context = dict(source_generation=1, intent_revision=1, turn_id=1, focus_revision=1)
        for operation in ([], {}, None, 3):
            with self.subTest(operation=operation), self.assertRaises(BrokerError):
                self.queries.query(dict(context=context, operation=operation, recording_id="unprepared", arguments={}))

    def test_unprepared_source_has_actionable_status(self):
        context = dict(source_generation=1, intent_revision=1, turn_id=1, focus_revision=1)
        result = self.queries.query(dict(context=context, operation="preparation_status", recording_id="unprepared", arguments={}))
        self.assertEqual(result["result"]["code"], "semantic_preparation_required")
        self.assertIn("rerun-xr-prepare export", result["result"]["action"])


if __name__ == "__main__":
    unittest.main()
