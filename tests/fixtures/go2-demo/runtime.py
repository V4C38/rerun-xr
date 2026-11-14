#!/usr/bin/env python3
"""Owned synthetic native navigation/SDK fixture around unmodified installed ARModule.

Never imports a robot driver or connects to physical hardware. The native Spec and
in-memory transports are test dependencies; all control policy, sockets, leases,
previews and goal/outcome correlation belong to the actual installed ARModule.
"""
from __future__ import annotations

import argparse
import asyncio
from collections import deque
import hashlib
import importlib.metadata
import importlib.util
import inspect
import json
import math
from pathlib import Path
import signal
import threading
import time
import uuid


def write_json(path, value):
    temporary = path.with_suffix('.next')
    temporary.write_text(json.dumps(value, indent=2, allow_nan=False) + '\n')
    temporary.replace(path)


def run(args):
    import numpy as np
    import rerun as rr
    import rerun.blueprint as rrb
    from dimos.ar.module import ARModule
    import dimos.ar.robot.profiles.unitree_go2 as go2_profile
    import dimos.perception.fiducial.marker_pose as marker_helpers
    from dimos.core.global_config import global_config
    from dimos.core.stream import Transport
    from dimos.protocol.rpc.spec import RPCSpec
    from dimos.msgs.geometry_msgs.Pose import Pose
    from dimos.msgs.geometry_msgs.PoseStamped import PoseStamped
    from dimos.msgs.nav_msgs.OccupancyGrid import OccupancyGrid
    from dimos.msgs.nav_msgs.Path import Path as RobotPath
    from dimos_lcm.std_msgs import String

    assert rr.__version__ == '0.32.0', 'Use the unchanged DimOS SDK environment'
    args.output.mkdir(parents=True, exist_ok=True)
    global_config.update(listen_host='127.0.0.1', robot_ip='127.0.0.1')

    class NoNetworkRPC(RPCSpec):
        def __init__(self, **_kwargs):
            pass
        def start(self):
            pass
        def stop(self):
            pass
        def serve_module_rpc(self, _module, name=None):
            pass

    class MemoryTransport(Transport):
        def __init__(self):
            self.callbacks = []
        def broadcast(self, _stream, value):
            for callback in tuple(self.callbacks):
                callback(value)
        def subscribe(self, callback, selfstream=None):
            self.callbacks.append(callback)
            return lambda: self.callbacks.remove(callback) if callback in self.callbacks else None
        def start(self):
            pass
        def stop(self):
            self.callbacks.clear()

    class NativeNavigation:
        def __init__(self):
            self.lock = threading.Lock()
            self.goals = []
            self.stops = 0
            self.beats = 0
            self.current = None
            self.position = [0., 0., .33]
            self.yaw = 0.
            self.motion = None
            self.accept_goals = True
            self.recovery_delay = 0.
            self.effective_offset = [0.,0.,0.]
            self.effective_position = None
        def ar_navigation_heartbeat(self, epoch, revision, deadline):
            with self.lock:
                self.beats += 1
            return time.monotonic() < deadline
        def ar_navigation_goal(self, goal, epoch, revision, deadline):
            with self.lock:
                if not self.accept_goals or time.monotonic() > deadline:
                    return False
                self.current = goal
                self.effective_position = [float(v)+offset for v,offset in zip(goal.position,self.effective_offset)]
                self.goals.append({'ts': float(goal.ts), 'position': list(goal.position),
                                   'epoch': epoch, 'revision': revision,'effective_position':list(self.effective_position)})
                if len(self.goals) > 128:
                    raise RuntimeError('Fixture goal observation limit exceeded')
            # Real transport dispatch is asynchronous, as it is in the native stack.
            transport['ar_navigation_status'].publish(String(json.dumps({'goal_ts': goal.ts, 'phase': 'accepted'})))
            transport['path'].publish(RobotPath(ts=time.time(), frame_id='odom', poses=[
                PoseStamped(ts=goal.ts, position=list(self.position)),
                PoseStamped(ts=goal.ts, position=list(self.effective_position))]))
            return True
        def ar_navigation_recover(self, epoch, revision, deadline):
            time.sleep(self.recovery_delay)
            return time.monotonic() < deadline
        def stop(self, _message):
            with self.lock:
                self.stops += 1
                self.current = None
                self.motion = None
        def advance(self):
            with self.lock:
                if self.motion is None:return
                start,duration,position,delta,yaw,turn=self.motion
                fraction=min(1.,max(0.,(time.monotonic()-start)/duration))
                self.position=[p+fraction*d for p,d in zip(position,delta)]
                self.yaw=yaw+fraction*turn
                if fraction>=1.:self.motion=None
        def move(self,delta,yaw,duration):
            if len(delta)!=3 or not all(isinstance(v,(int,float)) and math.isfinite(v) and abs(v)<=1. for v in delta):raise ValueError('Bounded3D movement required')
            if not isinstance(yaw,(int,float)) or not math.isfinite(yaw) or abs(yaw)>1.:raise ValueError('Bounded native yaw required')
            if not isinstance(duration,(int,float)) or not .5<=duration<=2.:raise ValueError('Native movement duration must be .5..2seconds')
            with self.lock:
                if self.current is None:raise ValueError('Movement requires an admitted native goal')
                self.motion=(time.monotonic(),duration,list(self.position),list(delta),self.yaw,float(yaw))
        def snapshot(self):
            with self.lock:
                return {'goals': list(self.goals), 'stops': self.stops, 'heartbeats': self.beats,
                        'position': list(self.position), 'yaw':self.yaw,'moving_fixture':self.motion is not None,'active': self.current is not None}
        def finish(self, phase='succeeded', stamp=None):
            with self.lock:
                goal = self.current
                if stamp is None:
                    if goal is None:
                        raise ValueError('No active synthetic goal')
                    stamp = float(goal.ts)
                    if phase == 'succeeded':
                        self.position = [self.effective_position[0],self.effective_position[1],self.position[2]]
                        self.yaw=float(goal.yaw)
                    self.current = None
                    self.motion=None
            transport['ar_navigation_status'].publish(String(json.dumps({'goal_ts': stamp, 'phase': phase})))

    native = NativeNavigation()
    module = ARModule(port=args.ar_port, ip_relay_url=None, rpc_transport=NoNetworkRPC,
                      localization={'providers': []})
    transport = {}
    for name in [*module.inputs, *module.outputs]:
        transport[name] = MemoryTransport()
        module.set_transport(name, transport[name])
    # The same native Spec dependency used by the normal blueprint.
    module._navigation_control = native
    transport['stop_movement'].subscribe(native.stop)
    stopped = threading.Event()
    for sig in (signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, lambda *_: stopped.set())
    camera_spec=importlib.util.spec_from_file_location('go2_fixture_camera',Path(__file__).with_name('camera.py'))
    camera_fixture=importlib.util.module_from_spec(camera_spec);camera_spec.loader.exec_module(camera_fixture)
    camera_revision=0;camera_position=None
    sdk_pause_until=0.
    sdk_pose_delay=0.
    pose_history=deque(maxlen=64)
    recording_id = str(uuid.uuid4())
    rr.init('go2-demo-fixture', recording_id=recording_id, spawn=False)
    proxy = rr.serve_grpc(grpc_port=args.proxy_port, server_memory_limit='128MB')
    # Matches the normal Go2 blueprint: points exist but its desktop view hides LiDAR.
    rr.send_blueprint(rrb.Blueprint(rrb.Spatial3DView(
        origin='world',overrides={'world/lidar':rrb.EntityBehavior(visible=False)})))
    rr.log('/', rr.ViewCoordinates.FLU, static=True)
    # Use the installed producer itself. The normal Go2 bridge applies no visual
    # override to world/global_costmap, so its default OccupancyGrid.to_rerun()
    # supplies a four-vertex, two-triangle quad with top-left UVs and RGBA texture.
    cells=np.zeros((120,120),dtype=np.int8)
    cells[:2,:]=-1
    cells[8:14,12:20]=100
    cells[102:110,88:96]=50
    occupancy=OccupancyGrid(grid=cells,resolution=.05,origin=Pose(position=[-3.,-3.,0.]),frame_id='odom')
    mesh=occupancy.to_rerun()
    texture=bytes(mesh.albedo_texture_buffer.as_arrow_array()[0].as_py())
    texture_format=mesh.albedo_texture_format.as_arrow_array()[0].as_py()
    (args.output/'costmap-source.rgba').write_bytes(texture)
    write_json(args.output/'costmap-source.json',{'synthetic':True,'entity_path':'/world/global_costmap',
        'producer':'installed OccupancyGrid.to_rerun() defaults','resolution_m':.05,'grid_size':[120,120],
        'origin':[-3.,-3.,0.],'positions':mesh.vertex_positions.as_arrow_array().to_pylist(),
        'triangle_indices':mesh.triangle_indices.as_arrow_array().to_pylist(),
        'uv':mesh.vertex_texcoords.as_arrow_array().to_pylist(),'texture_format':texture_format,
        'texture_sha256':hashlib.sha256(texture).hexdigest(),'texture_bytes':len(texture),
        'grid_values':[-1,0,50,100],'grid_sha256':hashlib.sha256(cells.tobytes()).hexdigest()})
    started = False
    try:
        module.build()
        module.start()
        started = True
        source = Path(inspect.getfile(ARModule))
        write_json(args.output/'fixture-ready.json', {
            'synthetic': True, 'physical_robot_connected': False,
            'ar_endpoint': f'ws://127.0.0.1:{args.ar_port}', 'rerun_proxy': proxy,
            'application_id': 'go2-demo-fixture', 'recording_id': recording_id,
            'sdk_version': rr.__version__, 'dimos_ar_version': importlib.metadata.version('dimos-ar'),
            'ar_module_source': str(source), 'ar_module_sha256': hashlib.sha256(source.read_bytes()).hexdigest(),
            'profile_source': inspect.getfile(go2_profile),
            'marker_helper_source': inspect.getfile(marker_helpers),
            'costmap_helper_source':inspect.getfile(OccupancyGrid),
            'pid': __import__('os').getpid(),
        })
        seen = -1
        ticks = 0
        while not stopped.wait(.05):
            now = time.time()
            native.advance();sample=native.snapshot();position=sample['position'];yaw=sample['yaw']
            pose_history.append((time.monotonic(),now,list(position),yaw))
            if camera_position!=(position,yaw):
                camera_revision+=1;camera_position=(list(position),yaw)
                # One fixed room-from-native transform for the entire run. Robot motion
                # changes calibrated observations; a new generation never relabels an old pose.
                room_position=[.2-position[1],position[2],-1.3-position[0]]
                header,pixels,expected=camera_fixture.synthetic_frame(translation=room_position,capture=camera_revision)
                if yaw:
                    old=expected.copy();c,s=math.cos(yaw),math.sin(yaw)
                    expected[:3,:3]=expected[:3,:3]@np.array([[c,-s,0.],[s,c,0.],[0.,0.,1.]])
                    header['room_from_optical']=(expected@np.linalg.inv(old)@np.asarray(header['room_from_optical']).reshape(4,4)).reshape(-1).tolist()
                metadata_name=f'camera-frame-{camera_revision:04d}.json'
                grayscale_name=f'camera-frame-{camera_revision:04d}.gray'
                write_json(args.output/metadata_name,header)
                pixel_path=args.output/grayscale_name;pixel_next=pixel_path.with_suffix('.next')
                pixel_next.write_bytes(pixels);pixel_next.replace(pixel_path)
                write_json(args.output/'camera-current.json',{'schema':1,'revision':camera_revision,
                    'metadata_file':metadata_name,'gray_file':grayscale_name,'native_position':position,'native_yaw':yaw,
                    'expected_room_from_base':expected.reshape(-1).tolist()})
            transport['odom'].publish(PoseStamped(ts=now, frame_id='odom', position=position,orientation=[0.,0.,math.sin(yaw/2),math.cos(yaw/2)]))
            if time.monotonic()>=sdk_pause_until:
                cutoff=time.monotonic()-sdk_pose_delay
                delayed=next((sample for sample in reversed(pose_history) if sample[0]<=cutoff),pose_history[0])
                _,pose_time,pose_position,pose_yaw=delayed
                # Preserve producer sample time: this is a delayed pose stream,
                # not an old pose relabelled as newly captured data.
                rr.set_time('log_time', timestamp=pose_time)
                rr.log('/world/odom', rr.Transform3D(translation=pose_position,rotation=rr.Quaternion(xyzw=[0.,0.,math.sin(pose_yaw/2),math.cos(pose_yaw/2)])))
                rr.set_time('log_time', timestamp=now)
                # New immutable point payload every tick exercises real GPU/resource retirement
                # during long live views and source reopening, without a dense synthetic cloud.
                drift=.01*math.sin(ticks*.37)
                rr.log('/world/lidar', rr.Points3D([[.4+drift, .1, .5], [.8+drift, .1, .5], [1.2+drift, .1, .5]], radii=.03))
                rr.log('/world/global_costmap', mesh)
            if ticks % 20 == 0:
                transport['global_costmap'].publish(OccupancyGrid(
                    grid=cells, resolution=.05,
                    origin=Pose(position=[-3., -3., 0.]), frame_id='odom', ts=now))
            ticks += 1
            request = args.output/'fixture-command.json'
            if request.is_file():
                command = json.loads(request.read_text())
                if command['id'] > seen:
                    seen = command['id']
                    error = None;details={}
                    try:
                        action = command['action']
                        if action == 'finish':
                            native.finish(command.get('phase', 'succeeded'), command.get('goal_ts'))
                        elif action == 'move_native':
                            native.move(command['delta'],command['yaw_delta'],command['seconds'])
                        elif action == 'sdk_pose_delay':
                            delay=command['seconds']
                            if not isinstance(delay,(int,float)) or not math.isfinite(delay) or not 0.<=delay<=.45:raise ValueError('SDK pose delay must be0..450ms')
                            sdk_pose_delay=float(delay);details['sdk_pose_delay_seconds']=sdk_pose_delay
                        elif action == 'replay_assets':
                            async def replay_assets():
                                server=module._ws_server
                                snapshot=module._interaction_controller.state.snapshot()
                                count=0
                                for slot in ('preview','active_goal'):
                                    body=snapshot.get(slot)
                                    if not isinstance(body,dict):continue
                                    ref=body.get('route_ref')
                                    if not isinstance(ref,dict):
                                        body=await server.prepare_outbound_async(body)
                                        ref=body.get('route_ref')
                                    if not isinstance(ref,dict):continue
                                    asset=server.bulk.get('route',ref)
                                    if asset is None:continue
                                    for peer in server._peers():
                                        if count>=8:raise ValueError('Fixture replay bound exceeded')
                                        if not peer.busy:
                                            peer.enqueue(asset);count+=1
                                return count
                            details['assets_replayed']=asyncio.run_coroutine_threadsafe(replay_assets(),module._loop).result(timeout=2)
                        elif action == 'effective_offset':
                            offset=command['offset']
                            if len(offset)!=3 or not all(isinstance(v,(int,float)) and abs(v)<=.25 for v in offset):
                                raise ValueError('Fixture effective offset must be3 bounded metres')
                            native.effective_offset=list(offset)
                        elif action == 'pause_sdk':
                            duration=command['seconds']
                            if not isinstance(duration,(int,float)) or not 0.<=duration<=5.:
                                raise ValueError('SDK-only pause must be0..5seconds')
                            # Robot odometry, native heartbeat and the unchanged ARModule
                            # remain live. Only this SDK producer temporarily goes stale.
                            sdk_pause_until=time.monotonic()+duration
                            details['sdk_pause_seconds']=duration
                        elif action == 'close_ar_control':
                            client_id=command['client_id']
                            if not isinstance(client_id,str) or len(client_id)!=32 or any(c not in '0123456789abcdef' for c in client_id):
                                raise ValueError('Expected an exact production AR client identity')
                            async def close_ar_control():
                                connections=module._ws_server._active_connections()
                                selected=[c for c in connections if c.client_id==client_id]
                                if len(selected)!=1 or len(connections)<2:
                                    raise ValueError('Selective close requires one known control connection and retained observers')
                                retained=[c.client_id for c in connections if c.client_id!=client_id]
                                await selected[0].websocket.close(code=1011,reason='Owned fixture control-lane fault')
                                return {'closed_client_id':client_id,'retained_client_ids':retained}
                            details.update(asyncio.run_coroutine_threadsafe(close_ar_control(),module._loop).result(timeout=2))
                        elif action == 'recovery_delay':
                            delay=command['seconds']
                            if not isinstance(delay,(int,float)) or not math.isfinite(delay) or not 0.<=delay<=.4:raise ValueError('Native recovery delay must be0..400ms')
                            native.recovery_delay=float(delay)
                            details['native_recovery_delay_seconds']=native.recovery_delay
                        elif action == 'reject_goals':
                            native.accept_goals = not command.get('reject', True)
                        elif action == 'shutdown':
                            stopped.set()
                        elif action != 'snapshot':
                            raise ValueError('Unknown fixture action')
                    except Exception as exc:
                        error = str(exc)
                    write_json(args.output/'fixture-reply.json', {'id': seen, 'error': error, **details, **native.snapshot()})
            write_json(args.output/'fixture-state.json', native.snapshot())
            rr.get_global_data_recording().flush()
    finally:
        if started:
            module.stop()
        rr.disconnect()
        write_json(args.output/'fixture-shutdown.json', {'synthetic': True, 'module_stopped': started,
                                                        **native.snapshot()})


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--ar-port', type=int, required=True)
    parser.add_argument('--proxy-port', type=int, required=True)
    run(parser.parse_args())
