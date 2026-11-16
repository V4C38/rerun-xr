"""Loading reports must prove work reduction and preserve original-content resources."""
import importlib.util
import re
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('example_loading', Path(__file__).parents[1]/'scripts/verify-example-loading.py')
loading = importlib.util.module_from_spec(spec)
spec.loader.exec_module(loading)


class ExampleLoadingReportTests(unittest.TestCase):
    def test_new_unity_source_metadata_has_valid_unique_guids(self):
        root = Path(__file__).parents[1]
        paths = ['clients/unity/Packages/com.rerunxr.client/Runtime/ExampleLoadMetrics.cs.meta',
                 'clients/unity/Assets/RerunXRUnityClient/Runtime/WorkspacePresenter.ExampleLoading.cs.meta',
                 'clients/unity/Assets/RerunXRUnityClient/Editor/ExampleLoadingVerification.cs.meta']
        guids = []
        for path in paths:
            matches = re.findall(r'^guid: ([0-9a-f]{32})$', (root/path).read_text(), re.MULTILINE)
            self.assertEqual(len(matches), 1, path)
            guids.extend(matches)
        self.assertEqual(len(set(guids)), len(paths))

    def report(self):
        rows = []
        for mode in ('original_full', 'original_demand', 'final_demand'):
            for identity in ('go2-moving', 'nuscenes', 'hocap', 'ur5-hanoi', 'openneuro-mri', 'mast3r-slam'):
                for attempt in range(6):
                    rows.append(dict(mode=mode, example_id=identity, attempt=attempt, resource_ids=['123'],
                        metrics=dict(result='ready', elapsed_milliseconds=100 if mode == 'original_full' else 20,
                            metadata=dict(manifest_sha256='a'*64),
                            bytes=dict(file_hash=100000 if mode == 'original_full' else 1000, package_read=100))))
        return dict(result='passed', hardware_verified=False, comparison='controlled', samples=rows,
                    switch_samples=[dict(example_id=identity, metrics=dict(result='ready'))
                                    for identity in ('hocap', 'ur5-hanoi', 'go2-moving')])

    def test_complete_controlled_comparison_reports_five_warm_samples(self):
        result = loading.summarize(self.report())
        self.assertEqual(result['result'], 'passed')
        self.assertEqual(len(result['recordings']), 18)
        self.assertFalse(result['hardware_verified'])

    def test_missing_duplicate_and_changed_control_resources_are_rejected(self):
        report = self.report()
        for rows in (report['samples'][:-1], report['samples'][:-1] + [report['samples'][0]]):
            altered = dict(report, samples=rows)
            with self.assertRaisesRegex(RuntimeError, 'matrix'): loading.summarize(altered)
        report['samples'][36]['resource_ids'] = ['456']
        with self.assertRaisesRegex(RuntimeError, 'initial resources'): loading.summarize(report)

    def test_reduced_io_without_faster_loading_does_not_pass(self):
        report = self.report()
        for row in report['samples']:
            if row['mode'] == 'final_demand' and row['example_id'] == 'hocap':
                row['metrics']['elapsed_milliseconds'] = 110
        with self.assertRaisesRegex(RuntimeError, 'loading time'): loading.summarize(report)

    def test_faster_loading_without_upfront_hash_reduction_does_not_pass(self):
        report = self.report()
        for row in report['samples']:
            if row['mode'] == 'original_demand' and row['example_id'] == 'ur5-hanoi':
                row['metrics']['bytes']['file_hash'] = 90000
        with self.assertRaisesRegex(RuntimeError, 'hash bytes'): loading.summarize(report)

    def test_running_or_device_claimed_evidence_is_rejected(self):
        for field, value in (('result', 'running'), ('hardware_verified', True)):
            report = self.report(); report[field] = value
            with self.assertRaisesRegex(RuntimeError, 'did not pass'): loading.summarize(report)


if __name__ == '__main__': unittest.main()
