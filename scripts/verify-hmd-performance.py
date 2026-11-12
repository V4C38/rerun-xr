#!/usr/bin/env python3
"""Collect application frame timings on a physical HMD; never starts an emulator.

Use --launch --automate for the development-player bundled benchmark (1/3/5/10x
plus a ten-minute 3x soak). Without --launch, observe the existing application.
"""
import argparse
from collections import defaultdict
import hashlib
import json
import math
import re
from pathlib import Path
import subprocess
import time

PACKAGE = 'com.rerunxr.client'
STATE = '/sdcard/Android/data/' + PACKAGE + '/files/integration-state.json'


def percentile(values, fraction):
    values = sorted(values)
    return values[min(len(values)-1, math.ceil(fraction*len(values))-1)] if values else None


def summarize(samples):
    phases = defaultdict(list)
    lags = defaultdict(list)
    speeds = defaultdict(list)
    previous_states = {}
    seen = set()
    unavailable = 0
    for item in samples:
        state = item.get('state')
        if not state or not state.get('focused') or not state.get('ready') or not state.get('workspace_visible'):
            continue
        identity = (item.get('pid'), state.get('frame'), state.get('realtime'))
        if identity in seen:
            continue
        seen.add(identity)
        phase = state.get('performance_probe') or 'manual:' + str(state.get('mode'))
        if phase.startswith(('loading:', 'warmup:', 'initializing', 'failed:', 'completed')):
            continue
        values = state.get('frame_intervals_ms')
        if not values:
            unavailable += 1
            continue
        phases[phase].extend(v for v in values if isinstance(v, (int, float)) and math.isfinite(v) and v > 0)
        unit = 1e9 if state.get('timeline_time_type') == 'temporal' else 30 if state.get('timeline_time_type') == 'sequence' else None
        rate = state.get('playback_speed', 1)
        if unit and rate > 0 and state.get('mode') == 'playing':
            front = state.get('presented_cursor')
            clock = state.get('cursor')
            if front is not None and clock is not None:
                lags[phase].append(max(0, int(clock)-int(front))/unit/rate*1000)
            before = previous_states.get(phase)
            if before and before.get('mode') == 'playing' and before.get('source_identity') == state.get('source_identity'):
                elapsed = state['realtime']-before['realtime']
                advance = int(clock)-int(before['cursor']) if clock is not None else 0
                if elapsed > 0 and advance > 0:
                    speeds[phase].append(advance/unit/elapsed)
        previous_states[phase] = state
    result = {}
    for name, values in phases.items():
        if not values:
            continue
        total = sum(values)
        result[name] = dict(frames=len(values), seconds=total/1000, application_fps=1000*len(values)/total,
                            median_ms=percentile(values, .5), p95_ms=percentile(values, .95), p99_ms=percentile(values, .99),
                            frames_over_16_67_ms=sum(v > 1000/60 for v in values), frames_over_22_22_ms=sum(v > 1000/45 for v in values),
                            meets_60_fps=1000*len(values)/total > 60 and percentile(values, .95) <= 1000/60)
        result[name]['presentation_lag_p95_wall_ms'] = percentile(lags[name], .95)
        result[name]['effective_clock_speed_median'] = percentile(speeds[name], .5)
        result[name]['meets_high_speed_lag'] = percentile(lags[name], .95) <= 250 if lags[name] else None
    return dict(phases=result, samples_without_frame_intervals=unavailable,
                result='passed' if result and all(p['meets_60_fps'] and p['meets_high_speed_lag'] is not False for p in result.values()) else 'targets_unmet' if result else 'unavailable',
                limitation='Application frame intervals; compositor refresh and synthetic/reprojected frames are not app FPS. Loading remains included during playback.')


