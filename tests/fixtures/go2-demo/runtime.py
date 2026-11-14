#!/usr/bin/env python3
"""Owned synthetic native navigation/SDK fixture around unmodified installed ARModule.

Never imports a robot driver or connects to physical hardware. The native Spec and
in-memory transports are test dependencies; all control policy, sockets, leases,
previews and goal/outcome correlation belong to the actual installed ARModule.
"""
from __future__ import annotations

import argparse
import asyncio
import hashlib
import importlib.metadata
import importlib.util
import inspect
import json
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
            self.accept_goals = True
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
            return time.monotonic() < deadline
        def stop(self, _message):
            with self.lock:
                self.stops += 1
                self.current = None
        def snapshot(self):
            with self.lock:
                return {'goals': list(self.goals), 'stops': self.stops, 'heartbeats': self.beats,
                        'position': list(self.position), 'active': self.current is not None}
        def finish(self, phase='succeeded', stamp=None):
            with self.lock:
                goal = self.current
                if stamp is None:
                    if goal is None:
                        raise ValueError('No active synthetic goal')
                    stamp = float(goal.ts)
                    if phase == 'succeeded':
                        self.position = [self.effective_position[0],self.effective_position[1],self.position[2]]
                    self.current = None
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
    recording_id = str(uuid.uuid4())
    rr.init('go2-demo-fixture', recording_id=recording_id, spawn=False)
    proxy = rr.serve_grpc(grpc_port=args.proxy_port, server_memory_limit='128MB')
    # Matches the normal Go2 blueprint: points exist but its desktop view hides LiDAR.
    rr.send_blueprint(rrb.Blueprint(rrb.Spatial3DView(
        origin='world',overrides={'world/lidar':rrb.EntityBehavior(visible=False)})))
    rr.log('/', rr.ViewCoordinates.FLU, static=True)
    mesh = rr.Mesh3D(vertex_positions=[[-3., -3., 0.], [3., -3., 0.], [3., 3., 0.], [-3., 3., 0.]],
                     triangle_indices=[[0, 1, 2], [0, 2, 3]], vertex_colors=[[75, 95, 105]] * 4)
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
            'pid': __import__('os').getpid(),
        })
        seen = -1
        ticks = 0
        while not stopped.wait(.05):
            now = time.time()
            position = native.snapshot()['position']
            if camera_position!=position:
                camera_revision+=1;camera_position=list(position)
                # One fixed room-from-native transform for the entire run. Robot motion
                # changes calibrated observations; a new generation never relabels an old pose.
                room_position=[.2-position[1],position[2],-1.3-position[0]]
                header,pixels,expected=camera_fixture.synthetic_frame(translation=room_position,capture=camera_revision)
                metadata_name=f'camera-frame-{camera_revision:04d}.json'
                grayscale_name=f'camera-frame-{camera_revision:04d}.gray'
                write_json(args.output/metadata_name,header)
                pixel_path=args.output/grayscale_name;pixel_next=pixel_path.with_suffix('.next')
                pixel_next.write_bytes(pixels);pixel_next.replace(pixel_path)
                write_json(args.output/'camera-current.json',{'schema':1,'revision':camera_revision,
                    'metadata_file':metadata_name,'gray_file':grayscale_name,'native_position':position,
                    'expected_room_from_base':expected.reshape(-1).tolist()})
            transport['odom'].publish(PoseStamped(ts=now, frame_id='odom', position=position))
            rr.set_time('log_time', timestamp=now)
            rr.log('/world/odom', rr.Transform3D(translation=position))
            rr.log('/world/lidar', rr.Points3D([[.4, .1, .5], [.8, .1, .5], [1.2, .1, .5]], radii=.03))
            rr.log('/world/global_costmap', mesh)
            if ticks % 20 == 0:
                transport['global_costmap'].publish(OccupancyGrid(
                    grid=np.zeros((120, 120), dtype=np.int8), resolution=.05,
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
