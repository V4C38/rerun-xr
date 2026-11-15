#!/usr/bin/env python3
"""Owned unchanged ARModule/SDK0.32 -> XR host Go2 contract; no physical hardware.

Use the configured DimOS Python. --fixture-only proves actual ARModule behavior;
--server additionally tests the final native host and its source-bound controls.
Evidence labels simulated native motion and never claims physical stopping.
"""
from __future__ import annotations
import argparse
import base64
import importlib.util
import re
import ssl
import struct
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
import asyncio
import contextlib
import hashlib
import json
import math
import os
from pathlib import Path
import secrets
import signal
import socket
import subprocess
import sys
import time


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix('.next')
    temporary.write_text(json.dumps(value, indent=2, allow_nan=False)+'\n')
    temporary.replace(path)


def port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        return listener.getsockname()[1]


def costmap_mesh(frame, source):
    kind,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',frame)
    assert kind==b'MESH' and minor==1 and flags==0 and len(frame)==24+size,'Expected bounded minor1 MESH resource'
    vertices,indices=struct.unpack_from('<II',frame,24)
    assert (vertices,indices)==(4,6),'Live occupancy costmap must remain one four-vertex, two-triangle quad'
    positions=[list(struct.unpack_from('<3f',frame,32+i*12)) for i in range(4)]
    assert all(math.isfinite(v) for p in positions for v in p)
    assert frame[80:96]==bytes([255]*16),'Occupancy material must preserve its source texture without vertex tint'
    triangles=list(struct.unpack_from('<6I',frame,96))
    assert triangles==[i for triangle in source['triangle_indices'] for i in triangle]
    optional,texture=struct.unpack_from('<IQ',frame,120)
    assert optional&5==5 and optional&~7==0 and texture!=0,'Costmap MESH must declare UVs and a texture dependency'
    assert frame[132:136]==bytes([255]*4) and frame[136] in (1,2,3) and frame[137:140]==bytes(3)
    uv=[list(struct.unpack_from('<2f',frame,140+i*8)) for i in range(4)]
    assert uv==source['uv'],'Costmap UV orientation differs from the installed occupancy producer'
    assert len(frame)==172+(48 if optional&2 else 0)
    actual_distances=sorted(math.dist(a,b) for i,a in enumerate(positions) for b in positions[i+1:])
    expected_distances=sorted(math.dist(a,b) for i,a in enumerate(source['positions']) for b in source['positions'][i+1:])
    assert all(abs(a-b)<1e-5 for a,b in zip(actual_distances,expected_distances)),'Costmap physical dimensions changed'
    return {'mesh_blob_id':identity,'entity_idx':entity,'texture_blob_id':texture,'positions':positions,'uv':uv,'triangle_indices':triangles}


def costmap_texture(frame, source, expected):
    kind,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',frame)
    assert kind==b'IMG ' and minor==1 and flags==0 and len(frame)==24+size,'Missing minor1 IMG material dependency'
    width,height,encoding,colorspace,reserved=struct.unpack_from('<HHBBH',frame,24)
    expected_format=source['texture_format']
    assert (width,height)==(expected_format['width'],expected_format['height'])
    assert (encoding,colorspace,reserved)==(4,1,0),'Occupancy texture must retain top-down sRGB RGBA8 pixels'
    assert len(expected)==width*height*4 and len(frame)==32+len(expected)
    assert hashlib.sha256(expected).hexdigest()==source['texture_sha256']
    assert frame[32:]==expected,'SDK-to-host texture pixels differ from the installed occupancy LUT/row orientation'
    return {'texture_blob_id':identity,'width':width,'height':height,'encoding':'RGBA8','colorspace':'sRGB','source_pixel_sha256':source['texture_sha256'],'wire_pixel_sha256':hashlib.sha256(frame[32:]).hexdigest()}


def costmap_geometry_ids(part):
    draws=part.get('params',{}).get('mesh_draws')
    # The ordinary hello may receive baked legacy geometry rather than retained
    # draw parameters. Both declare immutable resource identities explicitly.
    values=[draw['blob_id'] for draw in draws] if draws is not None else part.get('blob_ids',[])
    assert values and len(values)<=32,'Missing or unbounded costmap geometry declarations'
    return list(dict.fromkeys(values))


def costmap_mesh_id(identities,frames):
    meshes=[identity for identity in identities if frames[identity][:4]==b'MESH']
    assert len(meshes)==1,'Occupancy producer must remain a single textured quad'
    return meshes[0]


class Peer:
    def __init__(self, ws, *, resources=False):
        self.ws, self.messages, self.serial = ws, [], 0
        self.resources=resources;self.blobs={}
        self.diagnostics=[];self.last_diagnostic=None
        self.task = asyncio.create_task(self.read())
    async def read(self):
        async for raw in self.ws:
            if isinstance(raw, bytes):
                if self.resources and raw[:4] in {b'MESH',b'IMG '}:
                    kind,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',raw)
                    assert minor==1 and flags==0 and len(raw)==24+size,'Invalid native resource frame'
                    self.blobs[identity]=raw
                    while len(self.blobs)>256:self.blobs.pop(next(iter(self.blobs)))
                continue
            for line in raw.splitlines():
                frame = json.loads(line)
                self.serial += 1
                if frame.get('type')=='go2_state':
                    backend=frame.get('backend') or {};interaction=backend.get('interaction') or {}
                    event={'type':'go2_transition','connected':backend.get('connected'),'error':backend.get('error'),'backend_generation':backend.get('generation'),
                        'source_generation':frame.get('source_generation'),'reacquisition_generation':frame.get('reacquisition_generation'),'ready':frame.get('ready'),
                        'reason':frame.get('reason'),'nav':backend.get('nav'),'candidate_id':frame.get('candidate_id'),
                        'authority_kind':(interaction.get('authority') or {}).get('kind'),'authority_held':(interaction.get('authority') or {}).get('held')}
                    if event!=self.last_diagnostic:self.diagnostics.append(event);self.last_diagnostic=event
                elif frame.get('type') in {'go2_result','error'}:
                    self.diagnostics.append(frame)
                self.diagnostics=self.diagnostics[-512:]
                self.messages.append((self.serial, frame))
                self.messages = self.messages[-256:]
    async def send(self, value):
        await self.ws.send(json.dumps(value, allow_nan=False)+'\n')
    async def wait(self, predicate, since=0, timeout=20):
        async with asyncio.timeout(timeout):
            while True:
                for serial, frame in reversed(self.messages):
                    if serial > since and frame.get('type')=='error':
                        raise RuntimeError('Peer protocol error: '+str(frame))
                    if serial > since and predicate(frame):
                        return frame
                if self.task.done():
                    await self.task
                    raise ConnectionError('Peer closed before expected response')
                await asyncio.sleep(.01)
    async def close(self):
        await self.ws.close()
        self.task.cancel()
        with contextlib.suppress(asyncio.CancelledError,Exception):
            await self.task


async def wait_file(path, predicate=lambda _: True, process=None, timeout=60):
    async with asyncio.timeout(timeout):
        while True:
            if process and process.poll() is not None:
                raise RuntimeError(f'Owned child exited {process.returncode}: {path}')
            if path.is_file():
                value = json.loads(path.read_text())
                if predicate(value):
                    return value
            await asyncio.sleep(.025)


class Fixture:
    def __init__(self, output):
        self.output, self.serial = output, 0
    async def command(self, action, **kwargs):
        self.serial += 1
        write_json(self.output/'fixture-command.json', {'id': self.serial, 'action': action, **kwargs})
        reply = await wait_file(self.output/'fixture-reply.json', lambda v: v['id'] == self.serial)
        assert not reply['error'], reply
        return reply
    async def state(self, predicate):
        return await wait_file(self.output/'fixture-state.json', predicate)


