#!/usr/bin/env python3
"""Real recording replay through negotiated, paced immutable transport.

No source data is generated. Wire rate measures WebSocket bytes, not Wi-Fi.
Requires websockets and blake3. Server lifecycle belongs to the invoking acceptance driver.
"""
import argparse
import blake3
import asyncio
import hashlib
import json
from pathlib import Path
import struct
import time


class Reader:
    def __init__(self, ws):
        self.ws = ws
        self.partial = {}
        self.frames = {}
        self.controls = []
        self.segments = 0
        self.binary_segments = 0

    async def receive(self):
        while True:
            raw = await asyncio.wait_for(self.ws.recv(), 90)
            if isinstance(raw, bytes) and raw[:4] == b'NSEG':
                magic, minor, flags, identity, kind, size, total, offset = struct.unpack_from('<4sHHQIIII', raw)
                assert minor == 1 and flags == 0 and kind in (0, 1)
                assert size == len(raw)-24 and 0 < len(raw)-32 <= 16352
                assert total <= (4*1024*1024 if kind else 64*1024*1024+24)
                if offset == 0:
                    assert kind not in self.partial
                    self.partial[kind] = [identity, total, bytearray()]
                active = self.partial[kind]
                assert active[0] == identity and active[1] == total and len(active[2]) == offset
                active[2].extend(raw[32:])
                assert len(active[2]) <= total
                self.segments += 1
                if kind == 0:
                    self.binary_segments += 1
                if len(active[2]) != total:
                    continue
                raw = bytes(active[2])
                del self.partial[kind]
                if kind:
                    raw = raw.decode('utf8')
            if isinstance(raw, bytes):
                fourcc, minor, flags, identity, entity, size = struct.unpack_from('<4sHHQII', raw)
                assert minor in (0, 1) and flags == 0 and len(raw) == 24+size
                assert int.from_bytes(blake3.blake3(fourcc+raw[24:]).digest()[:8],"little") == identity
                self.frames[identity] = raw
                return None
            value = json.loads(raw)
            if value['type'] == 'network_cancel':
                for kind, active in list(self.partial.items()):
                    if active[0] == value['transfer_id']:
                        del self.partial[kind]
                continue
            return value

    async def control(self, kind, allow_errors=False):
        for _ in range(1000):
            value = await self.receive()
            if value is None:
                continue
            if value['type'] == 'error' and not allow_errors and kind != 'error':
                raise AssertionError(value)
            if value['type'] == kind:
                return value
        raise AssertionError('No response '+kind)


async def probe(args):
    import websockets
    async with websockets.connect(args.endpoint, max_size=64*1024*1024+24) as ws:
        async def send(value):
            await ws.send(json.dumps(value)+'\n')
        reader = Reader(ws)
        await send(dict(type='hello_request', protocol='rerun-xr/1', max_minor=1,
                        extensions=['network_budget','multi_view','entity_attachments','instance_poses','typed_depth','textured_mesh','recorded_blueprint'],
                        token=args.token, ts_client=time.time()))
        hello = await reader.control('hello')
        assert 'network_budget' in hello['extensions']
        recording = await reader.control('recording')
        initial = await reader.control('scene')
        assert initial['network_budget']['max_bitrate_mbps'] == 120
        clock = next((t for t in recording['timelines'] if t['name']=='log_time'), recording['timelines'][0])
        base = max(clock['range'][0], clock['range'][1]-2_000_000_000)
        rows = []
        identities = {}
        for cap, request in [(1024,1),(120,2)]:
            await send(dict(type='network_budget_request',request_id=request,max_bitrate_mbps=cap))
            scene = await reader.control('scene')
            assert scene['network_budget']['max_bitrate_mbps'] == cap
            assert scene['network_budget']['request_id'] == request
            for cursor in [base, max(clock['range'][0],base-1_000_000_000), base]:
                await send(dict(type='time_request',timeline=clock['name'],t=cursor,mode='paused'))
                scene = await reader.control('scene')
                parts = []
                for part in scene['entities']:
                    parts.append(part)
                    parts.extend(dict(part,**attachment) for attachment in part.get('attachments',[]))
                members = sorted((p['view_id'],p['entity_idx'],p['kind']) for p in parts)
                assert members
                ids = sorted(set(i for p in parts for k in ['blob_ids','resource_blob_ids'] for i in p.get(k,[])))
                assert ids
                for identity in ids:
                    reader.frames.pop(identity,None)
                await send(dict(type='blob_request',blob_ids=ids))
                while any(i not in reader.frames for i in ids):
                    value = await reader.receive()
                    if value and value['type']=='error':
                        raise AssertionError(value)
                    if value and value['type']=='blob_deferred':
                        await asyncio.sleep(.25)
                        await send(dict(type='blob_request',blob_ids=[value['blob_id']]))
                digests = [(i,hashlib.sha256(reader.frames[i]).hexdigest()) for i in ids]
                key = (cap,cursor)
                if key in identities:
                    assert identities[key] == (members,digests), 'Repeat/reverse identity mismatch'
                identities[key] = (members,digests)
                rows.append(dict(cap_mbps=cap,cursor=cursor,members=len(members),resources=len(ids),wire_sha256=digests))
        await send(dict(type='network_budget_request',request_id=3,max_bitrate_mbps=0))
        failure = await reader.control('error')
        assert failure['code']=='network_budget_failed' and failure['request_id']==3
        await send(dict(type='network_budget_request',request_id=4,max_bitrate_mbps=120))
        restored = await reader.control('scene')
        assert restored['network_budget']['max_bitrate_mbps']==120
        status = await reader.control('network_status')
        assert status['wire_bytes']>0 and status['elapsed_seconds']>=0 and reader.binary_segments>0
        return dict(result='passed',recording_store=recording.get('store_id'),default_mbps=120,
                    exact_native_source_cursors=True,repeat_reverse_identity=True,
                    rejected_transaction_connection_usable=True,segments=reader.segments,binary_segments=reader.binary_segments,
                    hardware_wifi_verified=False,status=status,samples=rows)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--endpoint',required=True)
    parser.add_argument('--token',required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--recording',type=Path,required=True)
    args = parser.parse_args()
    assert args.recording.is_file(), 'Original recording is required'
    result = asyncio.run(probe(args))
    digest=hashlib.sha256()
    with args.recording.open('rb') as original:
        for block in iter(lambda:original.read(1024*1024),b''):
            digest.update(block)
    result['original_recording']={'path':str(args.recording.resolve()),'sha256':digest.hexdigest(),'bytes':args.recording.stat().st_size}
    args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps({k:v for k,v in result.items() if k!='samples'}))


if __name__=='__main__':
    main()
