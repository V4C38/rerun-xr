#!/usr/bin/env python3
"""Authentic EgoViz source/transport proof; decoder and physical gates are separate.

Requires the original MCAP inventory and unmodified H264 payload concatenations on
external storage. Every VSMP byte and native PTS is checked against source payloads.
"""
import argparse
import asyncio
from bisect import bisect_right
import hashlib
import json
import os
from pathlib import Path
import struct
import time


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


class Peer:
    def __init__(self, socket, corpus):
        self.socket, self.corpus = socket, corpus
        self.scene, self.blueprint, self.recording = None, None, None
        self.controls, self.active, self.done = [], {}, set()
        self.samples, self.blobs = {}, {}
        self.generation_ids = set()

    async def send(self, **message):
        await self.socket.send(json.dumps(message) + '\n')

    def source(self, entity):
        path = entity['params']['source_path']
        matches = [s for s in self.corpus['streams'] if path.endswith(s['topic']) or s['topic'] in path]
        assert len(matches) == 1, ('Ambiguous source topic', path)
        return matches[0]

    async def next(self):
        message = await asyncio.wait_for(self.socket.recv(), 60)
        if isinstance(message, bytes):
            assert len(message) >= 24
            fourcc, minor, flags, identity, entity, length = struct.unpack('<4sHHQII', message[:24])
            assert length == len(message) - 24 and flags == 0
            if fourcc == b'VSMP':
                stream, codec, keyframe, reserved, pts = struct.unpack('<IBBHq', message[24:40])
                assert minor == 1 and codec == 0 and reserved == 0
                config = self.active.get(stream)
                if config is None:
                    return 'stale'
                assert entity == config['entity_idx'] and identity >> 32 == stream
                previous = self.samples[stream]
                assert identity & 0xffffffff == len(previous) + 1
                source = self.source(config['_entity'])
                rows = source['frames']
                index = next((i for i, row in enumerate(rows) if row['pts'] == pts), None)
                assert index is not None, ('PTS differs from original capture', pts)
                row = rows[index]
                assert hashlib.sha256(message[40:]).hexdigest() == row['sha256']
                assert len(message) - 40 == row['bytes']
                assert bool(keyframe) == row['keyframe_nal5']
                if previous:
                    assert index == previous[-1]['index'] + 1, 'Source decode-order gap or duplicate'
                else:
                    assert row['keyframe_nal5'], 'Seek did not begin at preceding keyframe'
                    target = bisect_right([r['pts'] for r in rows], config['target_pts']) - 1
                    expected = max(i for i in source['keyframe_indices'] if i <= target)
                    assert index == expected, ('Wrong seek keyframe', index, expected)
                previous.append(dict(index=index, pts=pts, keyframe=bool(keyframe)))
                # This probe consumes the encoded bytes immediately. Decoder pool
                # backpressure/consumption is verified separately by Unity tests.
                await self.send(type='video_ack', stream_id=stream, sample_id=identity)
                return 'VSMP'
            assert fourcc == b'IMG ', fourcc
            self.blobs[identity] = message
            return 'IMG '
        value = json.loads(message)
        kind = value['type']
        assert kind != 'error', value
        self.controls.append(value)
        if kind == 'recording':
            self.recording = value
        elif kind == 'blueprint':
            self.blueprint = value
        elif kind == 'scene':
            self.scene = value
        elif kind == 'video_stream':
            stream = value['stream_id']
            assert stream not in self.generation_ids
            self.generation_ids.add(stream)
            entity = next(e for e in self.scene['entities'] if e['entity_idx'] == value['entity_idx'] and e['kind'] == 'video')
            value['_entity'] = entity
            self.active[stream] = value
            self.samples[stream] = []
            assert value['timescale'] == 1_000_000_000
            assert (value['width'], value['height']) == (1920, 1200)
        elif kind == 'video_stop':
            self.active.pop(value['stream_id'], None)
        elif kind == 'video_end':
            self.done.add(value['stream_id'])
        return kind

    async def until(self, predicate, timeout=90):
        deadline = time.monotonic() + timeout
        while not predicate():
            assert time.monotonic() < deadline, 'Authentic video transport timed out'
            await self.next()


async def connect(args, corpus, limit):
    import websockets
    socket = await websockets.connect(args.url, max_size=16 * 1024 * 1024, ping_interval=None)
    peer = Peer(socket, corpus)
    await peer.send(type='hello_request', protocol='rerun-xr/1', token=os.environ['RERUN_XR_TOKEN'],
                    max_minor=1, extensions=['entity_attachments', 'multi_view', 'video_streams'],
                    decoders=['h264'], budgets={'max_video_streams': limit, 'max_video_px': 2304000}, ts_client=time.time())
    await peer.until(lambda: peer.scene is not None)
    return peer