async def ar_contract(ready, fixture):
    import websockets
    peers = []
    async def connect():
        peer = Peer(await websockets.connect(ready['ar_endpoint'], max_size=4*1024*1024))
        peers.append(peer)
        await peer.send({'type':'hello_request','protocol_version':2,'ts_client':time.time()})
        hello = await peer.wait(lambda m:m.get('type')=='hello')
        state = await peer.wait(lambda m:m.get('type')=='interaction_state')
        assert hello['robot']['odom_scale_correction_factor'] == 1.25
        return peer, hello, state
    async def request(peer, identity, action, epoch, **kwargs):
        await peer.send({'type':'interaction_request','request_id':identity,'action':action,'epoch':epoch,**kwargs})
        return await peer.wait(lambda m:m.get('type')=='interaction_result' and m.get('request_id')==identity)
    cases = []
    try:
        a, ah, initial = await connect()
        b, bh, _ = await connect()
        assert ah['client_id'] != bh['client_id']
        epoch, pose = initial['epoch'], {'position':[1.25,0.,0.], 'orientation':[0.,0.,0.,1.]}
        grant = await request(a,'draft','acquire',epoch,kind='navigation_planning',source_id='fixture',acquisition_id='draft',**pose)
        assert grant['status']=='accepted', grant
        denied = await request(b,'competing','acquire',epoch,kind='navigation_planning',source_id='other',acquisition_id='other',**pose)
        assert denied['status']=='busy', denied
        cancelled = await request(a,'cancel','cancel',epoch,lease_id=grant['lease_id'])
        assert cancelled['status']=='accepted'
        assert not (await fixture.command('snapshot'))['goals']
        cases.extend(['independent_controller_identities','competing_client_busy','cancel_sends_no_native_goal'])
        grant = await request(a,'execute-draft','acquire',epoch,kind='navigation_planning',source_id='fixture',acquisition_id='execute',**pose)
        assert grant['status']=='accepted'
        lease = grant['lease_id']
        released = await request(a,'freeze','release',epoch,lease_id=lease,sequence=1,**pose)
        assert released['status']=='accepted'
        assert not (await fixture.command('snapshot'))['goals']
        confirmed = await request(a,'confirm','confirm',epoch,lease_id=lease,sequence=2,**pose)
        assert confirmed['status']=='accepted',confirmed
        native = await fixture.state(lambda v:len(v['goals'])==1)
        assert all(abs(x-y)<1e-6 for x,y in zip(native['goals'][0]['position'],[1.,0.,0.])),native
        replayed = await request(a,'duplicate-confirm','confirm',epoch,lease_id=lease,sequence=2,**pose)
        assert replayed['status']!='accepted'
        assert len((await fixture.command('snapshot'))['goals'])==1
        moving=await a.wait(lambda m:m.get('type')=='interaction_state' and m.get('active_goal') is not None)
        assert moving['motion_busy'] is False, 'Upstream motion_busy describes arm operations, never infer navigation idle from it'
        cases.append('navigation_active_even_when_motion_busy_false')
        cases.extend(['release_freezes_without_executing','confirm_executes_once','native_xy_correction_exactly_once','retired_lease_rejected'])
        mark = a.serial
        await fixture.command('finish',phase='succeeded',goal_ts=native['goals'][0]['ts']-1)
        await asyncio.sleep(.15)
        assert not any(m.get('type')=='state' and m.get('nav',{}).get('outcome')=='succeeded' for n,m in a.messages if n>mark)
        await fixture.command('finish')
        await a.wait(lambda m:m.get('type')=='state' and m.get('nav',{}).get('outcome')=='succeeded',since=mark)
        cases.append('terminal_status_correlated_to_native_goal_stamp')
        before = (await fixture.command('snapshot'))['stops'];mark=a.serial
        await b.send({'type':'estop_request'})
        await fixture.state(lambda v:v['stops']>before)
        stopped=await a.wait(lambda m:m.get('type')=='state' and ('safety' not in m or m['safety'].get('stopped')),since=mark)
        cases.append('unowned_stop_reaches_native_port')
        # Native RPC acknowledgement is synthetic; it does not establish physical braking.
        cases.append('stop_receipt_not_claimed_as_physical_stopping')
        if 'safety' in stopped:
            first=stopped['safety'];assert first['stopped'] and first.get('stop_id')
            blocked=await request(a,'latched-acquire','acquire',epoch,kind='navigation_planning',source_id='fixture',acquisition_id='latched',**pose)
            assert blocked['status']=='rejected' and blocked['code']=='operation_stopped',blocked
            await fixture.command('recovery_delay',seconds=.3)
            mark=a.serial;await b.send({'type':'estop_request'})
            pending=await a.wait(lambda m:m.get('type')=='state' and m.get('safety',{}).get('stopped')
                and m['safety'].get('stop_id')!=first['stop_id'] and not m['safety'].get('can_resume'),since=mark)
            second=pending['safety'];assert second['stop_id']!=first['stop_id']
            await a.send({'type':'resume_operation_request','epoch':epoch,'stop_id':second['stop_id']})
            check_mark=a.serial;await a.send({'type':'state_request'});check=await a.wait(lambda m:m.get('type')=='state',since=check_mark)
            assert check['safety']['stopped'],'Resume released the latch before native recovery acknowledgement'
            await a.wait(lambda m:m.get('type')=='state' and m.get('safety',{}).get('can_resume') is True,since=mark)
            for bad_epoch,bad_id in [(epoch+'-stale',second['stop_id']),(epoch,first['stop_id'])]:
                mark=a.serial;await a.send({'type':'resume_operation_request','epoch':bad_epoch,'stop_id':bad_id})
                await a.send({'type':'state_request'})
                check=await a.wait(lambda m:m.get('type')=='state',since=mark)
                assert check['safety']['stopped'] and check['safety']['stop_id']==second['stop_id']
            prior=await fixture.command('snapshot');mark=a.serial
            for controller in (a,b):await controller.send({'type':'resume_operation_request','epoch':epoch,'stop_id':second['stop_id']})
            resumed=await a.wait(lambda m:m.get('type')=='state' and m.get('safety',{}).get('stopped') is False,since=mark)
            assert resumed['safety']['can_resume'] is False and not resumed['safety'].get('stop_id')
            after=await fixture.command('snapshot');assert after['goals']==prior['goals'] and after['stops']==prior['stops'] and not after['active']
            await fixture.command('recovery_delay',seconds=0.)
            cases.extend(['canonical_stop_latch_rotates_identity','latched_navigation_admission_rejected',
                'resume_waits_for_native_recovery_acknowledgement','stale_resume_epoch_and_stop_identity_rejected',
                'competing_resume_releases_latch_without_replaying_motion'])
        else:
            cases.append('legacy_backend_without_safety_facts_remains_compatible')
        # Current dimos-ar allows another connected client to cancel an exact
        # manual goal without latching E-stop. Exercise the production callback,
        # including stale identities and deduplication, rather than mocking it.
        grant=await request(a,'cancel-target-draft','acquire',epoch,kind='navigation_planning',source_id='fixture',acquisition_id='cancel-target',**pose)
        assert grant['status']=='accepted',grant
        lease=grant['lease_id']
        assert (await request(a,'cancel-target-release','release',epoch,lease_id=lease,sequence=1,**pose))['status']=='accepted'
        mark=a.serial
        assert (await request(a,'cancel-target-confirm','confirm',epoch,lease_id=lease,sequence=2,**pose))['status']=='accepted'
        active=await a.wait(lambda m:m.get('type')=='interaction_state' and m.get('active_goal') is not None,since=mark)
        goal_ts=active['active_goal']['ts']
        prior=await fixture.command('snapshot')
        for identity,bad_epoch,bad_ts in [('cancel-stale-epoch',epoch+'-stale',goal_ts),('cancel-stale-goal',epoch,goal_ts-1)]:
            rejected=await request(b,identity,'cancel_navigation',bad_epoch,goal_ts=bad_ts)
            assert rejected['status']!='accepted',rejected
        assert (await fixture.command('snapshot'))['stops']==prior['stops']
        mark=a.serial
        cancelled=await request(b,'cancel-active-goal','cancel_navigation',epoch,goal_ts=goal_ts)
        assert cancelled['status']=='accepted',cancelled
        await a.wait(lambda m:m.get('type')=='interaction_state' and m.get('active_goal') is None,since=mark)
        idle=await a.wait(lambda m:m.get('type')=='state' and m.get('nav',{}).get('state')=='idle',since=mark)
        assert not idle.get('safety',{}).get('stopped'),idle
        after=await fixture.state(lambda v:v['stops']>prior['stops'])
        duplicate=await request(b,'cancel-active-goal','cancel_navigation',epoch,goal_ts=goal_ts)
        assert duplicate==cancelled
        assert (await fixture.command('snapshot'))['stops']==after['stops']
        assert (await fixture.command('snapshot'))['goals']==prior['goals']
        cases.extend(['observer_cancels_exact_goal_without_estop_latch','stale_goal_and_epoch_cannot_cancel_navigation',
                      'navigation_cancellation_is_idle_and_deduplicated'])
        return cases
    finally:
        for peer in reversed(peers):
            await peer.close()


def pinned_qr_credentials(status_origin, tls_port, output=None):
    """Scan the actual loopback status QR and resolve its production pinned bootstrap."""
    import cv2
    import numpy as np
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(status_origin+'/api/status',timeout=5) as response:
        status=json.load(response)
    with opener.open(status_origin+'/api/qr.svg',timeout=5) as response:
        svg_bytes=response.read()
        svg=ET.fromstring(svg_bytes)
    width,height=int(svg.attrib['width']),int(svg.attrib['height'])
    assert 1<=width<=1024 and 1<=height<=1024
    pixels=np.full((height,width),255,dtype=np.uint8)
    path=next(node.attrib['d'] for node in svg if node.tag.endswith('path'))
    for match in re.finditer(r'M(\d+) (\d+)h(\d+)v(\d+)H(\d+)V(\d+)',path):
        x,y,w,h,_,_=map(int,match.groups());pixels[y:y+h,x:x+w]=0
    if output is not None:
        output=Path(output)
        (output/'pairing-qr.svg').write_bytes(svg_bytes)
        cv2.imwrite(str(output/'pairing-qr.png'),pixels)
    # OpenCV can detect a valid production QR but fail decoding at its native
    # 539px raster. The same modules decode at half scale; never change the QR
    # payload or obtain credentials from the plaintext status response.
    attempts=[];code=''
    for label,image in [('native',pixels),('half',cv2.resize(pixels,(round(width/2),round(height/2)),interpolation=cv2.INTER_NEAREST))]:
        code,points,_=cv2.QRCodeDetector().detectAndDecode(image)
        attempts.append({'scale':label,'width':image.shape[1],'height':image.shape[0],
            'detected':points is not None,'decoded':bool(code),'decoded_sha256':hashlib.sha256(code.encode()).hexdigest() if code else None})
        if code:break
    if output is not None:
        write_json(output/'pairing-qr-scan.json',{'actual_status_svg':True,'same_raster_nearest_neighbor_only':True,
            'svg_sha256':hashlib.sha256(svg_bytes).hexdigest(),'gray_sha256':hashlib.sha256(pixels.tobytes()).hexdigest(),'attempts':attempts})
    assert code.startswith('rerun-xr://'), 'Actual status QR did not decode'
    compact=urllib.parse.urlparse(code);query=urllib.parse.parse_qs(compact.query)
    pem=ssl.get_server_certificate(('127.0.0.1',tls_port))
    fingerprint=hashlib.sha256(ssl.PEM_cert_to_DER_cert(pem)).hexdigest()
    assert fingerprint==status['identity']['certificate_sha256'],'Local status/TLS identity mismatch'
    context=ssl.create_default_context(cadata=pem)
    if compact.path=='/q':
        raw=base64.urlsafe_b64decode(query['c'][0]+'='*((4-len(query['c'][0])%4)%4)).hex()
        secure=urllib.request.build_opener(urllib.request.ProxyHandler({}),urllib.request.HTTPSHandler(context=context))
        request=urllib.request.Request(f'https://127.0.0.1:{tls_port}/pair/qr',data=json.dumps({'code':raw}).encode(),headers={'Content-Type':'application/json'})
        with secure.open(request,timeout=5) as response:
            resolved=json.load(response)['uri']
    else:
        resolved=code  # Retained qualified hosts may advertise the original complete QR.
    parsed=urllib.parse.urlparse(resolved);fields=urllib.parse.parse_qs(parsed.query)
    assert fields['fp'][0]==fingerprint
    assert fields['server'][0]==status['identity']['server_id'] and fields['source'][0]==status['identity']['source_id']
    return resolved,fields['token'][0],status['identity'],context


