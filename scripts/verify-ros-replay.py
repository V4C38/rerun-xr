#!/usr/bin/env python3
"""Authentic ROS public-wire replay proof, independent of production Rust parsers.

Run via scripts/dev and an external uv environment with numpy, mcap and websockets.
Original recordings/oracles stay read-only. Owned servers run sequentially and stop
in finally blocks. Missing authentic lifetime/DELETEALL evidence remains explicit.
"""
import argparse
import asyncio
from bisect import bisect_right
from collections import Counter, defaultdict
import hashlib
import json
import math
import os
from pathlib import Path
import secrets
import struct
import subprocess
import time
import urllib.parse
import urllib.request

import numpy as np


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


class Cdr:
    """Independent CDR1 reader: encapsulation excluded from alignment origin."""
    def __init__(self, data):
        assert len(data) >= 4 and data[:2] in (b'\0\0', b'\0\1')
        self.data, self.at = data, 4
        self.endian = '<' if data[1] == 1 else '>'

    def unpack(self, fmt, alignment):
        self.at += (-(self.at - 4)) % alignment
        size = struct.calcsize(fmt)
        assert self.at + size <= len(self.data)
        value = struct.unpack_from(self.endian + fmt, self.data, self.at)
        self.at += size
        return value[0] if len(value) == 1 else list(value)

    def u32(self): return self.unpack('I', 4)
    def i32(self): return self.unpack('i', 4)
    def boolean(self): return bool(self.unpack('B', 1))
    def vec(self): return self.unpack('ddd', 8)
    def color(self): return self.unpack('ffff', 4)
    def stamp(self): return self.i32() * 1_000_000_000 + self.u32()
    def string(self):
        n = self.u32()
        assert 0 < n <= 1_048_576 and self.at + n <= len(self.data)
        value = self.data[self.at:self.at+n]
        assert value[-1] == 0
        self.at += n
        return value[:-1].decode('utf-8')
    def header(self): return dict(stamp=self.stamp(), frame=self.string())
    def bytes(self):
        n = self.u32(); assert n <= 64 * 1024 * 1024
        assert self.at+n <= len(self.data)
        value = self.data[self.at:self.at+n]; self.at += n
        return value
    def count(self):
        n = self.u32(); assert n <= 1_000_000
        return n
    def done(self):
        assert len(self.data)-self.at < 8 and not any(self.data[self.at:])


def marker(reader, definition):
    value = dict(header=reader.header(), namespace=reader.string(), id=reader.i32(),
                 kind=reader.i32(), action=reader.i32(), translation=reader.vec(),
                 quaternion=reader.unpack('dddd', 8), scale=reader.vec(), color=reader.color(),
                 lifetime=reader.stamp(), locked=reader.boolean())
    value['points'] = [reader.vec() for _ in range(reader.count())]
    value['colors'] = [reader.color() for _ in range(reader.count())]
    fields = {line.split('#')[0].split()[-1] for line in definition.splitlines() if line.split('#')[0].split()}
    if 'texture_resource' in fields:
        reader.string(); reader.header(); reader.string(); reader.bytes()
        for _ in range(reader.count()): reader.unpack('ff', 4)
    value['text'], value['mesh'] = reader.string(), reader.string()
    if 'mesh_file' in fields: reader.string(); reader.bytes()
    value['embedded'] = reader.boolean()
    assert value['action'] in (0, 2, 3)
    return value