async def run(args):
    corpus = json.loads(args.inventory.read_text())
    assert sha(Path(corpus['source'])) == corpus['source_sha256']
    assert len(corpus['streams']) == 4
    assert all(len(s['frames']) == 450 for s in corpus['streams'])
    assert all(row['pts'] == row['log_time'] for s in corpus['streams'] for row in s['frames'])
    first = max(s['frames'][0]['pts'] for s in corpus['streams'])
    last = min(s['frames'][-1]['pts'] for s in corpus['streams'])
    cursors = [first + 100_000_000, first + 4_990_000_000, first + 5_050_000_000,
               first + 9_990_000_000, first + 10_050_000_000, last,
               first + 5_050_000_000, first + 100_000_000]
    reference = []
    peer = await connect(args, corpus, 4)
    try:
        views = [v['view_id'] for v in peer.blueprint['views'] if v.get('presentation') == 'video_panel']
        assert len(views) == 4, peer.blueprint
        await peer.send(type='subscribe_request', views=views)
        for cursor in cursors:
            before = set(peer.generation_ids)
            await peer.send(type='time_request', timeline='message_log_time', t=cursor, mode='paused')
            await peer.until(lambda: len(set(peer.active) - before) == 4 and all(s in peer.done for s in set(peer.active) - before))
            generations = sorted(set(peer.active) - before)
            case = dict(cursor=cursor, streams=[])
            for stream in generations:
                config, samples = peer.active[stream], peer.samples[stream]
                source = peer.source(config['_entity'])
                assert samples[-1]['index'] == 449
                target = bisect_right([r['pts'] for r in source['frames']], cursor) - 1
                assert config['target_pts'] == source['frames'][target]['pts']
                case['streams'].append(dict(topic=source['topic'], entity_idx=config['entity_idx'],
                    source_index=target, source_pts=config['target_pts'], seek_start=samples[0]['index'],
                    verified_samples=len(samples), stream_id=stream))
            reference.append(case)
        await peer.send(type='subscribe_request', views=[])
        await peer.until(lambda: not peer.active)
        await peer.send(type='subscribe_request', views=views[:1])
        before = set(peer.generation_ids)
        await peer.send(type='time_request', timeline='message_log_time', t=first + 1_000_000_000, mode='paused')
        await peer.until(lambda: len(set(peer.active) - before) == 1)
        assert len(peer.active) == 1
    finally:
        await peer.socket.close()
    # The app's negotiated two-decoder default must retain the other two streams
    # as marked source-PTS JPEG panels, rather than omitting them.
    peer = await connect(args, corpus, 2)
    try:
        views = [v['view_id'] for v in peer.blueprint['views'] if v.get('presentation') == 'video_panel']
        await peer.send(type='subscribe_request', views=views)
        cursor = first + 2_345_000_000
        await peer.send(type='time_request', timeline='message_log_time', t=cursor, mode='paused')
        await peer.until(lambda: len([e for e in peer.scene['entities'] if e['kind'] == 'image' and e['params'].get('transcoded')]) == 2)
        images = [e for e in peer.scene['entities'] if e['kind'] == 'image' and e['params'].get('transcoded')]
        assert len([e for e in peer.scene['entities'] if e['kind'] == 'video']) == 2
        ids = {identity for image in images for identity in image['blob_ids']}
        await peer.send(type='blob_request', blob_ids=list(ids))
        await peer.until(lambda: ids <= peer.blobs.keys())
        fallback = []
        from PIL import Image
        import io
        for image in images:
            params = image['params']
            source = peer.source(image)
            assert params['source_pts'] in [r['pts'] for r in source['frames']]
            assert params['source_pts'] <= cursor and image['rate']['delivered_hz'] == 5
            payload = peer.blobs[image['blob_ids'][0]][24:]
            width, height, fmt, color, reserved = struct.unpack('<HHBBH', payload[:8])
            assert fmt == 1 and color == 1 and reserved == 0
            decoded = Image.open(io.BytesIO(payload[8:]))
            assert decoded.size == (width, height) and width * height <= 921600
            fallback.append(dict(topic=source['topic'], source_pts=params['source_pts'], source_index=next(i for i,r in enumerate(source['frames']) if r['pts']==params['source_pts']), resolution=[width,height], blob_id=image['blob_ids'][0]))
    finally:
        await peer.socket.close()
    report = dict(result='passed', scope='authentic source and transport; Unity/native hardware gates separate',
                  source=corpus['source'], source_sha256=corpus['source_sha256'], native_streams=4, timeline='message_log_time',
                  native_pts_exact=True, every_encoded_byte_matches_source=True, preceding_keyframe_seek=True,
                  reverse_seek=True, independent_video_panels=True, hidden_delivery_suppressed=True,
                  fallback_streams=fallback, fallback_hz=5, samples=reference, hardware_verified=False)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n')
    print('PASS authentic four-stream source PTS/bytes, GOP seeks, independent views and two-decoder JPEG fallback')


if __name__ == '__main__':
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--url', default='ws://127.0.0.1:8789/ws')
    parser.add_argument('--inventory', type=Path, default=builds / 'm2/video-corpus/inventory.json')
    parser.add_argument('--output', type=Path, default=builds / 'video/transport-verification.json')
    asyncio.run(run(parser.parse_args()))
