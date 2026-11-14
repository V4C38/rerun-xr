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


class Peer:
    def __init__(self, ws):
        self.ws, self.messages, self.serial = ws, [], 0
        self.diagnostics=[];self.last_diagnostic=None
        self.task = asyncio.create_task(self.read())
    async def read(self):
        async for raw in self.ws:
            if isinstance(raw, bytes):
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
        before = (await fixture.command('snapshot'))['stops']
        await b.send({'type':'estop_request'})
        await fixture.state(lambda v:v['stops']>before)
        cases.append('unowned_stop_reaches_native_port')
        # Actual ARModule Stop emits an idle state; this is not native braking acknowledgement.
        cases.append('stop_receipt_not_claimed_as_physical_stopping')
        return cases
    finally:
        for peer in reversed(peers):
            await peer.close()


def pinned_qr_credentials(status_origin, tls_port):
    """Scan the actual loopback status QR and resolve its production pinned bootstrap."""
    import cv2
    import numpy as np
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(status_origin+'/api/status',timeout=5) as response:
        status=json.load(response)
    with opener.open(status_origin+'/api/qr.svg',timeout=5) as response:
        svg=ET.fromstring(response.read())
    width,height=int(svg.attrib['width']),int(svg.attrib['height'])
    assert 1<=width<=1024 and 1<=height<=1024
    pixels=np.full((height,width),255,dtype=np.uint8)
    path=next(node.attrib['d'] for node in svg if node.tag.endswith('path'))
    for match in re.finditer(r'M(\d+) (\d+)h(\d+)v(\d+)H(\d+)V(\d+)',path):
        x,y,w,h,_,_=map(int,match.groups());pixels[y:y+h,x:x+w]=0
    code,_,_=cv2.QRCodeDetector().detectAndDecode(pixels)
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