def rigid(translation, quaternion):
    q = np.asarray(quaternion, dtype=np.float64)
    if not np.any(q): q[3] = 1
    q /= np.linalg.norm(q)
    x, y, z, w = q
    out = np.eye(4)
    out[:3, :3] = [[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
                   [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                   [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]]
    out[:3, 3] = translation
    return out


def points(matrix, values):
    values = np.asarray(values, dtype=np.float64).reshape((-1, 3))
    return values @ matrix[:3, :3].T + matrix[:3, 3]


def color(value):
    return [min(255, max(0, math.floor(float(np.float32(v) * np.float32(255)) + .5))) for v in value]


def path_key(event):
    escape = lambda s: urllib.parse.quote(s, safe='-_.') if s else '%00'
    return '/ros_markers/' + escape(event['topic']) + '/' + escape(event['namespace']) + '/' + str(event['id'])


def norm_path(path): return path.replace('\\', '')


class MarkerOracle:
    def __init__(self, source):
        from mcap.reader import make_reader
        self.events, self.fixed, self.dynamic = [], {}, defaultdict(list)
        self.frames, self.channels = set(), Counter()
        self.messages = 0
        with source.open('rb') as stream:
            for schema, channel, message in make_reader(stream).iter_messages(log_time_order=False):
                self.channels[(channel.topic, schema.name if schema else '')] += 1
                if channel.message_encoding != 'cdr' or not schema:
                    continue
                if schema.name.endswith('TFMessage'):
                    reader = Cdr(message.data)
                    for _ in range(reader.count()):
                        header = reader.header(); child = reader.string()
                        translation, quaternion = reader.vec(), reader.unpack('dddd', 8)
                        parent, child = header['frame'].lstrip('/'), child.lstrip('/')
                        edge = dict(parent=parent, matrix=rigid(translation, quaternion),
                                    stamp=header['stamp'], log_time=message.log_time)
                        self.frames.update([parent, child])
                        if channel.topic.rstrip('/').endswith('tf_static'): self.fixed[child] = edge
                        else: self.dynamic[child].append(edge)
                    reader.done()
                elif schema.name.endswith(('MarkerArray', '/Marker')):
                    reader = Cdr(message.data)
                    count = reader.count() if schema.name.endswith('MarkerArray') else 1
                    self.messages += 1
                    for _ in range(count):
                        event = marker(reader, schema.data.decode())
                        event.update(topic=channel.topic, log_time=message.log_time,
                                     ordinal=len(self.events), sha256=hashlib.sha256(message.data).hexdigest())
                        event['path'] = path_key(event)
                        self.events.append(event)
                    reader.done()
        self.events.sort(key=lambda e: (e['log_time'], e['ordinal']))
        self.by_path = defaultdict(list)
        for event in self.events: self.by_path[event['path']].append(event)
        self.roots = self.frames - set(self.fixed) - set(self.dynamic)
        self.actions, self.kinds = Counter(e['action'] for e in self.events), Counter(e['kind'] for e in self.events)

    def world(self, frame, timestamp, clock):
        frame, transform, visited = frame.lstrip('/'), np.eye(4), set()
        assert frame in self.frames, ('Unknown recorded frame', frame)
        while True:
            assert frame not in visited, 'TF cycle'; visited.add(frame)
            edge = self.fixed.get(frame)
            if edge is None and frame in self.dynamic:
                candidates = [e for e in self.dynamic[frame] if e[clock] <= timestamp]
                assert candidates, ('Missing original TF at timestamp', frame, timestamp, clock)
                edge = max(candidates, key=lambda e: e[clock])
            if edge is None: return frame, transform
            transform = edge['matrix'] @ transform; frame = edge['parent']

    def matrix(self, event, cursor):
        stamp, clock = (cursor, 'log_time') if event['locked'] else (event['header']['stamp'] or event['log_time'], 'stamp')
        root, frame = self.world(event['header']['frame'], stamp, clock)
        assert np.isfinite(frame).all(), ('Unavailable original tracking frame',event['path'],stamp)
        assert len(self.roots) == 1 and root in self.roots, ('Disconnected ROS origins', self.roots, root)
        return frame @ rigid(event['translation'], event['quaternion'])

    def active(self, cursor):
        active = {}
        for event in self.events:
            if event['log_time'] > cursor: break
            for key, old in list(active.items()):
                if old['lifetime'] > 0 and old['log_time']+old['lifetime'] <= event['log_time']: del active[key]
            if event['action'] == 0: active[event['path']] = event
            elif event['action'] == 2: active.pop(event['path'], None)
            elif event['action'] == 3:
                active = {key:old for key,old in active.items() if old['topic'] != event['topic'] or (event['namespace'] and old['namespace'] != event['namespace'])}
            else: raise AssertionError(('Unsupported original marker action',event['action']))
        return {key:event for key,event in active.items() if event['lifetime'] <= 0 or cursor < event['log_time']+event['lifetime']}

    def lifecycle_boundaries(self):
        """Original boundaries with an effect distinguishable from other actions."""
        def affects(action, state):
            return (action['action'] in (0,2) and action['path']==state['path']) or (action['action']==3 and action['topic']==state['topic'] and (not action['namespace'] or action['namespace']==state['namespace']))
        result = []
        for event in self.events:
            if event['action'] == 0 and event['lifetime'] > 0:
                if sum(item['kind']=='expiry' for item in result) >= 8: continue
                time = event['log_time'] + event['lifetime']
                if not -(1 << 63) < time < (1 << 63)-1: continue
                # A coincident replacement/DELETE/DELETEALL would hide a broken TTL.
                if any(other['log_time']==time and affects(other,event) for other in self.events): continue
                before, after = self.active(time-1), self.active(time)
                if before.get(event['path'], {}).get('ordinal') == event['ordinal'] and after.get(event['path'], {}).get('ordinal') != event['ordinal']:
                    if sum(item['kind']=='expiry' for item in result) < 8:
                        result.append(dict(kind='expiry',time=time,cursors=[time-1,time,time+1],source_event=event['ordinal'],affected=[event['path']]))
            elif event['action'] == 3:
                if sum(item['kind']=='deleteall' for item in result) >= 8: continue
                time=event['log_time']
                if not -(1 << 63) < time < (1 << 63)-1: continue
                affected=[path for path,old in self.active(time-1).items() if affects(event,old) and (old['lifetime']<=0 or old['log_time']+old['lifetime']>time) and not any(other['log_time']==time and other['ordinal']!=event['ordinal'] and affects(other,old) for other in self.events)]
                if affected and sum(item['kind']=='deleteall' for item in result) < 8:
                    result.append(dict(kind='deleteall',time=time,cursors=[time-1,time,time+1],source_event=event['ordinal'],affected=sorted(affected)))
        return result

    def source_at(self, path, timestamp):
        events = self.by_path[path]
        index = bisect_right([e['log_time'] for e in events], timestamp)-1
        assert index >= 0 and events[index]['action'] == 0, ('No original ADD at delivered sample', path, timestamp)
        return events[index]


def parts(scene):
    for entity in scene['entities']:
        yield entity
        for attachment in entity.get('attachments', []): yield dict(entity, **attachment)


def pnts(payload):
    minimum, scale = np.array(struct.unpack_from('<3f', payload)), np.array(struct.unpack_from('<3f', payload, 24))
    count, flags, radius = struct.unpack_from('<IIf', payload, 36)
    assert flags in (1, 3, 5) and len(payload) == 48+count*(16 if flags == 5 else 12)
    quantized = np.frombuffer(payload, '<u2', count=count*4, offset=48).reshape((count, 4))[:, :3]
    rgba = np.frombuffer(payload, 'u1', count=count*4, offset=48+count*8).reshape((count, 4))
    return quantized * scale + minimum, rgba, scale, radius


def lines(payload):
    count, n, flags, radius = struct.unpack_from('<IIIf', payload)
    offsets = struct.unpack_from('<'+'I'*(count+1), payload, 16)
    xyz = np.frombuffer(payload, '<f4', count=n*3, offset=20+count*4).reshape((n, 3))
    rgba = np.frombuffer(payload, 'u1', count=count*4, offset=20+count*4+n*12).reshape((count, 4))
    assert offsets[0] == 0 and offsets[-1] == n and flags in (0, 4)
    return [xyz[offsets[i]:offsets[i+1]] for i in range(count)], rgba, radius


def instances(payload):
    primitive, flags, reserved, n = struct.unpack_from('<BBHI', payload)
    assert reserved == 0 and len(payload) == 8+n*44
    return primitive, [dict(position=struct.unpack_from('<3f',payload,8+i*44),
                           quaternion=struct.unpack_from('<4f',payload,20+i*44),
                           scale=struct.unpack_from('<3f',payload,36+i*44),
                           rgba=list(payload[48+i*44:52+i*44])) for i in range(n)]


class Peer:
    def __init__(self, socket):
        self.socket, self.blobs, self.recording, self.blueprint = socket, {}, None, None
        self.scene, self.hidden_mode = None, False
    async def send(self, **value): await self.socket.send(json.dumps(value)+'\n')
    async def receive(self):
        value = await asyncio.wait_for(self.socket.recv(), 120)
        if isinstance(value, bytes):
            assert not self.hidden_mode, 'Hidden views emitted binary resources'
            fourcc, minor, flags, identity, entity, length = struct.unpack_from('<4sHHQII', value)
            assert len(value) == 24+length and flags == 0
            if fourcc == b'VSMP':
                await self.send(type='video_ack', stream_id=struct.unpack_from('<I',value,24)[0], sample_id=identity)
            else: self.blobs[identity] = (fourcc, minor, value[24:])
            return None
        value = json.loads(value)
        assert value['type'] != 'error', value
        if value['type'] == 'recording': self.recording = value
        if value['type'] == 'blueprint': self.blueprint = value
        if value['type'] == 'scene': self.scene = value
        return value
    async def until(self, kind, predicate=lambda value: True, forbidden=()):
        for _ in range(10000):
            value = await self.receive()
            if value is None: continue
            assert value['type'] not in forbidden, ('Hidden view emitted',value['type'])
            if value['type'] == kind and predicate(value): return value
        raise AssertionError('Expected reply not received: '+kind)
    async def initialize(self, token):
        await self.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,
                        extensions=['entity_attachments','multi_view','video_streams'], decoders=['h264'],
                        budgets={'max_video_streams':4},ts_client=time.time())
        await self.until('blueprint')
        views = [v['view_id'] for v in self.blueprint['views'] if v['class'] in ('Spatial3D','EntityTree')]
        await self.send(type='subscribe_request',views=views)
        await self.until('subscription'); await self.until('scene')
        return views
    async def seek(self, cursor):
        await self.send(type='time_request',timeline='message_log_time',t=cursor,mode='paused')
        await self.until('time',lambda value: value['t']==cursor)
        return await self.until('scene',lambda value: value['t']==cursor)
    async def fetch(self, entities):
        ids = {identity for entity in entities for identity in entity.get('blob_ids',[])}
        missing = ids-self.blobs.keys()
        if missing:
            await self.send(type='blob_request',blob_ids=sorted(missing))
            while not ids <= self.blobs.keys(): await self.receive()
    async def hidden(self, views, cursor):
        await self.send(type='subscribe_request',views=[]);await self.until('subscription')
        self.hidden_mode = True
        await self.send(type='time_request',timeline='message_log_time',t=cursor,mode='paused')
        await self.until('time',forbidden=('scene','blueprint'))
        await self.send(type='subscribe_request',views=[]);await self.until('subscription',forbidden=('scene','blueprint'))
        self.hidden_mode = False
        await self.send(type='subscribe_request',views=views);await self.until('subscription');await self.until('scene')


def identity(scene):
    return sorted((norm_path(e['params'].get('entity_path','')), e['kind'], tuple(e.get('blob_ids',[])),
                   json.dumps(e.get('labels',[]),sort_keys=True)) for e in parts(scene))


async def verify_scan(peer, args):
    reference = json.loads((args.oracle/'registered-reference.json').read_text())
    calibration = json.loads(args.scan_mcap.with_suffix('.author-calibration.json').read_text())
    assert sha(args.scan_mcap) == calibration['recording_sha256']
    cases, seen = [], {}
    for index in [0, 1, 2, 3, 2, 0, 3]:
        sample = reference['samples'][index]; cursor = sample['log_time']
        scene = await peer.seek(cursor); entries = list(parts(scene))
        scan = next(e for e in entries if norm_path(e['params'].get('entity_path','')).startswith('/ros_scans/'))
        assert scan['kind']=='points' and not scan['params'].get('reason'), scan
        await peer.fetch([scan]); delivered, tolerances = [], []
        for blob in scan['blob_ids']:
            fourcc, _, payload = peer.blobs[blob]; assert fourcc == b'PNTS'
            xyz, rgba, scale, radius = pnts(payload); assert np.all(rgba[:,3]==255)
            delivered.extend(xyz);tolerances.append(float(max(scale))*.6+3e-5)
        delivered = np.asarray(delivered)
        assert len(delivered)==sample['valid_points']
        expected = np.asarray([ray['point'] for ray in sample['registered_rays_at_cursor']])
        error = np.max(np.abs(expected[:,None,:]-delivered[None,:,:]),axis=2).min(axis=1)
        assert np.max(error)<=max(tolerances), ('Original registered scan rays differ',float(np.max(error)),max(tolerances))
        cards = [e for e in entries if 'author' in e['params'].get('entity_path','') and e['kind']=='unsupported']
        assert cards and any('not recorded TF' in (e['params'].get('reason') or '') for e in cards), 'Author calibration provenance card missing'
        if cursor in seen: assert identity(scene)==seen[cursor], 'Repeat/reverse scan identity changed'
        seen[cursor]=identity(scene)
        cases.append(dict(cursor=cursor,source_ordinal=sample['ordinal'],points=len(delivered),source_rays_verified=len(expected),max_error=float(np.max(error)),source_payload_sha256=sample['sha256']))
    return dict(source=str(args.scan_mcap),sha256=sha(args.scan_mcap),license='MIT',calibration=calibration,
                cases=cases,registered_source_rays_verified=True,author_calibration_card=True)


def compare_marker(peer, entity, event, cursor, oracle):
    matrix = oracle.matrix(event,cursor)
    expected = points(matrix,event['points'])
    expected_colors = np.asarray([color(c) for c in (event['colors'] or [event['color']]*len(expected))],dtype=np.uint8)
    blobs = [peer.blobs[blob] for blob in entity.get('blob_ids',[])]
    kind=event['kind'];verified=[]
    if kind in (1,2,3,6,7):
        centers = expected if kind in (6,7) else points(matrix,[[0,0,0]])
        colors = expected_colors if kind in (6,7) else np.array([color(event['color'])])
        if kind == 3: centers = points(matrix, [[0,0,-event['scale'][2]*.5]])
        records=[]
        for fourcc, _, payload in blobs:
            assert fourcc==b'INST', (event['path'],fourcc)
            primitive, values=instances(payload);assert primitive=={1:0,2:1,3:3,6:0,7:1}[kind]
            records.extend(values)
        assert len(records)==len(centers),(event['path'],len(records),len(centers))
        actual=np.array([r['position'] for r in records]);assert np.max(np.abs(actual-centers),initial=0)<3e-5
        assert np.array_equal(np.array([r['rgba'] for r in records]),colors)
        dimensions = np.array(event['scale']) * np.array([.5,.5,1. if kind==3 else .5])
        wanted_basis = matrix[:3,:3] @ np.diag(dimensions)
        for record in records:
            actual_basis = rigid([0,0,0],record['quaternion'])[:3,:3] @ np.diag(record['scale'])
            assert np.max(np.abs(actual_basis-wanted_basis))<3e-5, ('INST orientation/scale differs from original TF+marker',event['path'])
        verified.append('INST')
    elif kind==8:
        actual=[];rgba=[]
        for fourcc,_,payload in blobs:
            assert fourcc==b'PNTS';xyz,colors,_,_=pnts(payload);actual.extend(xyz);rgba.extend(colors)
        actual=np.array(actual);assert len(actual)==len(expected)
        distance=np.max(np.abs(expected[:,None,:]-actual[None,:,:]),axis=2);order=np.argmin(distance,axis=1)
        assert distance[np.arange(len(expected)),order].max(initial=0)<3e-4
        assert np.array_equal(np.asarray(rgba)[order],expected_colors)
        verified.append('PNTS')
    elif kind in (4,5):
        strips=[expected] if kind==4 else list(expected.reshape((-1,2,3)))
        actual=[];rgba=[]
        for fourcc,_,payload in blobs:
            if fourcc==b'LINE':
                xyz,colors,radius=lines(payload);actual.extend(xyz);rgba.extend(colors)
                assert abs(radius-abs(event['scale'][0])*.5)<3e-6
            else:
                assert fourcc==b'MESH',fourcc
                n,tri=struct.unpack_from('<II',payload);xyz=np.frombuffer(payload,'<f4',count=n*3,offset=8).reshape((-1,3));colors=np.frombuffer(payload,'u1',count=n*4,offset=8+n*12).reshape((-1,4))
                # The source gradient tube includes exact endpoint centers. Prove
                # every source endpoint and its own original color survived.
                for i,p in enumerate(expected):
                    matches=np.max(np.abs(xyz-p),axis=1)<3e-5
                    assert np.any(matches & np.all(colors==expected_colors[i],axis=1)),('Gradient endpoint missing',event['path'],i)
                verified.append('MESH endpoint-gradient')
        if actual:
            assert len(actual)==len(strips)
            for a,b in zip(actual,strips): assert a.shape==b.shape and np.max(np.abs(a-b))<3e-5
            wanted=[color(event['color'])]*len(strips) if not event['colors'] else [color(event['colors'][0])] if kind==4 else [color(c) for c in event['colors'][::2]]
            assert np.array_equal(rgba,wanted)
            verified.append('LINE')
    elif kind==9:
        labels=entity.get('labels',[]);assert len(labels)==1
        label=labels[0];assert label['text']==event['text'] and label['rgba']==color(event['color'])
        assert np.max(np.abs(np.array(label['anchor'])-matrix[:3,3]))<3e-5
        verified.append('labels')
    else:
        raise AssertionError(('Authentic marker kind needs independent expected geometry',kind,event['path']))
    assert verified,(event['path'],entity['kind'])
    return verified


async def verify_markers(peer,args):
    oracle=MarkerOracle(args.marker_mcap)
    assert oracle.messages>0 and oracle.actions[0]>0
    deletes=[e for e in oracle.events if e['action']==2]
    first,last=oracle.events[0]['log_time'],oracle.events[-1]['log_time']
    cursors=sorted({first,last,*[first+(last-first)*i//5 for i in range(1,5)]})
    if deletes:cursors+=sorted({deletes[0]['log_time']-1,deletes[0]['log_time'],deletes[len(deletes)//2]['log_time']})
    lifecycle=oracle.lifecycle_boundaries()
    cursors+=sorted({time for boundary in lifecycle for time in boundary['cursors']})
    # Include genuine first usable tracking for every recorded marker key, rather
    # than pretending NaN ADD samples represent visible geometry.
    first_valid={}
    for event in oracle.events:
        if event['action']!=0 or event['path'] in first_valid: continue
        numeric=event['translation']+event['quaternion']+event['scale']+event['color']+[v for point in event['points'] for v in point]+[v for rgba in event['colors'] for v in rgba]
        if not np.isfinite(numeric).all(): continue
        try: oracle.matrix(event,event['log_time'])
        except AssertionError: continue
        first_valid[event['path']]=event['log_time']
    assert set(first_valid)=={e['path'] for e in oracle.events if e['action']==0}, 'An authentic marker key has no usable tracking evidence'
    cursors=sorted(set(cursors)|set(first_valid.values()))
    cursors += [cursors[-1],cursors[len(cursors)//2],cursors[0],cursors[-1]]
    seen,cases,verified_kinds={},[],set()
    for cursor in cursors:
        all_active=oracle.active(cursor)
        expected, invalid = {}, {}
        for path,event in all_active.items():
            try:
                numeric = event['translation']+event['quaternion']+event['scale']+event['color']+[v for point in event['points'] for v in point]+[v for rgba in event['colors'] for v in rgba]
                assert np.isfinite(numeric).all(), 'Nonfinite original marker geometry/color'
                oracle.matrix(event,cursor)
                expected[path]=event
            except AssertionError as error:
                invalid[path]=str(error)
        scene=await peer.seek(cursor)
        entities=[e for e in parts(scene) if norm_path(e['params'].get('entity_path','')).startswith('/ros_markers/') and (e.get('blob_ids') or e.get('labels'))]
        actual={norm_path(e['params']['entity_path']) for e in entities}
        assert actual==set(expected),('Marker lifecycle differs from original ADD/DELETE',cursor,sorted(actual-set(expected)),sorted(set(expected)-actual))
        await peer.fetch(entities)
        checked=[]
        for entity in entities:
            path=norm_path(entity['params']['entity_path']);params=entity['params'];assert not params.get('reason'),entity
            sample=int(params.get('sample_t',params.get('sample_time',cursor)))
            event=oracle.source_at(path,sample)
            kinds=compare_marker(peer,entity,event,cursor,oracle);verified_kinds.update(kinds)
            checked.append(dict(path=path,kind=event['kind'],source_time=event['log_time'],source_sha256=event['sha256'],checks=kinds))
        if cursor in seen: assert identity(scene)==seen[cursor],'Repeated marker seek changed content'
        seen[cursor]=identity(scene)
        diagnostic_entries = [e for e in parts(scene) if e['kind']=='unsupported' and e['params'].get('reason')]
        for path in invalid:
            assert any(norm_path(e['params'].get('entity_path',''))==path for e in diagnostic_entries), ('Unavailable source marker needs explicit diagnostic',path)
        cases.append(dict(cursor=cursor,active_markers=len(expected),invalid_source_diagnostics=invalid,verified=checked))
    warning_cards=[e for e in parts(scene) if e['kind']=='unsupported' and norm_path(e['params'].get('entity_path','')).startswith('/ros_channels/')]
    if any(not np.isfinite(edge['matrix']).all() for edges in oracle.dynamic.values() for edge in edges):assert any('invalid TF' in (e['params'].get('reason') or '') for e in warning_cards), 'Source invalid-TF warning card missing'
    if any('ActionPhase' in schema for _,schema in oracle.channels):assert any('/action' in (e['params'].get('reason') or '') and 'ActionPhase' in (e['params'].get('reason') or '') for e in warning_cards), 'Unconverted topic/schema card missing'
    missing=[]
    if not any(e['lifetime']>0 for e in oracle.events):missing.append('authentic finite-lifetime Marker events')
    if not oracle.actions[3]:missing.append('authentic Marker DELETEALL events')
    source_sha=sha(args.marker_mcap)
    receipt=json.loads(args.lifecycle_source_receipt.read_text()) if args.lifecycle_source_receipt else {}
    license=receipt.get('license') if receipt.get('sha256')==source_sha else None
    if not license:license='CC-BY-4.0' if source_sha=='9855f15293e6d4f12c792ee275d2ebfe07d63c628946cc002006480a0c3d871a' else 'unverified; consult original publisher'
    return dict(source=str(args.marker_mcap),sha256=source_sha,license=license,
                messages=oracle.messages,events=len(oracle.events),actions=dict(oracle.actions),marker_types=dict(oracle.kinds),
                unconverted_and_invalid_source_cards=len(warning_cards),
                roots=sorted(oracle.roots),verified_transports=sorted(verified_kinds),
                transports_absent_from_authentic_marker_corpus=sorted({'PNTS','LINE','INST','labels'}-verified_kinds),
                cases=cases,lifecycle_boundaries=lifecycle,missing_authentic_evidence=missing)


async def exercise(args,mode,token):
    import websockets
    async with websockets.connect(args.url,max_size=64*1024*1024+24,ping_interval=None) as socket:
        peer=Peer(socket);views=await peer.initialize(token)
        try:
            result=await (verify_scan(peer,args) if mode=='scan' else verify_markers(peer,args))
        except Exception as error:
            args.output.parent.mkdir(parents=True,exist_ok=True)
            (args.output.parent/(mode+'-failure-context.json')).write_text(json.dumps(dict(error=str(error),scene=peer.scene,recording=peer.recording,blueprint=peer.blueprint),indent=2)+'\n')
            raise
        await peer.hidden(views,result['cases'][0]['cursor'])
        prefixes = ('/ros_scans/','/ros_channels/') if mode=='scan' else ('/ros_markers/','/ros_channels/')
        generated=[e for e in peer.recording['entities'] if norm_path(e['path']).startswith(prefixes)]
        assert generated
        result['catalog_sources']=dict(Counter(e.get('source') for e in generated))
        if args.require_provenance: assert all(e.get('source')=='rerun-xr-lens' for e in generated), 'Converted source provenance missing from recording catalog'
        result['hidden_view_delivery_suppressed']=True
        result['hidden_extraction_evidence']='Wire proves no hidden snapshots/resources; source unit tests separately verify extraction guards.'
        result['same_store_id']=peer.recording['store_id']
        return result


def lifecycle_missing(oracle, receipt, source_sha256):
    boundaries=oracle.lifecycle_boundaries();missing=[]
    if not any(item['kind']=='expiry' for item in boundaries):missing.append('authentic positive lifetime with testable expiry')
    if not any(item['kind']=='deleteall' for item in boundaries):missing.append('authentic DELETEALL affecting active markers')
    if not receipt or receipt.get('classification')!='real-world-recording' or receipt.get('sha256')!=source_sha256 or not receipt.get('source_url') or not receipt.get('provenance_url'):
        missing.append('checksum-bound original-publisher real-world provenance receipt')
    if any(e['action']==3 and e['namespace'] for e in oracle.events) and (not receipt or receipt.get('deleteall_scope')!='namespace'):
        missing.append('verified source-version namespace DELETEALL semantics')
    return missing


async def run(args):
    if args.require_lifecycle:
        assert args.mode in ('markers','all'), 'Lifecycle qualification requires marker replay'
        oracle=MarkerOracle(args.marker_mcap)
        receipt=json.loads(args.lifecycle_source_receipt.read_text()) if args.lifecycle_source_receipt else None
        missing=lifecycle_missing(oracle,receipt,sha(args.marker_mcap))
        if missing:
            args.output.parent.mkdir(parents=True,exist_ok=True)
            args.output.write_text(json.dumps(dict(result='missing_authentic_evidence',authentic_lifecycle_accepted=False,source=str(args.marker_mcap),source_sha256=sha(args.marker_mcap),missing_authentic_evidence=missing,lifecycle_boundaries=oracle.lifecycle_boundaries(),hardware_verified=False),indent=2)+'\n')
            print('ROS lifecycle gate remains open: '+ '; '.join(missing))
            raise SystemExit(2)
    reports={}
    modes=['scan','markers'] if args.mode=='all' else [args.mode]
    for mode in modes:
        process=None;log=None;token=os.environ.get('RERUN_XR_TOKEN') or secrets.token_hex(24)
        try:
            if args.spawn:
                args.output.parent.mkdir(parents=True,exist_ok=True)
                log=(args.output.parent/f'{mode}-server.log').open('w')
                source=args.scan_mcap if mode=='scan' else args.marker_mcap
                bind=urllib.parse.urlparse(args.url).netloc
                process=subprocess.Popen([str(args.server),'--file',str(source),'--bind',bind],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
                deadline=time.monotonic()+300
                while True:
                    assert process.poll() is None, f'Owned ROS server exited; inspect {log.name}'
                    try:
                        with urllib.request.urlopen('http://'+bind+'/health',timeout=1) as response:
                            if response.status==200:break
                    except OSError:pass
                    assert time.monotonic()<deadline,'ROS source import timed out'
                    await asyncio.sleep(.2)
            reports[mode]=await exercise(args,mode,token)
        finally:
            if process is not None:
                process.terminate()
                try:process.wait(timeout=15)
                except subprocess.TimeoutExpired:process.kill();process.wait()
            if log:log.close()
    result=dict(result='passed',scope='authentic original-source ROS public wire; Unity/hardware acceptance separate',reports=reports,
                hardware_verified=False,missing_authentic_evidence=reports.get('markers',{}).get('missing_authentic_evidence',[]))
    result['authentic_lifecycle_accepted']=bool(args.require_lifecycle and not result['missing_authentic_evidence'])
    args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(result,indent=2)+'\n')
    print('PASS authentic ROS '+', '.join(modes)+' source geometry/lifecycle, forward/reverse/repeat and hidden delivery')


if __name__=='__main__':
    builds=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))
    datasets=Path(os.environ.get('RERUN_XR_DATASETS','/Volumes/M2_EXT_1/Development/Datasets'))
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode',choices=['scan','markers','all'],default='all')
    parser.add_argument('--url',default='ws://127.0.0.1:8798/ws')
    parser.add_argument('--spawn',action='store_true',help='Spawn and stop one owned source server at a time')
    parser.add_argument('--server',type=Path,default=Path(os.environ.get('RERUN_XR_SERVER',builds/'cargo/debug/rerun-xr-server')))
    parser.add_argument('--scan-mcap',type=Path,default=datasets/'m2/ros2-localization-tutorial/sensor-data-real.mcap')
    parser.add_argument('--marker-mcap',type=Path,default=datasets/'m2/egoviz-120/77e637de67a572c9a635cdf2273cdf59.mcap')
    parser.add_argument('--oracle',type=Path,default=builds/'m2/ros-source-oracle')
    parser.add_argument('--output',type=Path,default=builds/'ros/transport-verification.json')
    parser.add_argument('--require-provenance',action='store_true')
    parser.add_argument('--require-lifecycle',action='store_true',help='Require real-world provenance and independently checked lifetime/DELETEALL boundaries')
    parser.add_argument('--lifecycle-source-receipt',type=Path)
    asyncio.run(run(parser.parse_args()))