async def host_contract(args, ready, fixture, env, children, logs, actual_ar_cases=()):
    import websockets
    spec=importlib.util.spec_from_file_location('qualified_native_build',args.repo/'scripts/qualified-native-build.py')
    native_identity=importlib.util.module_from_spec(spec);spec.loader.exec_module(native_identity)
    config = {'schema':1,'ar_endpoint':ready['ar_endpoint'],'rerun_proxy':ready['rerun_proxy'],
              'python':str(args.dimos_python),'same_stack':True,'application_id':'go2-demo-fixture'}
    config_path=args.output/'showcase.json';write_json(config_path,config)
    wsport,statusport=port(),port()
    hostlog=(args.output/'host.log').open('w');logs.append(hostlog)
    host=subprocess.Popen([str(args.server),'--go2-showcase',str(config_path),'--bind',f'127.0.0.1:{wsport}',
        '--tls','--status-bind',f'127.0.0.1:{statusport}','--no-discovery'],cwd=args.repo,env=env,stdout=hostlog,stderr=subprocess.STDOUT,start_new_session=True)
    children.append(host)
    deadline=time.monotonic()+120
    while True:
        if host.poll() is not None:raise RuntimeError('Final host exited; inspect host.log')
        try:
            credentials,token,identity,context=await asyncio.to_thread(pinned_qr_credentials,f'http://127.0.0.1:{statusport}',wsport,args.output)
            break
        except OSError:
            if time.monotonic()>deadline:raise TimeoutError('Host TLS/status startup')
            await asyncio.sleep(.1)
    endpoint=f'wss://127.0.0.1:{wsport}/rerun-xr'
    peer=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024),resources=True)
    heartbeat=None;camera=None
    request_id=0;send_lock=asyncio.Lock();requested_actions={}
    async def send(action,**fields):
        nonlocal request_id
        async with send_lock:
            request_id+=1;identity_id=request_id;requested_actions[identity_id]=action
            await peer.send({'type':'go2_request','request_id':identity_id,'action':action,**fields})
        return await peer.wait(lambda m:m.get('type')=='go2_result' and m.get('request_id')==identity_id)
    async def renew():
        while True:
            await send('heartbeat');await asyncio.sleep(.25)
    try:
        await peer.send({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':token,'host_identity':identity,
                         'ts_client':time.time(),'extensions':['go2_demo','live','selection','multi_view','entity_attachments','retained_placements','paged_replay']})
        hello=await peer.wait(lambda m:m.get('type')=='hello')
        assert 'go2_demo' in hello.get('extensions',[]),'Host failed to negotiate Go2 controls'
        heartbeat=asyncio.create_task(renew())
        await peer.send({'type':'time_request','mode':'follow_live'})
        state=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('ready'),timeout=60)
        assert state['store_id'] and state['timeline']=='log_time' and state['costmap_path']=='/world/global_costmap'
        count=len((await fixture.command('snapshot'))['goals'])
        bad=await send('confirm',candidate_id='stale-invented',source_generation=state['source_generation'])
        assert not bad['ok']
        assert len((await fixture.command('snapshot'))['goals'])==count
        await send('workspace',visible=True)
        def fresh_state(outline=False):
            return lambda m:m.get('type')=='go2_state' and m.get('ready') and m.get('offer_id') is not None and (not outline or m.get('outline_eligible'))
        state=await peer.wait(fresh_state(True),timeout=30)
        scene=await peer.wait(lambda m:m.get('type')=='scene' and bool(m.get('entities')))
        scene=await peer.wait(lambda m:m.get('type')=='scene' and any(e.get('params',{}).get('entity_path')=='/world/lidar' and e.get('kind')=='points' for e in m.get('entities',[])))
        def lidar_blobs(value):
            return frozenset(blob for entity in value.get('entities',[]) for part in [entity]+entity.get('attachments',[])
                if part.get('kind')=='points' and part.get('params',{}).get('entity_path')=='/world/lidar'
                for blob in part.get('blob_ids',[]))
        first_lidar=lidar_blobs(scene)
        assert first_lidar,'Live LiDAR scene omitted its immutable point resources'
        lidar_revisions=[sorted(first_lidar)]
        for _ in range(2):
            changed=await peer.wait(lambda m:m.get('type')=='scene' and bool(lidar_blobs(m)) and sorted(lidar_blobs(m)) not in lidar_revisions,timeout=15)
            lidar_revisions.append(sorted(lidar_blobs(changed)))
        write_json(args.output/'live-lidar-resources.json',{'synthetic':True,'source_path':'/world/lidar',
            'immutable_point_blob_ids':lidar_revisions,'unique_revisions':len(lidar_revisions),
            'payload_changes_each_sdk_tick':True,'gpu_rendering_verified':False})
        part=next(e for e in scene['entities'] if e.get('params',{}).get('entity_path')==state['costmap_path'] and e['kind']=='mesh')
        view=part['view_id']
        source=json.loads((args.output/'costmap-source.json').read_text())
        geometry_ids=costmap_geometry_ids(part)
        await peer.send({'type':'blob_request','blob_ids':geometry_ids})
        await peer.wait(lambda _:all(blob in peer.blobs for blob in geometry_ids),timeout=15)
        mesh_id=costmap_mesh_id(geometry_ids,peer.blobs)
        mesh_material=costmap_mesh(peer.blobs[mesh_id],source)
        texture_id=mesh_material['texture_blob_id']
        assert texture_id in set(part.get('blob_ids',[])+part.get('resource_blob_ids',[])),'Scene owner omitted its costmap texture dependency'
        await peer.send({'type':'blob_request','blob_ids':[texture_id]})
        await peer.wait(lambda _:texture_id in peer.blobs,timeout=15)
        texture_material=costmap_texture(peer.blobs[texture_id],source,(args.output/'costmap-source.rgba').read_bytes())
        assert mesh_material['texture_blob_id']==texture_material['texture_blob_id']
        write_json(args.output/'costmap-material.json',{'result':'passed','installed_occupancy_producer':True,
            'mesh':mesh_material,'texture':texture_material,'declared_owner_dependency':True,'actual_wire_resources_fetched':True})
        spec=importlib.util.spec_from_file_location('go2_camera_fixture',args.repo/'tests/fixtures/go2-demo/camera.py')
        camera_fixture=importlib.util.module_from_spec(spec);spec.loader.exec_module(camera_fixture)
        camera=Peer(await websockets.connect(f'wss://127.0.0.1:{wsport}/go2-camera',ssl=context,max_size=8192))
        await camera.send({'type':'go2_camera_hello','token':token,'host_identity':identity,'ticket':state['camera_ticket']})
        camera_ready=await camera.wait(lambda m:m.get('type')=='go2_camera_ready')
        capture_id=0
        async def detect(current,*,distance=1.,marker_id=0,reacquisition=None,period=None):
            nonlocal capture_id
            capture_id+=1
            native_position=(await fixture.state(lambda _:True))['position']
            room_position=[.2-native_position[1],native_position[2],-1.3-native_position[0]]
            # Scene/resource setup may outlive an otherwise valid ready frame.
            # Bind this new exposure to this source's current camera generation;
            # explicit stale overrides remain the negative-test path.
            observed_reacquisition=reacquisition
            if observed_reacquisition is None:
                latest=next((frame for _,frame in reversed(peer.messages) if frame.get('type')=='go2_state'
                    and frame.get('source_generation')==current['source_generation']),current)
                observed_reacquisition=latest['reacquisition_generation']
            header,gray,expected=camera_fixture.synthetic_frame(distance=distance,marker_id=marker_id,capture=capture_id,translation=room_position)
            header.update(session_generation=current['source_generation'],reacquisition_generation=observed_reacquisition)
            header['capture_time_ns']=time.monotonic_ns()
            encoded=json.dumps(header,separators=(',',':')).encode()
            await camera.ws.send(struct.pack('<I',len(encoded))+encoded+gray)
            response=await camera.wait(lambda m:m.get('type')=='go2_observation' and m.get('capture_id')==capture_id)
            await asyncio.sleep(.21 if period is None else max(0.,period-(time.monotonic_ns()-header['capture_time_ns'])/1e9))
            return response,header,gray,expected
        async def qualified(current,**options):
            for _ in range(8):
                result=await detect(current,**options)
                if result[0].get('qualified'):
                    return result
                assert result[0].get('reason') in {'Waiting for measured stationary robot','Waiting for stable stationary robot sightings'},result[0]
            raise AssertionError('Actual marker observations never established stable stationary qualification')
        # A single PnP result is deliberately insufficient: exercise the four-sighting gate.
        initial,_,_,_=await detect(state)
        assert not initial['qualified'] and initial.get('reason') in {'Waiting for measured stationary robot','Waiting for stable stationary robot sightings'},initial
        first,header,gray,expected=await qualified(state)
        assert first['qualified'],first
        import numpy as np
        actual=np.asarray(first['room_from_base']).reshape(4,4)
        assert np.linalg.norm(actual[:3,3]-expected[:3,3])<.02
        # Once acquired, a static outline must survive rolling-window expiry.
        # The native admission limit is5Hz; pace from exposure at4Hz rather than
        # allowing worker completion time to accidentally lower the capture rate.
        continuity_path=args.output/'continuous-static-observations.json'
        observations=[{'capture_time_ns':header['capture_time_ns'],'observation':first}]
        started_capture=header['capture_time_ns']
        for _ in range(16):
            observed,captured,_,expected_static=await detect(state,period=.25)
            observations.append({'capture_time_ns':captured['capture_time_ns'],'observation':observed})
            elapsed=(captured['capture_time_ns']-started_capture)/1e9
            write_json(continuity_path,{'result':'running' if observed.get('qualified') else 'failed',
                'actual_authenticated_worker':True,'target_capture_hz':4.,'elapsed_seconds':elapsed,'observations':observations})
            assert observed.get('qualified') is True,'Stationary outline flickered across observation-window expiry: '+str(observed)
            assert np.linalg.norm(np.asarray(observed['room_from_base']).reshape(4,4)[:3,3]-expected_static[:3,3])<.02
            if elapsed>=2.:break
        assert elapsed>=2.,'Continuous qualification must span at least two seconds after acquisition'
        intervals=[(b['capture_time_ns']-a['capture_time_ns'])/1e9 for a,b in zip(observations,observations[1:])]
        assert all(.2<=gap<=1/3 for gap in intervals),'Continuous qualification must exercise actual admitted3–5Hz exposures: '+str(intervals)
        write_json(continuity_path,{'result':'passed','actual_authenticated_worker':True,'target_capture_hz':4.,
            'elapsed_seconds':elapsed,'capture_intervals_seconds':intervals,'observations':observations})
        second,_,_,_=await qualified(state,distance=.8)
        assert second['qualified'] and np.linalg.norm(np.asarray(second['room_from_base']).reshape(4,4)[:3,3]-actual[:3,3])<.02
        miss,_,_,_=await detect(state,marker_id=1)
        assert not miss['qualified']
        after_miss,_,_,_=await detect(state)
        assert not after_miss['qualified'],'A real marker miss must retire the previously qualified sighting window'
        assert (await qualified(state))[0]['qualified'],'Fresh sightings must reacquire after a real marker miss'
        write_json(args.output/'camera-frame.json',header)
        (args.output/'camera-frame.gray').write_bytes(gray)
        async def candidate(destination=(.5,0.,0.)):
            since=peer.serial
            state=await peer.wait(fresh_state(),since=since,timeout=15)
            result=await send('candidate',offer_id=state['offer_id'],source_generation=state['source_generation'],
                view_id=state.get('offer_view_id',view),entity_path=state['costmap_path'],space_origin='/',sample_time=state['offer_sample_time'],position=list(destination),yaw=0.)
            assert result['ok'],result
            return state,result
        resume_events=[]
        async def explicit_resume_after_stop(label,current):
            safety=current.get('backend',{}).get('safety')
            if safety is None:return current  # Legacy upstream has no latch or Resume feature.
            assert safety['stopped'],label+': expected a canonical explicit Stop latch'
            mark=peer.serial
            if not safety['can_resume'] or (current['backend'].get('interaction') or {}).get('authority') is not None:
                current=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('safety',{}).get('can_resume')
                    and (m['backend'].get('interaction') or {}).get('authority') is None,since=mark,timeout=15)
            safety=current['backend']['safety'];epoch=current['backend']['interaction']['epoch']
            prior=await fixture.command('snapshot')
            for bad_epoch,bad_id in [(epoch+'-stale',safety['stop_id']),(epoch,safety['stop_id']+'-stale')]:
                bad=await send('resume',source_generation=current['source_generation'],epoch=bad_epoch,stop_id=bad_id)
                assert not bad['ok'],'Stale Resume credentials were accepted'
            result=await send('resume',source_generation=current['source_generation'],epoch=epoch,stop_id=safety['stop_id'])
            assert result['ok'],result
            resumed=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('safety',{}).get('stopped') is False,since=mark)
            after=await fixture.command('snapshot')
            assert after['goals']==prior['goals'] and after['stops']==prior['stops'] and not after['active'],'Resume replayed or stopped native motion'
            resume_events.append({'label':label,'stop_id':safety['stop_id'],'epoch':epoch,'native_goals':len(after['goals']),'native_stops':after['stops'],'canonical_resumed':True})
            return resumed
        async def replay_completed_assets():
            # Exercise legal fallback retrieval after the actual server's automatic bulk push.
            for repetition in range(2):
                async with asyncio.timeout(3):
                    while True:
                        replay=await fixture.command('replay_assets')
                        if replay.get('assets_replayed',0)>0:break
                        await asyncio.sleep(.05)
                await asyncio.sleep(.15)
        state,draft=await candidate()
        await replay_completed_assets()
        assert (await send('cancel'))['ok']
        assert len((await fixture.command('snapshot'))['goals'])==count
        await fixture.command('effective_offset',offset=[.08,0.,0.])
        state,draft=await candidate()
        if not args.provisional:
            def owned_python_children():
                rows=subprocess.check_output(['ps','-axo','pid=,ppid=,comm='],text=True)
                result=[]
                for row in rows.splitlines():
                    fields=row.split(None,2)
                    if len(fields)==3 and int(fields[1])==host.pid and Path(fields[2]).name.lower().startswith('python'):
                        result.append(int(fields[0]))
                return result
            status=state.get('detector_status') or {}
            assert status.get('available') is True and isinstance(status.get('generation'),int),'Final host must advertise bounded detector recovery'
            children_pids=owned_python_children()
            assert len(children_pids)==1,'Refuse to terminate an unidentified/non-owned detector process'
            worker_pid=children_pids[0];before_restart=peer.serial
            os.kill(worker_pid,signal.SIGKILL)
            unavailable=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('detector_status',{}).get('available') is False,since=before_restart,timeout=10)
            assert not unavailable['outline_eligible'] and unavailable.get('candidate_id')==draft['candidate_id']
            state=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('detector_status',{}).get('available') is True and m['detector_status'].get('generation',0)>status['generation'] and m.get('outline_eligible'),since=before_restart,timeout=45)
            assert state['candidate_id']==draft['candidate_id'],'Detector recovery must preserve the unexecuted draft'
            assert worker_pid not in owned_python_children(),'Failed detector child must be reaped before replacement qualification'
            recovered,_,_,_=await qualified(state)
            assert recovered['qualified'] and len((await fixture.command('snapshot'))['goals'])==count
        old_reacquisition=state['reacquisition_generation']
        result=await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation'])
        assert result['ok'],result
        native=await fixture.state(lambda v:len(v['goals'])==count+1)
        assert np.linalg.norm(np.asarray(native['goals'][-1]['position'])-np.asarray([.5,0.,0.]))<1e-5,native
        effective=await peer.wait(lambda m:m.get('type')=='go2_state' and len(((m.get('backend',{}).get('interaction') or {}).get('active_goal') or {}).get('path_poses',[]))>=2,timeout=15)
        await replay_completed_assets()
        effective_pose=effective['backend']['interaction']['active_goal']['pose']
        assert np.linalg.norm(np.asarray(effective_pose[:3])-np.asarray([.725,0.,0.]))<1e-5,effective_pose
        duplicate=await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation'])
        assert not duplicate['ok']
        # ARModule and the SDK publish the same moving robot on independent
        # schedules. A fresh300ms SDK delay must not be mistaken for another
        # source/frame, including the final native pose/heading step at arrival.
        skew_generation=effective['source_generation'];skew_stops=native['stops'];skew_mark=peer.serial
        skew_path=args.output/'pose-stream-skew.json';skew_frames=[];skew_started=time.monotonic()
        await fixture.command('sdk_pose_delay',seconds=.3)
        await fixture.command('move_native',delta=[-.5,.15,0.],yaw_delta=.55,seconds=.65)
        cursor=skew_mark
        async def observe_skew(seconds):
            nonlocal cursor
            deadline=time.monotonic()+seconds
            while time.monotonic()<deadline:
                for serial,frame in peer.messages:
                    if serial>cursor:
                        cursor=max(cursor,serial)
                        if frame.get('type')=='go2_state':
                            backend=frame.get('backend') or {}
                            skew_frames.append({'source_generation':frame['source_generation'],'ready':frame.get('ready'),'reason':frame.get('reason'),
                                'motion_phase':frame.get('motion_phase'),'nav':backend.get('nav'),'pose':backend.get('pose')})
                await asyncio.sleep(.02)
        await observe_skew(.75)
        before_finish=await fixture.command('snapshot')
        # On the old host a false binding retirement may already have stopped
        # the goal. Still publish its correlated terminal status for the RED
        # oracle, rather than failing on a fixture's missing-goal precondition.
        if before_finish['active']:await fixture.command('finish')
        else:await fixture.command('finish',goal_ts=native['goals'][-1]['ts'])
        await observe_skew(.85)
        after_finish=await fixture.command('snapshot')
        write_json(skew_path,{'result':'running','sdk_pose_delay_seconds':.3,'native_translation_delta':[-.5,.15,0.],
            'native_yaw_delta_rad':.55,'movement_seconds':.65,'initial_source_generation':skew_generation,
            'initial_stops':skew_stops,'before_finish':before_finish,'after_finish':after_finish,'states':skew_frames})
        assert skew_frames and all(f['source_generation']==skew_generation for f in skew_frames),'Fresh bounded pose-stream skew retired source binding: '+str(skew_frames)
        assert after_finish['stops']==skew_stops,'Fresh bounded pose-stream skew stopped an admitted goal'
        assert before_finish['active'] and any((f.get('nav') or {}).get('outcome')=='succeeded' for f in skew_frames),'Bounded skew lost authoritative native completion'
        skew_proof=json.loads(skew_path.read_text());skew_proof.update(result='passed',elapsed_seconds=time.monotonic()-skew_started)
        write_json(skew_path,skew_proof)
        await fixture.command('sdk_pose_delay',seconds=0.)
        state=await peer.wait(fresh_state(True),since=peer.serial,timeout=15)
        stale,_,_,_=await detect(state,reacquisition=old_reacquisition)
        assert not stale['qualified'],stale
        reacquired,_,_,moved_expected=await qualified(state,distance=.9)
        assert reacquired['qualified'],reacquired
        moved_actual=np.asarray(reacquired['room_from_base']).reshape(4,4)
        assert np.linalg.norm(moved_actual[:3,3]-moved_expected[:3,3])<.02
        expected_delta=moved_expected[:3,3]-expected[:3,3]
        assert np.linalg.norm(expected_delta)>.3,'Fixture native movement must produce a meaningful room-space displacement'
        assert np.linalg.norm((moved_actual[:3,3]-actual[:3,3])-expected_delta)<.035,'Fresh capture must locate the newly positioned robot, not a relabeled old outline'
        previous_room=moved_actual[:3,3].copy()
        async def open_fresh_controller(old_actor,old_ticket,expected_goals):
            nonlocal peer,camera,heartbeat
            peer=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024),resources=True)
            await peer.send({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':token,'host_identity':identity,
                'ts_client':time.time(),'extensions':['go2_demo','live','selection','multi_view','entity_attachments','retained_placements','paged_replay']})
            hello=await peer.wait(lambda m:m.get('type')=='hello')
            assert 'go2_demo' in hello.get('extensions',[])
            heartbeat=asyncio.create_task(renew())
            await peer.send({'type':'time_request','mode':'follow_live'})
            fresh=await peer.wait(fresh_state(True),timeout=30)
            assert fresh['camera_ticket']!=old_ticket and fresh['backend']['hello']['client_id']!=old_actor
            invalid=await websockets.connect(f'wss://127.0.0.1:{wsport}/go2-camera',ssl=context,max_size=8192)
            try:
                await invalid.send(json.dumps({'type':'go2_camera_hello','token':token,'host_identity':identity,'ticket':old_ticket}))
                try:
                    await asyncio.wait_for(invalid.recv(),5)
                    raise AssertionError('Retired controller camera ticket was accepted')
                except websockets.exceptions.ConnectionClosed:
                    pass
            finally:await invalid.close()
            camera=Peer(await websockets.connect(f'wss://127.0.0.1:{wsport}/go2-camera',ssl=context,max_size=8192))
            await camera.send({'type':'go2_camera_hello','token':token,'host_identity':identity,'ticket':fresh['camera_ticket']})
            await camera.wait(lambda m:m.get('type')=='go2_camera_ready')
            assert len((await fixture.command('snapshot'))['goals'])==expected_goals,'Reconnect replayed a native goal'
            return fresh

        # Repeated state transitions share one real host/worker to expose leaks and stale intents.
        # Every fifth cycle retires both sockets and creates a fresh AR controller identity.
        for cycle in range(1,args.cycles):
            if cycle%5==0:
                old_ticket=state['camera_ticket'];old_actor=state['backend']['hello']['client_id']
                await camera.close();camera=None
                heartbeat.cancel()
                with contextlib.suppress(asyncio.CancelledError):await heartbeat
                await peer.close()
                state=await open_fresh_controller(old_actor,old_ticket,count+cycle)
            destination=(.8 if cycle%2 else .5,0.,0.)
            state,draft=await candidate(destination)
            retired_generation=state['reacquisition_generation']
            executed=await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation'])
            assert executed['ok'],executed
            await fixture.state(lambda v:len(v['goals'])==count+cycle+1)
            await fixture.command('finish')
            state=await peer.wait(fresh_state(True),since=peer.serial,timeout=15)
            assert state['reacquisition_generation']>retired_generation
            current,_,_,current_expected=await qualified(state,distance=.8 if cycle%2 else 1.)
            assert current['qualified'],{'cycle':cycle,'observation':current}
            current_room=np.asarray(current['room_from_base']).reshape(4,4)[:3,3]
            assert np.linalg.norm(current_room-current_expected[:3,3])<.025,{'cycle':cycle,'actual':current_room.tolist(),'expected':current_expected[:3,3].tolist()}
            assert np.linalg.norm(current_room-previous_room)>.2,'Every repeated movement must relocate the detected outline'
            previous_room=current_room.copy()
        # The camera lane and persistent AR monitor remain alive while an EXECUTING
        # main XR connection is lost. Neither socket grace nor last-client loss may own Stop.
        goal_count=len((await fixture.command('snapshot'))['goals'])
        state,draft=await candidate((.5,0.,0.))
        assert (await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation']))['ok']
        active=await fixture.state(lambda v:len(v['goals'])==goal_count+1 and v['active'])
        before=active['stops']
        # An attached viewer has a separate AR identity but owns neither this goal
        # nor its lease. Its ordinary XR teardown must never become a global Stop.
        passive=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024))
        try:
            await passive.send({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':token,'host_identity':identity,
                'ts_client':time.time(),'extensions':['go2_demo','live','multi_view','entity_attachments']})
            passive_hello=await passive.wait(lambda m:m.get('type')=='hello')
            assert 'go2_demo' in passive_hello.get('extensions',[])
            passive_state=await passive.wait(lambda m:m.get('type')=='go2_state' and m.get('ready'))
            assert passive_state['backend']['hello']['client_id']!=state['backend']['hello']['client_id']
            held=await fixture.command('snapshot')
            assert held['active'] and held['stops']==before,'Attaching a passive XR viewer stopped foreign-owned navigation'
            # Source controls travel through the real host request handlers. They
            # may retire this viewer's own intent, never the primary actor's goal.
            passive_intents=[]
            for label,command in [
                ('follow_live',{'type':'time_request','mode':'follow_live'}),
                ('explicit_seek',{'type':'time_request','timeline':state['timeline'],'t':state['offer_sample_time'],'mode':'paused'}),
                ('unsubscribe',{'type':'subscribe_request','views':[]}),
                ('restore_view',{'type':'subscribe_request','views':[view]}),
            ]:
                mark=passive.serial
                await passive.send(command)
                if command['type']=='time_request':
                    acknowledgement=await passive.wait(lambda m:m.get('type')=='time' and m.get('mode')==command['mode']
                        and ('t' not in command or int(m['t'])==command['t']),since=mark)
                else:
                    acknowledgement=await passive.wait(lambda m:m.get('type')=='subscription' and m.get('views')==command['views'],since=mark)
                await asyncio.sleep(.35)  # Also allow the asynchronous retire barrier to complete.
                held=await fixture.command('snapshot')
                assert held['active'] and held['stops']==before,f'Passive {label} stopped foreign-owned navigation'
                assert len(held['goals'])==goal_count+1 and held['goals'][-1]['ts']==active['goals'][-1]['ts'],f'Passive {label} changed/replayed the authoritative native goal'
                passive_intents.append({'intent':label,'acknowledged':acknowledgement['type'],'native_goal_preserved':True,'native_stops_unchanged':True})
        finally:
            await passive.close()
        await asyncio.sleep(1.)
        held=await fixture.command('snapshot')
        assert held['active'] and held['stops']==before,'Passive XR controller teardown stopped another controller goal'
        assert len(held['goals'])==goal_count+1,'Passive viewer attachment/teardown replayed a native goal'
        old_actor=state['backend']['hello']['client_id'];old_ticket=state['camera_ticket']
        assert camera.ws.state.name=='OPEN','Keep the independent camera lane attached during main controller loss'
        heartbeat.cancel()
        with contextlib.suppress(asyncio.CancelledError):await heartbeat
        heartbeat=None;lost_at=time.monotonic()
        peer.ws.transport.abort()  # Deliberately omit WebSocket Close and the normal Stop request.
        stopped=await asyncio.wait_for(fixture.state(lambda v:v['stops']>before and not v['active']),1.5)
        disconnect_stop_ms=(time.monotonic()-lost_at)*1000
        assert len(stopped['goals'])==goal_count+1
        await camera.close();camera=None
        await peer.close()
        state=await open_fresh_controller(old_actor,old_ticket,goal_count+1)
        fresh,_,_,_=await qualified(state)
        assert fresh['qualified'],'New controller must visually reacquire after abrupt owner loss'
        assert len((await fixture.command('snapshot'))['goals'])==goal_count+1
        state=await explicit_resume_after_stop('abrupt-owner-disconnect',state)

        # Workspace hiding must stop an admitted goal as well as cancelling idle drafts.
        goal_count+=1
        state,draft=await candidate((.5,0.,0.))
        assert (await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation']))['ok']
        active=await fixture.state(lambda v:len(v['goals'])==goal_count+1 and v['active'])
        before=active['stops'];mark=peer.serial
        assert (await send('workspace',visible=False))['ok']
        stopped=await fixture.state(lambda v:v['stops']>before and not v['active'])
        await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('workspace_visible') is False and not m.get('outline_eligible'),since=mark)
        assert len(stopped['goals'])==goal_count+1
        state=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('ready') and m.get('outline_eligible')
            and m.get('workspace_visible') is False and m.get('source_generation')==state['source_generation'],since=mark,timeout=15)
        fresh,_,_,_=await qualified(state)
        assert fresh['qualified'] and state['workspace_visible'] is False,'Hidden workspace must retain fresh stationary robot detection'
        mark=peer.serial;assert (await send('workspace',visible=True))['ok']
        state=await peer.wait(lambda m:fresh_state(True)(m) and m.get('workspace_visible') is True,since=mark,timeout=15)
        if state.get('backend',{}).get('safety') is not None:
            assert state['backend']['safety']['stopped'],'Reveal or camera reacquisition automatically resumed operation'
            blocked=await send('candidate',offer_id=state['offer_id'],source_generation=state['source_generation'],
                view_id=state.get('offer_view_id',view),entity_path=state['costmap_path'],space_origin='/',sample_time=state['offer_sample_time'],position=[.5,0.,0.],yaw=0.)
            assert not blocked['ok'],'A stopped operation admitted a planning candidate'
        assert len((await fixture.command('snapshot'))['goals'])==goal_count+1
        state=await explicit_resume_after_stop('workspace-hide-fresh-outline-reveal',state)

        # An explicit cursor change from the owning controller must retire its
        # actual moving goal once, while keeping the camera and AR connection.
        goal_count+=1
        state,draft=await candidate((.8,0.,0.))
        own_actor=state['backend']['hello']['client_id']
        assert (await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation']))['ok']
        active=await fixture.state(lambda v:len(v['goals'])==goal_count+1 and v['active'])
        before=active['stops'];old_reacquisition=state['reacquisition_generation'];mark=peer.serial;seek_at=time.monotonic()
        await peer.send({'type':'time_request','timeline':state['timeline'],'t':state['offer_sample_time'],'mode':'paused'})
        await peer.wait(lambda m:m.get('type')=='time' and m.get('mode')=='paused' and int(m['t'])==state['offer_sample_time'],since=mark)
        stopped=await asyncio.wait_for(fixture.state(lambda v:v['stops']>before and not v['active']),1.5)
        seek_stop_ms=(time.monotonic()-seek_at)*1000
        assert stopped['stops']==before+1 and len(stopped['goals'])==goal_count+1,'Owner seek must retire exactly one native goal with one Stop'
        assert camera.ws.state.name=='OPEN','Source intent must retain the independent camera connection'
        mark=peer.serial
        await peer.send({'type':'time_request','mode':'follow_live'})
        state=await peer.wait(fresh_state(True),since=mark,timeout=15)
        assert state['backend']['connected'] and state['backend']['hello']['client_id']==own_actor,'Source retirement lost its AR connection/identity'
        assert state['reacquisition_generation']>old_reacquisition
        stale,_,_,_=await detect(state,reacquisition=old_reacquisition)
        assert not stale['qualified'],'Owner seek accepted a pre-retirement camera generation'
        fresh,_,_,_=await qualified(state)
        assert fresh['qualified']
        held=await fixture.command('snapshot')
        assert held['stops']==before+1 and len(held['goals'])==goal_count+1 and not held['active'],'Follow after owner seek replayed motion or stopped again'
        state=await explicit_resume_after_stop('owned-seek-follow-reacquisition',state)

        # Frozen planning still owns a lease. Changing its source view releases
        # the lease without sending motion, then allows an independent new draft.
        state,draft=await candidate((.5,0.,0.))
        frozen=draft['candidate_id'];planning=await fixture.command('snapshot');mark=peer.serial
        await peer.send({'type':'subscribe_request','views':[]})
        await peer.wait(lambda m:m.get('type')=='subscription' and m.get('views')==[],since=mark)
        await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('candidate_id') is None
            and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark)
        held=await fixture.command('snapshot')
        assert len(held['goals'])==len(planning['goals']) and held['stops']==planning['stops'],'Frozen draft source change executed or stopped native motion'
        mark=peer.serial
        await peer.send({'type':'subscribe_request','views':[view]})
        await peer.wait(lambda m:m.get('type')=='subscription' and m.get('views')==[view],since=mark)
        state,draft=await candidate((.5,0.,0.))
        assert draft['candidate_id']!=frozen,'A retired planning draft was revived after a view change'
        assert (await send('cancel'))['ok']
        held=await fixture.command('snapshot')
        assert len(held['goals'])==len(planning['goals']) and held['stops']==planning['stops']
        state=await peer.wait(fresh_state(True),since=peer.serial,timeout=15)
        fresh,_,_,_=await qualified(state)
        assert fresh['qualified']
        write_json(args.output/'control-faults.json',{'main_xr_aborted_while_executing':True,'camera_attached_at_abort':True,
            'persistent_monitor_retained':True,'passive_xr_viewer_teardown_preserves_foreign_goal':True,'disconnect_native_stop_ms':disconnect_stop_ms,
            'passive_source_intents':passive_intents,'owned_seek_native_stop_ms':seek_stop_ms,'owned_seek_native_stop_exactly_once':True,
            'frozen_draft_source_view_change_retires_lease_without_motion':True,
            'new_controller_no_goal_replay':True,'workspace_hidden_while_executing':True,
            'post_stop_fresh_camera_reacquisition':True,'extra_admitted_goals':3})

        # Exercise non-explicit retirement through the actual host lifecycle,
        # including a planning lease beside somebody else's confirmed motion.
        auxiliary=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024))
        external=None;auxiliary_id=0
        async def auxiliary_send(action,**fields):
            nonlocal auxiliary_id
            auxiliary_id+=1;serial=auxiliary_id
            await auxiliary.send({'type':'go2_request','request_id':serial,'action':action,**fields})
            return await auxiliary.wait(lambda m:m.get('type')=='go2_result' and m.get('request_id')==serial)
        async def auxiliary_candidate():
            current=await auxiliary.wait(fresh_state(),since=auxiliary.serial,timeout=15)
            result=await auxiliary_send('candidate',offer_id=current['offer_id'],source_generation=current['source_generation'],
                view_id=current['offer_view_id'],entity_path=current['costmap_path'],space_origin='/',sample_time=current['offer_sample_time'],position=[.25,0.,0.],yaw=0.)
            assert result['ok'],result
            current=await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('candidate_id')==result['candidate_id'])
            assert ((current['backend'].get('interaction') or {}).get('authority') or {}).get('client_id')==current['backend']['hello']['client_id']
            assert not current['backend']['owns_motion'],'A released planning draft must never be classified as native motion ownership'
            return current,result
        async def preserve_active(expected,stops,label):
            observed=await fixture.command('snapshot')
            assert observed['active'] and observed['stops']==stops,f'{label} stopped another controller native goal'
            assert len(observed['goals'])==len(expected['goals']) and observed['goals'][-1]['ts']==expected['goals'][-1]['ts'],f'{label} replaced/replayed native motion'
            return observed
        try:
            await auxiliary.send({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':token,'host_identity':identity,
                'ts_client':time.time(),'extensions':['go2_demo','live','selection','multi_view','entity_attachments','retained_placements','paged_replay']})
            await auxiliary.wait(lambda m:m.get('type')=='hello')
            await auxiliary.send({'type':'time_request','mode':'follow_live'})
            await auxiliary.wait(fresh_state(),timeout=30)
            goal_count=len((await fixture.command('snapshot'))['goals'])
            state,draft=await candidate((.5,0.,0.))
            assert (await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation']))['ok']
            active=await fixture.state(lambda v:len(v['goals'])==goal_count+1 and v['active']);before=active['stops']
            effective=await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('owns_motion')
                and abs((((m['backend'].get('interaction') or {}).get('active_goal') or {}).get('pose') or [0])[0]-.725)<1e-5)
            own_actor=effective['backend']['hello']['client_id']
            assert (await auxiliary_send('retire'))['ok']
            await preserve_active(active,before,'Passive owned retire')
            # Automatic initial hidden-workspace sync is conditional retirement.
            # Explicit user Hide remains the global/default action tested below.
            for visible in [False,True]:
                mark=auxiliary.serial
                assert (await auxiliary_send('workspace',visible=visible,stop_scope='owned'))['ok']
                await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('workspace_visible') is visible,since=mark)
                await preserve_active(active,before,'Automatic owned workspace sync')
            mark=auxiliary.serial
            auxiliary_id+=1
            await auxiliary.send({'type':'go2_request','request_id':auxiliary_id,'action':'workspace','visible':False,'stop_scope':'invalid-fixture-scope'})
            expected_error={'type':'error','code':'invalid_request','message':'unknown variant `invalid-fixture-scope`, expected `owned` or `global`'}
            matched_error=None
            async with asyncio.timeout(5):
                while matched_error is None:
                    for serial,frame in auxiliary.messages:
                        if serial>mark and frame.get('type')=='error':
                            assert frame==expected_error,frame
                            matched_error=serial
                            break
                    if matched_error is None:await asyncio.sleep(.01)
            # Consume this one deliberate schema failure only. Normal waits still
            # reject every other error, and valid results retain request correlation.
            auxiliary.messages=[(serial,frame) for serial,frame in auxiliary.messages if serial!=matched_error]
            assert (await auxiliary_send('heartbeat'))['ok'],'Schema rejection must leave the authenticated socket usable'
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('workspace_visible') is True,since=mark)
            await preserve_active(active,before,'Invalid workspace scope rejection')
            auxiliary_state,_=await auxiliary_candidate();mark=auxiliary.serial
            assert (await auxiliary_send('retire'))['ok']
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('candidate_id') is None
                and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark)
            await preserve_active(active,before,'Frozen foreign draft owned retire')
            auxiliary_state,_=await auxiliary_candidate();mark=auxiliary.serial
            assert (await auxiliary_send('workspace',visible=False,stop_scope='owned'))['ok']
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('workspace_visible') is False and m.get('candidate_id') is None
                and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark)
            await preserve_active(active,before,'Frozen foreign draft owned workspace sync')
            assert (await auxiliary_send('workspace',visible=True,stop_scope='owned'))['ok']
            auxiliary_state,_=await auxiliary_candidate();mark=auxiliary.serial
            # Leave the XR socket alive and deliberately omit only its Go2 heartbeat.
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('candidate_id') is None
                and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark,timeout=5)
            await preserve_active(active,before,'Released foreign draft heartbeat expiry')

            auxiliary_state,_=await auxiliary_candidate();mark=auxiliary.serial
            await auxiliary.send({'type':'subscribe_request','views':[]})
            await auxiliary.wait(lambda m:m.get('type')=='subscription' and m.get('views')==[],since=mark)
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('candidate_id') is None
                and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark)
            await preserve_active(active,before,'Released foreign draft source-view retirement')
            mark=auxiliary.serial
            await auxiliary.send({'type':'subscribe_request','views':[view]})
            await auxiliary.wait(lambda m:m.get('type')=='subscription' and m.get('views')==[view],since=mark)

            auxiliary_state,_=await auxiliary_candidate();mark=auxiliary.serial
            passive_actor=auxiliary_state['backend']['hello']['client_id']
            passive_close=await fixture.command('close_ar_control',client_id=passive_actor)
            assert own_actor in passive_close['retained_client_ids'] and len(passive_close['retained_client_ids'])>=2
            await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('connected')
                and m['backend']['hello']['client_id']!=passive_actor and m.get('candidate_id') is None
                and (m['backend'].get('interaction') or {}).get('authority') is None,since=mark,timeout=15)
            await preserve_active(active,before,'Released foreign draft AR control-lane reconnect')

            # The primary still owns its original adjusted goal after every
            # other-client draft/cancel. Lose only that AR control lane now.
            mark=peer.serial;lost_at=time.monotonic()
            owned_close=await fixture.command('close_ar_control',client_id=own_actor)
            assert len(owned_close['retained_client_ids'])>=2 and camera.ws.state.name=='OPEN'
            stopped=await asyncio.wait_for(fixture.state(lambda v:v['stops']>before and not v['active']),1.5)
            control_stop_ms=(time.monotonic()-lost_at)*1000
            assert stopped['stops']==before+1 and len(stopped['goals'])==goal_count+1,'Owned control-lane loss must Stop its adjusted goal once without replay'
            state=await peer.wait(lambda m:fresh_state(True)(m) and m['backend']['hello']['client_id']!=own_actor,since=mark,timeout=15)
            fresh,_,_,_=await qualified(state)
            assert fresh['qualified']
            assert (await fixture.command('snapshot'))['stops']==before+1
            state=await explicit_resume_after_stop('owned-ar-control-reconnect',state)

            # An ordinary AR-v2 controller, independent of XR, replaces the next
            # XR goal. Its distinct committed target is an authoritative takeover.
            goal_count+=1
            state,draft=await candidate((.5,0.,0.))
            assert (await send('confirm',candidate_id=draft['candidate_id'],source_generation=state['source_generation']))['ok']
            active=await fixture.state(lambda v:len(v['goals'])==goal_count+1 and v['active']);before=active['stops']
            await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('owns_motion'),since=peer.serial)
            old_actor=state['backend']['hello']['client_id']
            external=Peer(await websockets.connect(ready['ar_endpoint'],max_size=4*1024*1024))
            await external.send({'type':'hello_request','protocol_version':2,'ts_client':time.time()})
            external_hello=await external.wait(lambda m:m.get('type')=='hello')
            interaction=await external.wait(lambda m:m.get('type')=='interaction_state')
            target={'position':[.8*external_hello['robot']['odom_scale_correction_factor'],0.,0.],'orientation':[0.,0.,0.,1.]}
            async def external_request(label,action,**fields):
                await external.send({'type':'interaction_request','request_id':label,'action':action,'epoch':interaction['epoch'],**fields})
                result=await external.wait(lambda m:m.get('type')=='interaction_result' and m.get('request_id')==label)
                assert result['status']=='accepted',result
                return result
            grant=await external_request('replacement-acquire','acquire',kind='navigation_planning',source_id='ordinary-ar-client',acquisition_id='replacement',**target)
            await external_request('replacement-freeze','release',lease_id=grant['lease_id'],sequence=1,**target)
            mark=peer.serial
            await external_request('replacement-confirm','confirm',lease_id=grant['lease_id'],sequence=2,**target)
            replacement=await fixture.state(lambda v:len(v['goals'])==goal_count+2 and v['active'])
            assert replacement['goals'][-1]['ts']!=active['goals'][-1]['ts']
            assert np.linalg.norm(np.asarray(replacement['goals'][-1]['effective_position'])-np.asarray([.88,0.,0.]))<1e-5
            await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('backend',{}).get('confirmed_target_superseded') is True
                and not m['backend']['owns_motion'],since=mark)
            await preserve_active(replacement,before,'Ordered distinct committed replacement')

            # Stale SDK data changes the real host source generation. AR odometry,
            # native heartbeat and the external owner remain live throughout.
            auxiliary_state,_=await auxiliary_candidate();generation=auxiliary_state['source_generation'];mark=auxiliary.serial
            pause=await fixture.command('pause_sdk',seconds=1.2);beats=pause['heartbeats']
            stale_state=await auxiliary.wait(lambda m:m.get('type')=='go2_state' and m.get('source_generation',0)>generation and not m.get('ready')
                and m.get('candidate_id') is None and (m.get('backend',{}).get('interaction') or {}).get('authority') is None,since=mark,timeout=5)
            assert time.time()-stale_state['backend']['pose']['ts']<.5,'SDK pause must retain fresh ARModule odometry'
            retained=await preserve_active(replacement,before,'Foreign draft source-generation retirement')
            assert retained['heartbeats']>beats,'SDK pause must retain actual native navigation heartbeats'
            await auxiliary.wait(lambda m:fresh_state()(m) and m['source_generation']>generation,since=mark,timeout=10)
            await preserve_active(replacement,before,'Source recovery after foreign draft retirement')
            mark=peer.serial
            superseded_close=await fixture.command('close_ar_control',client_id=old_actor)
            assert external_hello['client_id'] in superseded_close['retained_client_ids']
            state=await peer.wait(lambda m:fresh_state()(m) and m['backend']['hello']['client_id']!=old_actor,since=mark,timeout=15)
            await preserve_active(replacement,before,'Superseded XR owner AR control-lane reconnect')
            mark=peer.serial
            assert (await send('workspace',visible=False))['ok']  # Intentional user Hide retains default/global Stop.
            stopped=await fixture.state(lambda v:v['stops']>before and not v['active'])
            assert stopped['stops']==before+1 and len(stopped['goals'])==len(replacement['goals']),'Explicit default Hide must Stop the foreign goal once without replay'
            await peer.wait(lambda m:m.get('type')=='go2_state' and m.get('workspace_visible') is False,since=mark)
            mark=peer.serial
            assert (await send('workspace',visible=True))['ok']
            state=await peer.wait(fresh_state(True),since=mark,timeout=15)
            fresh,_,_,expected_replacement=await qualified(state)
            assert fresh['qualified'] and np.linalg.norm(np.asarray(fresh['room_from_base']).reshape(4,4)[:3,3]-expected_replacement[:3,3])<.025
            state=await explicit_resume_after_stop('explicit-hide-foreign-goal',state)
            write_json(args.output/'resume-operation.json',{'result':'passed','automatic_resume':False,'events':resume_events,'physical_stopping_verified':False})
            write_json(args.output/'lifecycle-faults.json',{'draft_heartbeat_expiry_preserved_foreign_goal':True,
                'passive_and_frozen_draft_retire_preserved_foreign_goal':True,
                'owned_scope_workspace_sync_retires_only_local_draft':True,'invalid_workspace_scope_rejected_without_effect':True,
                'draft_source_view_retirement_preserved_foreign_goal':True,'draft_ar_control_reconnect_preserved_foreign_goal':True,
                'owned_adjusted_goal_control_loss_native_stop_ms':control_stop_ms,'owned_control_loss_stop_exactly_once':True,
                'independent_monitor_retained':True,'camera_retained_and_freshly_reacquired':True,
                'ordinary_ar_v2_distinct_replacement_protected':True,'sdk_only_pause_source_generation_retired_draft':True,
                'ar_odometry_and_native_heartbeat_retained_during_sdk_pause':True,
                'superseded_owner_control_reconnect_preserved_replacement':True,'explicit_default_workspace_hide_stops_foreign_goal':True,'extra_admitted_goals':3,
                'unobserved_identical_destination_takeover_distinguishable':False})
        finally:
            write_json(args.output/'lifecycle-trace.json',{'auxiliary_transitions':auxiliary.diagnostics})
            await auxiliary.close()
            if external:await external.close()
        cases=['sdk032_proxy_to_final_host_live_mesh_source','live_costmap_texture_dependency_matches_installed_dimos_occupancy_producer','live_lidar_immutable_point_resources_advance','showcase_exposes_lidar_hidden_by_normal_desktop_blueprint','production_tls_qr_bootstrap_pinned_identity',
               'host_rejects_stale_confirmation','camera_authenticated_worker_actual_tag_raster','bounded_pose_stream_skew_preserves_binding_and_terminal_outcome',
               'stationary_outline_room_anchor_under_camera_motion','continuous_stationary_camera_qualification_has_no_window_flicker','missing_marker_explicit_miss',
               'source_bound_candidate_cancel_no_goal','actual_module_completed_bulk_asset_retransmission_is_idempotent','host_confirm_exactly_once_native_effective_destination','authoritative_effective_route_endpoint_preserved',
               'completion_requires_new_capture_generation','room_robot_pose_changes_with_native_motion','fresh_post_completion_reacquisition','workspace_hide_reaches_native_stop','abrupt_main_xr_loss_stops_active_native_motion_with_camera_and_monitor_retained','passive_xr_viewer_disconnect_does_not_stop_foreign_owned_goal','new_xr_controller_after_owner_loss_never_replays_goal','workspace_hide_while_executing_stops_motion_and_requires_fresh_reacquisition',
               'passive_xr_source_intents_preserve_foreign_owned_goal','owned_seek_stops_motion_once_without_goal_replay','frozen_draft_source_view_change_retires_lease_without_motion',
               'foreign_planning_draft_heartbeat_expiry_preserves_owned_motion','foreign_planning_draft_source_view_retirement_preserves_owned_motion','foreign_planning_draft_ar_control_reconnect_preserves_owned_motion',
               'owned_adjusted_goal_ar_control_loss_stops_with_observer_retained','ordered_distinct_foreign_committed_replacement_protected',
               'foreign_committed_goal_survives_draft_source_generation_retirement','superseded_owner_ar_control_reconnect_never_stops_replacement',
               'passive_owned_retire_preserves_foreign_motion','frozen_draft_owned_retire_releases_lease_without_stopping_foreign_motion',
               'owned_workspace_sync_preserves_foreign_motion','invalid_workspace_stop_scope_rejected_without_effect','explicit_default_workspace_hide_stops_foreign_goal',
               'repeated_native_goal_worker_cycles='+str(args.cycles)]
        if resume_events:cases.extend(['explicit_stop_resume_uses_current_canonical_identity','hidden_workspace_reacquires_before_explicit_resume','resume_never_replays_prior_motion'])
        if not args.provisional:cases.append('owned_detector_crash_recovers_without_replaying_goal_or_draft')
        if args.cycles>5:cases.append('fresh_controller_reconnect_retires_camera_ticket_and_never_replays_goal')
        if args.unity_entry or args.review:
            unity_env=dict(env,RERUN_XR_GO2_REVIEW_URL=endpoint,RERUN_XR_GO2_REVIEW_TOKEN=token,
                RERUN_XR_GO2_REVIEW_CODE=credentials,RERUN_XR_GO2_REVIEW_FIXTURE=str(args.output),
                RERUN_XR_GO2_REVIEW_CONTROL=str(args.output),RERUN_XR_GO2_OUTPUT=str(args.output/'unity'))
            # The direct contract controller is no longer active during actual production Unity input.
            await camera.close();camera=None
            if heartbeat:heartbeat.cancel()
            await peer.close()
            if args.review:
                evidence={'result':'passed','host_tested':True,'actual_unchanged_armodule':True,'cases':list(actual_ar_cases)+cases,
                    'physical_robot_connected':False,'physical_stopping_verified':False,'video_only':bool(args.review_video_only),'final_qualification':not args.provisional,'cycles':args.cycles,
                    'profile_hash':camera_ready['detector']['profile_hash'],
                    'inputs':{str(path.resolve()):digest(path) for path in [args.server,config_path,
                        args.repo/'scripts/verify-go2-demo.py',args.repo/'tests/fixtures/go2-demo/runtime.py',
                        args.repo/'tests/fixtures/go2-demo/camera.py',args.repo/'server/crates/rerun-xr-server/src/go2_detector.py',args.repo/'scripts/qualified-native-build.py',
                        Path(ready['ar_module_source']),Path(ready['profile_source']),Path(ready['marker_helper_source']),Path(ready['costmap_helper_source']),
                        args.output/'costmap-source.json',args.output/'costmap-source.rgba',args.output/'costmap-material.json',args.output/'continuous-static-observations.json',args.output/'pose-stream-skew.json',args.output/'resume-operation.json',args.output/'pairing-qr.svg',args.output/'pairing-qr.png',args.output/'pairing-qr-scan.json',args.repo/'tests/test_go2_detector.py']}}
                for relative,expected in native_identity.source_inputs(args.repo).items():evidence['inputs'][str(args.repo/relative)]=expected
                build_source=args.build_receipt or Path(env.get('RERUN_XR_NATIVE_BUILD_RECEIPT',str(Path(env['RERUN_XR_BUILDS'])/'native-build.json')))
                evidence['inputs'][str(build_source.resolve())]=digest(build_source)
                receipt=args.output/'go2-pre-review.json';write_json(receipt,evidence)
                command=['scripts/dev','run','--','env','RERUN_XR_BUILDS='+env['RERUN_XR_BUILDS'],'python3','scripts/create-review.py','--go2-evidence',str(receipt),'--keep-staging']
                if args.review_video_only:command.append('--video-only')
            else:
                command=['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation',
                    '-executeMethod',args.unity_entry,'-logFile',str(args.output/'unity.log')]
            review_spec=importlib.util.spec_from_file_location('go2_live_source_identity',args.repo/'scripts/create-review.py')
            review_identity=importlib.util.module_from_spec(review_spec);review_spec.loader.exec_module(review_identity)
            unity_project=args.repo/'clients/unity'
            entry='RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run' if args.review else args.unity_entry
            unity_before=review_identity.go2_live_identity(unity_project,entry)
            result=await asyncio.to_thread(subprocess.run,command,cwd=args.repo,env=unity_env,timeout=9000 if args.review else 900)
            if result.returncode:raise RuntimeError('Production Unity Go2 journey/review failed; inspect retained logs')
            proof_path=Path(env['RERUN_XR_BUILDS'])/'review-capture/capture.json' if args.review else args.output/'unity/go2-live-verification.json'
            unity_binding=review_identity.bind_go2_live_proof(unity_project,unity_before,proof_path,entry)
            write_json(args.output/'unity-source-proof.json',unity_binding)
            cases.append('production_unity_actual_calibrated_frame_input_journey')
        return cases
    except Exception as failure:
        def redact(value):
            if isinstance(value,dict):
                return {k:('<redacted>' if k in {'token','bulk_token','camera_ticket','resume_token','lease_id'} else redact(v)) for k,v in value.items()}
            if isinstance(value,list):return [redact(v) for v in value]
            if isinstance(value,str):return value.replace(token,'<redacted>').replace(credentials,'<redacted>')
            return value
        diagnostic=[redact(frame) for _,frame in peer.messages if frame.get('type') in {'go2_state','go2_result','error'}][-12:]
        transitions=[]
        for frame in peer.diagnostics:
            event=redact(frame.copy())
            if 'request_id' in event:event['action']=requested_actions.get(event['request_id'])
            transitions.append(event)
        write_json(args.output/'last-go2-state.json',{'exception_type':type(failure).__name__,'exception':redact(str(failure)),'recent_states':diagnostic,'transitions':transitions})
        raise
    finally:
        if heartbeat:
            heartbeat.cancel()
            with contextlib.suppress(asyncio.CancelledError):await heartbeat
        if camera:await camera.close()
        await peer.close()