async def host_contract(args, ready, fixture, env, children, logs):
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
            credentials,token,identity,context=await asyncio.to_thread(pinned_qr_credentials,f'http://127.0.0.1:{statusport}',wsport)
            break
        except OSError:
            if time.monotonic()>deadline:raise TimeoutError('Host TLS/status startup')
            await asyncio.sleep(.1)
    endpoint=f'wss://127.0.0.1:{wsport}/rerun-xr'
    peer=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024))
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
        part=next(e for e in scene['entities'] if e.get('params',{}).get('entity_path')==state['costmap_path'] and e['kind']=='mesh')
        view=part['view_id']
        spec=importlib.util.spec_from_file_location('go2_camera_fixture',args.repo/'tests/fixtures/go2-demo/camera.py')
        camera_fixture=importlib.util.module_from_spec(spec);spec.loader.exec_module(camera_fixture)
        camera=Peer(await websockets.connect(f'wss://127.0.0.1:{wsport}/go2-camera',ssl=context,max_size=8192))
        await camera.send({'type':'go2_camera_hello','token':token,'host_identity':identity,'ticket':state['camera_ticket']})
        camera_ready=await camera.wait(lambda m:m.get('type')=='go2_camera_ready')
        capture_id=0
        async def detect(current,*,distance=1.,marker_id=0,reacquisition=None):
            nonlocal capture_id
            capture_id+=1
            native_position=(await fixture.state(lambda _:True))['position']
            room_position=[.2-native_position[1],native_position[2],-1.3-native_position[0]]
            header,gray,expected=camera_fixture.synthetic_frame(distance=distance,marker_id=marker_id,capture=capture_id,translation=room_position)
            header.update(session_generation=current['source_generation'],reacquisition_generation=current['reacquisition_generation'] if reacquisition is None else reacquisition)
            header['capture_time_ns']=time.monotonic_ns()
            encoded=json.dumps(header,separators=(',',':')).encode()
            await camera.ws.send(struct.pack('<I',len(encoded))+encoded+gray)
            response=await camera.wait(lambda m:m.get('type')=='go2_observation' and m.get('capture_id')==capture_id)
            await asyncio.sleep(.21)
            return response,header,gray,expected
        async def qualified(current,**options):
            for _ in range(8):
                result=await detect(current,**options)
                if result[0].get('qualified'):
                    return result
                assert result[0].get('reason')=='Waiting for stable stationary robot sightings',result[0]
            raise AssertionError('Actual marker observations never established stable stationary qualification')
        # A single PnP result is deliberately insufficient: exercise the four-sighting gate.
        initial,_,_,_=await detect(state)
        assert not initial['qualified'] and initial.get('reason')=='Waiting for stable stationary robot sightings',initial
        first,header,gray,expected=await qualified(state)
        assert first['qualified'],first
        import numpy as np
        actual=np.asarray(first['room_from_base']).reshape(4,4)
        assert np.linalg.norm(actual[:3,3]-expected[:3,3])<.02
        second,_,_,_=await qualified(state,distance=.8)
        assert second['qualified'] and np.linalg.norm(np.asarray(second['room_from_base']).reshape(4,4)[:3,3]-actual[:3,3])<.02
        miss,_,_,_=await detect(state,marker_id=1)
        assert not miss['qualified']
        write_json(args.output/'camera-frame.json',header)
        (args.output/'camera-frame.gray').write_bytes(gray)
        async def candidate(destination=(.5,0.,0.)):
            since=peer.serial
            state=await peer.wait(fresh_state(),since=since,timeout=15)
            result=await send('candidate',offer_id=state['offer_id'],source_generation=state['source_generation'],
                view_id=state.get('offer_view_id',view),entity_path=state['costmap_path'],space_origin='/',sample_time=state['offer_sample_time'],position=list(destination),yaw=0.)
            assert result['ok'],result
            return state,result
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
        await fixture.command('finish')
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
        # Repeated state transitions share one real host/worker to expose leaks and stale intents.
        # Every fifth cycle retires both sockets and creates a fresh AR controller identity.
        for cycle in range(1,args.cycles):
            if cycle%5==0:
                old_ticket=state['camera_ticket']
                old_actor=state['backend']['hello']['client_id']
                await camera.close();camera=None
                heartbeat.cancel()
                with contextlib.suppress(asyncio.CancelledError):await heartbeat
                await peer.close()
                peer=Peer(await websockets.connect(endpoint,ssl=context,max_size=64*1024*1024))
                await peer.send({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':token,'host_identity':identity,
                    'ts_client':time.time(),'extensions':['go2_demo','live','selection','multi_view','entity_attachments','retained_placements','paged_replay']})
                await peer.wait(lambda m:m.get('type')=='hello')
                heartbeat=asyncio.create_task(renew())
                await peer.send({'type':'time_request','mode':'follow_live'})
                state=await peer.wait(fresh_state(True),timeout=30)
                assert state['camera_ticket']!=old_ticket and state['backend']['hello']['client_id']!=old_actor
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
                await camera.send({'type':'go2_camera_hello','token':token,'host_identity':identity,'ticket':state['camera_ticket']})
                await camera.wait(lambda m:m.get('type')=='go2_camera_ready')
                assert len((await fixture.command('snapshot'))['goals'])==count+cycle, 'Reconnect replayed a native goal'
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
        before=(await fixture.command('snapshot'))['stops']
        assert (await send('workspace',visible=False))['ok']
        await fixture.state(lambda v:v['stops']>before)
        cases=['sdk032_proxy_to_final_host_live_mesh_source','showcase_exposes_lidar_hidden_by_normal_desktop_blueprint','production_tls_qr_bootstrap_pinned_identity',
               'host_rejects_stale_confirmation','camera_authenticated_worker_actual_tag_raster',
               'stationary_outline_room_anchor_under_camera_motion','missing_marker_explicit_miss',
               'source_bound_candidate_cancel_no_goal','actual_module_completed_bulk_asset_retransmission_is_idempotent','host_confirm_exactly_once_native_effective_destination','authoritative_effective_route_endpoint_preserved',
               'completion_requires_new_capture_generation','room_robot_pose_changes_with_native_motion','fresh_post_completion_reacquisition','workspace_hide_reaches_native_stop',
               'repeated_native_goal_worker_cycles='+str(args.cycles)]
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
                evidence={'result':'passed','host_tested':True,'actual_unchanged_armodule':True,'cases':cases,
                    'physical_robot_connected':False,'physical_stopping_verified':False,'final_qualification':not args.provisional,'cycles':args.cycles,
                    'profile_hash':camera_ready['detector']['profile_hash'],
                    'inputs':{str(path.resolve()):digest(path) for path in [args.server,config_path,
                        args.repo/'scripts/verify-go2-demo.py',args.repo/'tests/fixtures/go2-demo/runtime.py',
                        args.repo/'tests/fixtures/go2-demo/camera.py',args.repo/'server/crates/rerun-xr-server/src/go2_detector.py',args.repo/'scripts/qualified-native-build.py',
                        Path(ready['ar_module_source']),Path(ready['profile_source']),Path(ready['marker_helper_source']),args.repo/'tests/test_go2_detector.py']}}
                for relative,expected in native_identity.source_inputs(args.repo).items():evidence['inputs'][str(args.repo/relative)]=expected
                build_source=args.build_receipt or Path(env.get('RERUN_XR_NATIVE_BUILD_RECEIPT',str(Path(env['RERUN_XR_BUILDS'])/'native-build.json')))
                evidence['inputs'][str(build_source.resolve())]=digest(build_source)
                receipt=args.output/'go2-pre-review.json';write_json(receipt,evidence)
                command=['scripts/dev','run','--','env','RERUN_XR_BUILDS='+env['RERUN_XR_BUILDS'],'python3','scripts/create-review.py','--go2-evidence',str(receipt),'--keep-staging']
            else:
                command=['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation',
                    '-executeMethod',args.unity_entry,'-logFile',str(args.output/'unity.log')]
            result=await asyncio.to_thread(subprocess.run,command,cwd=args.repo,env=unity_env,timeout=9000 if args.review else 900)
            if result.returncode:raise RuntimeError('Production Unity Go2 journey/review failed; inspect retained logs')
            if not args.review:
                proof=json.loads((args.output/'unity/go2-live-verification.json').read_text())
                assert proof.get('result')=='passed' and proof.get('go2_demo_completed') is True, 'Unity entry must provide actual live-journey evidence, not merely exit successfully'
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
            cases.extend(await host_contract(args,ready,fixture,env,children,logs))
        for path,expected in initial_inputs.items():
            assert digest(path)==expected,'Qualification input changed during verification: '+path
        identities={'fixture':digest(args.repo/'tests/fixtures/go2-demo/runtime.py'),'verifier':digest(__file__),
                    'ar_module':ready['ar_module_sha256']}
        if args.server:identities['host']=digest(args.server)
        inputs={str((args.repo/p).resolve()):digest(args.repo/p) for p in ['scripts/verify-go2-demo.py','tests/fixtures/go2-demo/runtime.py','tests/fixtures/go2-demo/camera.py','server/crates/rerun-xr-server/src/go2_detector.py','tests/test_go2_detector.py']}
        inputs.update(initial_inputs)
        for key in ('ar_module_source','profile_source','marker_helper_source'):
            inputs[ready[key]]=digest(ready[key])
        if args.server:
            inputs[str(args.server.resolve())]=digest(args.server)
            inputs[str((args.output/'showcase.json').resolve())]=digest(args.output/'showcase.json')
        report={'result':'passed','cases':cases,'identities':identities,'sdk_version':ready['sdk_version'],
                'dimos_ar_version':ready['dimos_ar_version'],'actual_unchanged_armodule':True,
                'sdk032_actual_proxy':True,'native_motion':'deterministic in-memory Spec dependency',
                'physical_robot_connected':False,'physical_stopping_verified':False,
                'final_qualification':bool(args.server and not args.provisional),'qualification_mode':'provisional' if args.provisional else 'final',
                'native_source_identity_sha256':native_identity.source_digest(native_inputs),'build_receipt':str(build_receipt) if build_receipt else None,
                'detector_unit_tests_strict':True,'host_tested':bool(args.server),'cycles':args.cycles if args.server else 0,'inputs':inputs,'unity_tested':bool(args.unity_entry or args.review),'elapsed_seconds':time.monotonic()-started}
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
    parser.add_argument('--unity-entry',help='Run actual Unity fixture entry while owned TLS host/native fixture remain live')
    parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    if not 1<=args.cycles<=100:parser.error('--cycles must be1..100')
    if (args.review or args.unity_entry) and not args.server:parser.error('--review/--unity-entry requires --server')
    if args.review and args.cycles<20:parser.error('Review qualification requires at least20 native/camera cycles')
    if args.review and args.provisional:parser.error('A provisional debug build cannot produce final review evidence')
    if args.review and args.unity_entry:parser.error('Choose --review or --unity-entry')
    asyncio.run(main(args))