def missing_benchmark_phases(phases, recording=None):
    expected=set()
    for name in ([recording] if recording else ['go2-moving','dicom-mri','arkit-scenes','urdf']):
        expected.add('paused:'+name)
        if name=='dicom-mri':expected.add('static:'+name+':1')
        else:expected.update('playback:'+name+':'+str(rate) for rate in (1,3,5,10))
    if recording is None:expected.add('soak:go2-moving:3')
    return sorted(expected-set(phases))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--serial', required=True)
    p.add_argument('--adb-port', type=int, default=5037)
    p.add_argument('--seconds', type=int, default=1800)
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--launch', action='store_true')
    p.add_argument('--automate', action='store_true')
    p.add_argument('--apk', type=Path)
    p.add_argument('--isolate', action='store_true', help='Diagnostic render-pass isolation; never qualifies normal performance')
    p.add_argument('--recording', choices=['go2-moving','arkit-scenes','urdf','dicom-mri'])
    p.add_argument('--phase-seconds', type=int, default=60)
    args = p.parse_args()
    if not 1 <= args.adb_port <= 65535 or not 1 <= args.seconds <= 7200:
        p.error('Invalid port or duration')
    if args.serial.startswith('emulator-'):
        p.error('A physical HMD serial is required')
    if args.isolate and not args.recording:
        args.recording = 'dicom-mri'
    if not 10 <= args.phase_seconds <= 120:
        p.error('Phase duration must be 10–120 seconds')
    args.output.mkdir(parents=True, exist_ok=True)
    command = ['adb', '-P', str(args.adb_port), '-s', args.serial]
    def adb(*parts, check=True):
        return subprocess.run(command+list(parts), capture_output=True, text=True, timeout=30, check=check).stdout
    identity = {'serial': args.serial, 'device': adb('shell', 'getprop', 'ro.product.model').strip(),
                'package': adb('shell', 'dumpsys', 'package', PACKAGE), 'started_utc_seconds': time.time(), 'scope': args.recording or 'all bundled examples plus soak'}
    if adb('shell', 'getprop', 'ro.kernel.qemu').strip() == '1':
        raise RuntimeError('Refusing emulator performance qualification')
    if args.apk:
        identity['apk_sha256'] = hashlib.sha256(args.apk.read_bytes()).hexdigest()
        adb('install', '-r', str(args.apk.resolve()))
    if args.launch:
        adb('shell', 'am', 'force-stop', PACKAGE)
        adb('shell', 'rm', '-f', STATE)
        resolved = adb('shell', 'cmd', 'package', 'resolve-activity', '--brief', PACKAGE)
        activity = next(line.strip() for line in resolved.splitlines() if line.strip().startswith(PACKAGE+'/'))
        extra = ['--ez', 'rerun_xr_performance', 'true', '--ei', 'rerun_xr_performance_seconds', str(args.phase_seconds)] if args.automate else []
        if args.isolate:
            extra += ['--ez', 'rerun_xr_performance_isolate', 'true']
        if args.recording:
            extra += ['--es', 'rerun_xr_performance_recording', args.recording]
        identity['launch_response'] = adb('shell', 'am', 'start', '-a', 'android.intent.action.MAIN', '-c', 'android.intent.category.LAUNCHER', '-n', activity, '--ez', 'rerun_xr_diagnostics', 'true', *extra)
    identity['installed_package'] = adb('shell', 'dumpsys', 'package', PACKAGE)
    samples = []
    metric_process = None
    metric_stream = (args.output/'pico-metrics.log').open('w')
    begin = time.monotonic()
    previous = None
    observed_pid = None
    with (args.output/'observations.jsonl').open('w') as stream:
        while time.monotonic()-begin < args.seconds:
            pid = adb('shell', 'pidof', PACKAGE, check=False).strip()
            if observed_pid and pid and pid != observed_pid:
                identity['process_restarted'] = True
                break
            if pid:
                observed_pid = pid
            if pid and metric_process is None:
                metric_process = subprocess.Popen(command+['logcat', '--pid='+pid, '-s', 'PxrMetric', '*:S'], stdout=metric_stream, stderr=subprocess.DEVNULL)
            raw = adb('shell', 'cat', STATE, check=False)
            try:
                state = json.loads(raw)
            except ValueError:
                state = None
            item = dict(elapsed=time.monotonic()-begin, pid=pid, state=state)
            if len(samples) % 30 == 0:
                item['thermal'] = adb('shell', 'dumpsys', 'thermalservice', check=False)
                item['battery'] = adb('shell', 'dumpsys', 'battery', check=False)
                item['runtime'] = adb('shell', 'dumpsys', 'xrtruntime', 'info_only', check=False)
            current = (pid, (state or {}).get('frame'))
            if pid and current != previous:
                samples.append(item); stream.write(json.dumps(item)+'\n'); stream.flush(); previous=current
                if (state or {}).get('performance_probe') == 'completed' or str((state or {}).get('performance_probe')).startswith('failed:'):
                    break
            if not pid and time.monotonic()-begin > 120:
                break
            time.sleep(.5)
    if metric_process is not None:
        metric_process.terminate()
        metric_process.wait(timeout=10)
    metric_stream.close()
    report = summarize(samples)
    metrics = []
    for line in (args.output/'pico-metrics.log').read_text().splitlines():
        match = re.search(r'FPS=(\d+)/(\d+).*FrmCpu=([\d.]+)ms,FrmGpu=([\d.]+)ms', line)
        if match and 'Pkg='+PACKAGE in line:
            metrics.append(tuple(map(float, match.groups())))
    report['pico_metrics'] = dict(samples=len(metrics), app_fps_median=percentile([m[0] for m in metrics], .5),
                                  cpu_p95_ms=percentile([m[2] for m in metrics], .95), gpu_p95_ms=percentile([m[3] for m in metrics], .95),
                                  scope='Entire run, including source loading and warmup; native PICO counters, separate from phase acceptance')
    if args.isolate:
        report['result'] = 'diagnostic'
    report['identity'] = identity
    report['benchmark_completed'] = bool(samples and (samples[-1].get('state') or {}).get('performance_probe') == 'completed')
    report['hardware_observations'] = bool(report['phases'])
    report['missing_phases'] = missing_benchmark_phases(report['phases'],args.recording) if args.automate and not args.isolate else []
    if report['missing_phases'] and report['result']=='passed':report['result']='incomplete'
    if args.automate and not report['benchmark_completed'] and report['result'] == 'passed':
        report['result'] = 'incomplete'
    report['hardware_verified'] = report['result']=='passed' and (not args.automate or report['benchmark_completed'])
    (args.output/'summary.json').write_text(json.dumps(report, indent=2)+'\n')
    print(json.dumps({key: value for key, value in report.items() if key != 'identity'}, indent=2))
    return 0 if report['result'] in {'passed','diagnostic'} and (not args.automate or report['benchmark_completed']) else 1


if __name__ == '__main__':
    raise SystemExit(main())