async def main(args):
    args.repo=Path(__file__).resolve().parents[1]
    args.dimos_python=args.dimos_python.absolute()
    if args.server:args.server=args.server.absolute()
    args.output=args.output.absolute();args.output.mkdir(parents=True,exist_ok=True)
    if (args.output/'fixture-ready.json').exists():raise ValueError('Use a fresh evidence output directory')
    env={k:v for k,v in os.environ.items() if k not in {'ROBOT_IP','ROBOT_IPS','CAN_PORT','REPLAY','REPLAY_DB','SIMULATION','DIMOS_AR_SIMULATION','PYTHONPATH'}}
    env.update(PYTHONUNBUFFERED='1',RERUN_XR_TOKEN=secrets.token_urlsafe(32))
    spec=importlib.util.spec_from_file_location('qualified_native_build',args.repo/'scripts/qualified-native-build.py')
    native_identity=importlib.util.module_from_spec(spec);spec.loader.exec_module(native_identity)
    native_inputs=native_identity.source_inputs(args.repo)
    build_receipt=None
    if args.server and not args.provisional:
        receipt=args.build_receipt or Path(env.get('RERUN_XR_NATIVE_BUILD_RECEIPT',str(Path(env.get('RERUN_XR_BUILDS',args.output.parent))/'native-build.json')))
        if not receipt.is_file():raise ValueError('Final Go2 qualification requires --build-receipt from qualified-native-build.py or package BUILD.json; use --provisional only for debugging')
        native_identity.validate(args.repo,args.server,receipt)
        build_receipt=receipt.resolve()
    initial_paths=[args.repo/'scripts/verify-go2-demo.py',args.repo/'tests/fixtures/go2-demo/runtime.py',args.repo/'tests/fixtures/go2-demo/camera.py',args.repo/'server/crates/rerun-xr-server/src/go2_detector.py',args.repo/'tests/test_go2_detector.py']
    if args.server:initial_paths.append(args.server)
    initial_inputs={str(path):digest(path) for path in initial_paths}
    initial_inputs.update({str(args.repo/path):expected for path,expected in native_inputs.items()})
    initial_inputs[str(args.repo/'scripts/qualified-native-build.py')]=digest(args.repo/'scripts/qualified-native-build.py')
    if build_receipt:initial_inputs[str(build_receipt)]=digest(build_receipt)
    children=[];logs=[];started=time.monotonic();passed=False;cases=[]
    try:
        with (args.output/'detector-tests.log').open('w') as detector_log:
            subprocess.run([str(args.dimos_python),str(args.repo/'tests/test_go2_detector.py')],
                env=dict(env,RERUN_XR_REQUIRE_GO2_DETECTOR_TESTS='1'),cwd=args.repo,stdout=detector_log,stderr=subprocess.STDOUT,check=True,timeout=60)
        log=(args.output/'fixture.log').open('w');logs.append(log)
        child=subprocess.Popen([str(args.dimos_python),str(args.repo/'tests/fixtures/go2-demo/runtime.py'),
            '--output',str(args.output),'--ar-port',str(port()),'--proxy-port',str(port())],
            cwd=args.repo,env=env,stdout=log,stderr=subprocess.STDOUT,start_new_session=True)
        children.append(child)
        ready=await wait_file(args.output/'fixture-ready.json',process=child,timeout=120)
        fixture=Fixture(args.output)
        cases.extend(await ar_contract(ready,fixture))
        if args.server:
            cases.extend(await host_contract(args,ready,fixture,env,children,logs,tuple(cases)))
        for path,expected in initial_inputs.items():
            assert digest(path)==expected,'Qualification input changed during verification: '+path
        identities={'fixture':digest(args.repo/'tests/fixtures/go2-demo/runtime.py'),'verifier':digest(__file__),
                    'ar_module':ready['ar_module_sha256']}
        if args.server:identities['host']=digest(args.server)
        inputs={str((args.repo/p).resolve()):digest(args.repo/p) for p in ['scripts/verify-go2-demo.py','tests/fixtures/go2-demo/runtime.py','tests/fixtures/go2-demo/camera.py','server/crates/rerun-xr-server/src/go2_detector.py','tests/test_go2_detector.py']}
        inputs.update(initial_inputs)
        for key in ('ar_module_source','profile_source','marker_helper_source','costmap_helper_source'):
            inputs[ready[key]]=digest(ready[key])
        for name in ['costmap-source.json','costmap-source.rgba']+(['costmap-material.json','pairing-qr.svg','pairing-qr.png','pairing-qr-scan.json'] if args.server else []):
            path=args.output/name;inputs[str(path.resolve())]=digest(path)
        if args.server:
            inputs[str((args.output/'pose-stream-skew.json').resolve())]=digest(args.output/'pose-stream-skew.json')
            inputs[str((args.output/'resume-operation.json').resolve())]=digest(args.output/'resume-operation.json')
            inputs[str((args.output/'continuous-static-observations.json').resolve())]=digest(args.output/'continuous-static-observations.json')
            inputs[str(args.server.resolve())]=digest(args.server)
            inputs[str((args.output/'showcase.json').resolve())]=digest(args.output/'showcase.json')
        unity_source_proof=None
        if args.unity_entry or args.review:
            binding_path=args.output/'unity-source-proof.json'
            binding=json.loads(binding_path.read_text())
            for relative,expected in binding['runtime_source_files'].items():
                source=args.repo/'clients/unity'/relative
                assert digest(source)==expected,'Qualified live Unity source changed before final proof: '+relative
                inputs[str(source)]=expected
            inputs[binding['proof']]=binding['proof_sha256']
            inputs[str(binding_path)]=digest(binding_path)
            unity_source_proof={'path':str(binding_path),'sha256':digest(binding_path),'runtime_source_identity_sha256':binding['runtime_source_identity_sha256']}
        report={'result':'passed','cases':cases,'identities':identities,'sdk_version':ready['sdk_version'],
                'dimos_ar_version':ready['dimos_ar_version'],'actual_unchanged_armodule':True,
                'sdk032_actual_proxy':True,'native_motion':'deterministic in-memory Spec dependency',
                'physical_robot_connected':False,'physical_stopping_verified':False,'video_only':bool(args.review_video_only),
                'final_qualification':bool(args.server and not args.provisional),'qualification_mode':'provisional' if args.provisional else 'final',
                'native_source_identity_sha256':native_identity.source_digest(native_inputs),'build_receipt':str(build_receipt) if build_receipt else None,
                'detector_unit_tests_strict':True,'host_tested':bool(args.server),'cycles':args.cycles if args.server else 0,'inputs':inputs,'unity_tested':bool(args.unity_entry or args.review),'unity_source_proof':unity_source_proof,'elapsed_seconds':time.monotonic()-started}
        passed=True
        write_json(args.output/'verification.json',report)
        print(json.dumps({k:v for k,v in report.items() if k!='inputs'},indent=2))
    finally:
        shutdown=[]
        for child in reversed(children):
            if child.poll() is None:
                os.killpg(child.pid,signal.SIGTERM)
                try:await asyncio.to_thread(child.wait,10)
                except subprocess.TimeoutExpired:
                    os.killpg(child.pid,signal.SIGKILL);await asyncio.to_thread(child.wait,5)
            shutdown.append({'pid':child.pid,'exit_code':child.returncode})
        for log in logs:log.close()
        write_json(args.output/'shutdown.json',{'passed':passed,'children':shutdown,'all_owned_children_reaped':all(c.poll() is not None for c in children)})


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dimos-python',type=Path,required=True)
    parser.add_argument('--server',type=Path)
    parser.add_argument('--build-receipt',type=Path,help='Successful exact-source native build receipt or package BUILD.json (mandatory for final host qualification)')
    parser.add_argument('--provisional',action='store_true',help='Debug current binary without claiming final source/binary qualification')
    parser.add_argument('--cycles',type=int,default=20,help='Native host/worker journeys, including fresh controller reconnects every fifth cycle')
    parser.add_argument('--review',action='store_true',help='Create qualified review with the owned live fixture host kept available')
    parser.add_argument('--review-video-only',action='store_true',help='Require --review; record qualified media without associating an APK')
    parser.add_argument('--unity-entry',help='Run actual Unity fixture entry while owned TLS host/native fixture remain live')
    parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    if not 1<=args.cycles<=100:parser.error('--cycles must be1..100')
    if args.review_video_only and not args.review:parser.error('--review-video-only requires --review')
    if (args.review or args.unity_entry) and not args.server:parser.error('--review/--unity-entry requires --server')
    if args.review and args.cycles<20:parser.error('Review qualification requires at least20 native/camera cycles')
    if args.review and args.provisional:parser.error('A provisional debug build cannot produce final review evidence')
    if args.review and args.unity_entry:parser.error('Choose --review or --unity-entry')
    asyncio.run(main(args))
