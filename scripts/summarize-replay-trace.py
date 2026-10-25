#!/usr/bin/env python3
"""Summarize bounded replay traces; renderer submissions are not physical display timestamps."""
import argparse
import collections
import json
from pathlib import Path


def percentile(values, fraction):
    if not values:
        return None
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, int((len(ordered) - 1) * fraction))]


def summarize(paths, observations=None):
    events = {}
    frequency = None
    dropped = 0
    for path in paths:
        trace = json.loads(path.read_text())
        if frequency is not None and frequency != trace['frequency']:
            raise ValueError('Mixed monotonic clock frequencies')
        frequency = trace['frequency']
        dropped = max(dropped, trace['dropped'])
        for event in trace['events']:
            previous = events.setdefault(event['seq'], event)
            if previous != event:
                raise ValueError('Mixed process traces; summarize each process separately')
    ordered = [events[key] for key in sorted(events)]
    if observations:
        samples = [json.loads(line)['app'] for line in observations.read_text().splitlines()]
        first, last = samples[0]['frame'], samples[-1]['frame']
        frames = [event for event in ordered if event['stage'] == 'FrameSubmitted' and first <= event['value'] <= last]
        if not frames:
            raise ValueError('Trace does not contain the observation frame range')
        lo, hi = frames[0]['ticks'], frames[-1]['ticks']
        ordered = [event for event in ordered if lo <= event['ticks'] <= hi]
    counts = collections.Counter(event['stage'] for event in ordered)
    wire_starts = {}
    owner_wait_ms = []
    service_ms = []
    inflate_ms = []
    seek_starts = {}
    dispatch_ms, decode_ms = [], []
    decode_starts = {}
    stage_ms = collections.defaultdict(list)
    presentations = collections.defaultdict(list)
    for event in ordered:
        key = (event['source'], event['request'])
        stage = event['stage']
        if stage in ('Reconstruction', 'Validation', 'ResourceRead', 'GpuStage', 'Materialization', 'MetadataValidation'):
            stage_ms[stage].append(event['value'] * 1000 / frequency)
        if stage == 'WireFrame':
            wire_starts[key] = event['ticks']
        elif stage == 'ReceiveStart' and key in wire_starts:
            owner_wait_ms.append((event['ticks'] - wire_starts.pop(key)) * 1000 / frequency)
        elif stage == 'ReceiveEnd':
            service_ms.append(event['value'] * 1000 / frequency)
        elif stage == 'InflateEnd':
            inflate_ms.append(event['value'] * 1000 / frequency)
        elif stage == 'Input':
            seek_starts[key] = event['ticks']
        elif stage == 'Dispatch' and key in seek_starts:
            dispatch_ms.append((event['ticks'] - seek_starts[key]) * 1000 / frequency)
        elif stage == 'DecodeStart':
            decode_starts[event['resource']] = event['ticks']
        elif stage == 'DecodeEnd' and event['resource'] in decode_starts:
            decode_ms.append((event['ticks'] - decode_starts.pop(event['resource'])) * 1000 / frequency)
        elif stage == 'Presented' and event['resource'] != '0':
            presentations[event['value']].append(event['ticks'])
    span = (ordered[-1]['ticks'] - ordered[0]['ticks']) / frequency if len(ordered) > 1 else 0
    views = {}
    for view, times in presentations.items():
        gaps = [(b - a) * 1000 / frequency for a, b in zip(times, times[1:])]
        views[str(view)] = {'renderer_transitions': len(times), 'transitions_per_trace_second': len(times) / span if span else None,
                            'gap_p95_ms': percentile(gaps, .95), 'max_gap_ms': max(gaps, default=None)}
    return {'trace_span_seconds': span, 'events': len(ordered), 'reported_ring_overwrites': dropped,
            'sequence_gaps': sum(b['seq'] - a['seq'] - 1 for a, b in zip(ordered, ordered[1:])),
            'counts': dict(counts), 'stage_elapsed_p95_ms': {stage: percentile(values, .95) for stage, values in stage_ms.items()}, 'input_to_dispatch_p95_ms': percentile(dispatch_ms, .95),
            'decode_p95_ms': percentile(decode_ms, .95),
            'wire_to_owner_p95_ms': percentile(owner_wait_ms, .95),
            'receive_service_elapsed_p95_ms': percentile(service_ms, .95),
            'inflate_p95_ms': percentile(inflate_ms, .95),
            'upload_deferred_reasons': dict(collections.Counter(str(e['value']) for e in ordered if e['stage'] == 'UploadDeferred')),
            'views': views, 'limitation': 'Renderer transitions and frame submission are proxies; no physical display timing.'}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('traces', nargs='+', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--observations', type=Path)
    args = parser.parse_args()
    report = json.dumps(summarize(args.traces, args.observations), indent=2) + '\n'
    if args.output:
        args.output.write_text(report)
    else:
        print(report, end='')


if __name__ == '__main__':
    main()
