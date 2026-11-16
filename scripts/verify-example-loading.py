#!/usr/bin/env python3
"""Measure production example opens; compare authentication separately from content changes."""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import sys


def clean_cache(cache):
    if not cache.exists():
        return None
    processes = subprocess.check_output(['ps', '-axo', 'pid,command'], text=True)
    if str(cache) in processes:
        raise RuntimeError('Benchmark cache is used by a running process: ' + str(cache))
    opened = subprocess.run(['lsof', '-t', '+D', str(cache)], capture_output=True, text=True)
    if opened.returncode != 1:
        raise RuntimeError('Cannot confirm benchmark cache has no open files: ' + str(cache))
    before = shutil.disk_usage(cache).free
    shutil.rmtree(cache)
    after = shutil.disk_usage(cache.parent).free
    return dict(removed=str(cache), free_bytes_before=before, free_bytes_after=after,
                recovered_bytes=after-before)


def summarize(report):
    if report.get('result') != 'passed' or report.get('hardware_verified') is not False:
        raise RuntimeError('Production example benchmark did not pass')
    samples = report.get('samples', [])
    ids = ('go2-moving', 'nuscenes', 'hocap', 'ur5-hanoi', 'openneuro-mri', 'mast3r-slam')
    modes = ('original_full', 'original_demand', 'final_demand')
    expected = {(mode, identity, attempt) for mode in modes for identity in ids for attempt in range(6)}
    actual = [(row['mode'], row['example_id'], row['attempt']) for row in samples]
    if len(actual) != len(expected) or set(actual) != expected:
        raise RuntimeError('Benchmark sample matrix is incomplete or duplicated')
    indexed = {(row['mode'], row['example_id'], row['attempt']): row for row in samples}
    for identity in ids:
        for attempt in range(6):
            full = indexed['original_full', identity, attempt]
            demand = indexed['original_demand', identity, attempt]
            if full['resource_ids'] != demand['resource_ids']:
                raise RuntimeError('Authentication policy changed initial resources for ' + identity)
    if any(row['metrics'].get('result') != 'ready' for row in samples):
        raise RuntimeError('Sample did not reach actual loader dismissal')
    switches = report.get('switch_samples', [])
    if [row.get('example_id') for row in switches] != ['hocap', 'ur5-hanoi', 'go2-moving'] or any(
            row.get('metrics', {}).get('result') != 'ready' for row in switches):
        raise RuntimeError('Production source-switch sequence is incomplete')
    summaries = []
    for identity in ids:
        for mode in modes:
            rows = [row for row in samples if row['mode'] == mode and row['example_id'] == identity]
            warm = [row['metrics'] for row in rows if row['attempt'] > 0]
            cold = next(row['metrics'] for row in rows if row['attempt'] == 0)
            summaries.append(dict(example_id=identity, mode=mode,
                cold_milliseconds=cold['elapsed_milliseconds'],
                warm_median_milliseconds=statistics.median(row['elapsed_milliseconds'] for row in warm),
                warm_median_file_hash_bytes=statistics.median(row['bytes'].get('file_hash', 0) for row in warm),
                warm_median_package_read_bytes=statistics.median(row['bytes'].get('package_read', 0) for row in warm),
                warm_median_physical_store_read_bytes=statistics.median(
                    row['metadata'].get('physical_hash_scan_bytes', 0) + row['metadata'].get('physical_range_read_bytes', 0) for row in warm),
                manifest_sha256=cold['metadata']['manifest_sha256']))
    for identity in ('hocap', 'ur5-hanoi'):
        original = next(row for row in summaries if row['example_id'] == identity and row['mode'] == 'original_full')
        demand = next(row for row in summaries if row['example_id'] == identity and row['mode'] == 'original_demand')
        final = next(row for row in summaries if row['example_id'] == identity and row['mode'] == 'final_demand')
        if original['warm_median_file_hash_bytes'] <= 0 or demand['warm_median_file_hash_bytes'] >= original['warm_median_file_hash_bytes'] * .2:
            raise RuntimeError('Demand authentication did not remove at least 80% of upfront hash bytes for ' + identity)
        if final['warm_median_milliseconds'] >= original['warm_median_milliseconds']:
            raise RuntimeError('Final warm opening did not improve measured loading time for ' + identity)
    return dict(schema=1, result='passed', hardware_verified=False,
                comparison=report['comparison'], recordings=summaries,
                acceptance='Original content has identical initial resource IDs; HO-Cap/UR5 remove at least 80% of warm full-file hash bytes and final warm loader medians improve; these are Unity timings, not headset timings')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--selection-root', type=Path, required=True)
    parser.add_argument('--baseline-root', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--report-only', action='store_true', help='Validate/summarize existing production evidence without another Unity run')
    args = parser.parse_args()
    development = Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    output = (args.output or builds/'ui-audit/example-loading').resolve()
    baseline = (args.baseline_root or builds/'recording-corrections').resolve()
    output.mkdir(parents=True, exist_ok=True)
    if not args.report_only:
        clean_cache(output/'cache')
        if shutil.disk_usage(output).free < 30 * 1024**3:
            raise RuntimeError('Restore 30 GiB free before running fresh example extraction comparisons')
        configuration = json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text())
        editor = development/'Applications/Unity'/configuration['unity_version']/'Unity.app/Contents/MacOS/Unity'
        environment = dict(os.environ, RERUN_XR_LOADING_OUTPUT=str(output),
                           RERUN_XR_LOADING_BASELINE_ROOT=str(baseline),
                           RERUN_XR_SELECTION_ROOT=str(args.selection_root.resolve()))
        log = output/'loading.log'
        command = [str(editor), '-giCustomCacheLocation', os.environ['RERUN_XR_GI_CACHE'],
                   '-batchmode', '-projectPath', 'clients/unity', '-buildTarget', 'Android',
                   '-burst-disable-compilation', '-executeMethod',
                   'RerunXR.Spikes.Editor.ExampleLoadingVerification.Run', '-logFile', str(log)]
        completed = subprocess.run(command, env=environment, timeout=2400)
        spec = importlib.util.spec_from_file_location('loading_ui_guards', Path(__file__).with_name('verify-ui.py'))
        guards = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(guards)
        guards.require_clean_unity_log(log)
        completed.check_returncode()
        cleanup = clean_cache(output/'cache')
        (output/'cleanup.json').write_text(json.dumps(cleanup, indent=2)+'\n')
    summary = summarize(json.loads((output/'loading.json').read_text()))
    (output/'summary.json').write_text(json.dumps(summary, indent=2)+'\n')
    print(json.dumps(summary, indent=2))
    return 0


if __name__ == '__main__':
    sys.exit(main())
