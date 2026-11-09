"""Actual extension paths, source bindings, and the closed model-request boundary."""
from dataclasses import dataclass
from pathlib import Path
import tempfile
import unittest

from assistant.broker import Broker
from assistant.errors import BrokerError
from assistant.queries import RecordingQueries
from .analysis import AnalysisOperator, default_operators, observations
from .bundle import SemanticStore, prepare_semantics, _coverage, _ref, _text
from .package import SemanticError, canonical, parse_json
from .preparation_specialists import default_specialists
from .test_semantic import fixture


@dataclass(frozen=True)
class TimelineOverview:
    """Independent specialist derives evidence from original package metadata."""
    name: str = "timeline_overview"

    def prepare(self, context, enabled):
        if enabled is not True:
            raise SemanticError("invalid_specialist_input", "Expected explicit overview admission")
        timeline = context.package.timelines[0]
        ref = _ref("clock_overview", context.package.source_sha, context.package.store_id, timeline["name"])
        properties = {"source_sha256": context.package.source_sha,
                      "range": timeline["range"], "time_type": timeline["time_type"]}
        context.database.execute("INSERT INTO evidence VALUES(?,?,?,?)", (ref, "source_clock_overview",
                                 _text({"path": "metadata/recording.json"}), _text(properties)))
        _coverage(context.database, "source_clock_overview", "available", "Original declared clock extent", [ref])


def source_change(store, spec):
    """A new trusted operator uses exact observations and retains its evidence."""
    _, rows = observations(store, spec["stream_ref"], spec)
    usable = [row for row in rows if row["value"] == row["value"]]
    return {"ok": True, "binding": store._binding(), "operation": spec["operation"],
            "change": usable[-1]["value"] - usable[0]["value"],
            "source_rows": [usable[0]["row_id"], usable[-1]["row_id"]],
            "source_times": [usable[0]["time"], usable[-1]["time"]]}


class RegistryTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.package, self.bundle = self.root / "package", self.root / "semantic"
        self.lo, self.hi = fixture(self.package)

    def tearDown(self):
        self.temporary.cleanup()

    def test_specialist_extension_publishes_original_clock_evidence_without_core_dispatch_change(self):
        registry = default_specialists().extended(TimelineOverview(), revision="clock-overview/1")
        prepare_semantics(self.package, self.bundle, specialist_registry=registry,
                          specialist_inputs={"timeline_overview": True})
        with SemanticStore(self.bundle, self.package) as store:
            capability = next(c for c in store.coverage()["capabilities"] if c["capability"] == "source_clock_overview")
            evidence = store.inspect(capability["evidence"][0])["evidence"]
            self.assertEqual(evidence["properties"]["range"], [str(self.lo), str(self.hi)])
            self.assertEqual(evidence["properties"]["source_sha256"], store._binding()["source_sha256"])
        self.assertIsNone(default_specialists().get("timeline_overview"))

    def test_new_operator_runs_through_authenticated_query_with_exact_recorded_evidence(self):
        prepare_semantics(self.package, self.bundle)
        operator = AnalysisOperator("source_change", frozenset({"stream_ref", "start", "end"}), source_change, revision="delta/1")
        registry = default_operators().extended(operator, revision="source-change/1")
        queries = RecordingQueries(analysis_registry=registry)
        queries.register("recording", self.bundle, self.package)
        broker = Broker("x" * 32, "", queries=queries)
        context = dict(source_generation=1, intent_revision=2, turn_id=3, focus_revision=4)
        with SemanticStore(self.bundle, self.package) as store:
            stream = store.measurement_streams()["streams"][0]["ref"]
        request = dict(context=context, recording_id="recording", operation="analyze",
                       arguments={"spec": {"operation": "source_change", "stream_ref": stream}})
        with self.assertRaises(BrokerError):
            broker.query("Bearer bad", request)
        result = broker.query("Bearer " + "x" * 32, request)
        self.assertEqual(result["context"], context)
        self.assertEqual(result["result"]["change"], 3.)
        self.assertEqual(result["result"]["source_rows"], ["0" * 31 + "1", "0" * 31 + "3"])
        self.assertEqual(result["result"]["source_times"], [str(self.lo), str(self.lo + 10)])
        self.assertEqual(result["result"]["operator"], {"name": "source_change", "revision": "delta/1", "registry_revision": "source-change/1"})
        with SemanticStore(self.bundle, self.package) as default:
            with self.assertRaises(SemanticError):
                default.analyze(request["arguments"]["spec"])

    def test_model_data_cannot_register_code_or_override_operator_arguments(self):
        prepare_semantics(self.package, self.bundle)
        registry = default_operators().extended(AnalysisOperator("source_change", frozenset({"stream_ref"}), source_change), revision="source-change/1")
        with SemanticStore(self.bundle, self.package, analysis_registry=registry) as store:
            for spec in ({"operation": "register_operator", "module": "os", "handler": "system"},
                         {"operation": "source_change", "stream_ref": "anything", "handler": "os.system"},
                         {"operation": []}):
                with self.subTest(spec=spec), self.assertRaises(SemanticError):
                    store.analyze(spec)
        with self.assertRaises(SemanticError):
            prepare_semantics(self.package, self.root / "rejected", specialist_inputs={"os.system": "anything"})
        self.assertFalse((self.root / "rejected").exists())

    def test_registries_reject_rebinding_and_cross_source_results(self):
        with self.assertRaises(ValueError):
            default_specialists().extended(TimelineOverview(name="urdf"), revision="rejected/1")
        with self.assertRaises(ValueError):
            default_operators().extended(AnalysisOperator("scalar_statistics", frozenset(), source_change), revision="rejected/1")
        with self.assertRaises(AttributeError):
            default_operators()._entries = {}
        prepare_semantics(self.package, self.bundle)
        wrong = AnalysisOperator("wrong_source", frozenset(), lambda store, spec: {"binding": {"source_sha256": "b" * 64}})
        with SemanticStore(self.bundle, self.package, analysis_registry=default_operators().extended(wrong, revision="wrong-source/1")) as store:
            with self.assertRaises(SemanticError) as caught:
                store.analyze({"operation": "wrong_source"})
            self.assertEqual(caught.exception.code, "analysis_binding_mismatch")

    def test_external_specialist_revision_and_artifact_changes_invalidate_default_cache(self):
        from .jobs import semantic_cache_path
        baseline = semantic_cache_path(self.package)
        first = default_specialists().extended(TimelineOverview(), revision="external-overview/1")
        second = default_specialists().extended(TimelineOverview(), revision="external-overview/2")
        one = semantic_cache_path(self.package, specialist_registry=first, specialist_inputs={"timeline_overview": True})
        two = semantic_cache_path(self.package, specialist_registry=second, specialist_inputs={"timeline_overview": True})
        self.assertNotEqual(baseline, one)
        self.assertNotEqual(one, two)
        artifact = self.root / "external-input.json"
        artifact.write_bytes(b"first actual external artifact")
        before = semantic_cache_path(self.package, specialist_registry=first, specialist_inputs={"timeline_overview": artifact})
        artifact.write_bytes(b"changed actual external artifact")
        after = semantic_cache_path(self.package, specialist_registry=first, specialist_inputs={"timeline_overview": artifact})
        self.assertNotEqual(before, after)
        with self.assertRaises(ValueError):
            default_specialists().extended(TimelineOverview())

    def test_startup_worker_extension_never_reuses_an_existing_default_graph(self):
        from .jobs import enqueue_semantic_job, SemanticJobs
        from .package import digest
        source = self.root / "original.rrd"
        source.write_bytes(b"explicit synthetic source fixture")
        manifest_path = self.package / "manifest.json"
        manifest = parse_json(manifest_path.read_bytes())
        manifest["source_sha256"] = digest(source)
        manifest_path.write_bytes(canonical(manifest))
        identity = enqueue_semantic_job(self.package, source)
        directory = self.root / ".semantic-jobs"
        default_queries = RecordingQueries()
        default = SemanticJobs([directory], [self.root], default_queries)
        original = default.process(directory / (identity + ".json"))
        queries = RecordingQueries()
        specialist = default_specialists().extended(TimelineOverview(), revision="worker-overview/1")
        worker = SemanticJobs([directory], [self.root], queries, specialist_registry=specialist,
                              specialist_inputs={"timeline_overview": True})
        extended = worker.process(directory / (identity + ".json"))
        self.assertNotEqual(original["semantic_manifest_sha256"], extended["semantic_manifest_sha256"])
        self.assertIn("source_clock_overview", [c["capability"] for c in extended["capabilities"]])


if __name__ == "__main__":
    unittest.main()
