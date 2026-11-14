"""Run the Rust socket contract against unchanged dimos-ar production callbacks.

Use the installed DimOS Python environment, passing --armodule-source pointing at
the existing dimos-ar checkout, then -- and the compiled adapter test executable.
No robot, launcher, native driver, or camera is started.
"""
from __future__ import annotations

import argparse
import asyncio
from dataclasses import replace
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import time
from types import SimpleNamespace


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--armodule-source", type=Path, required=True)
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    source = args.armodule_source.resolve(strict=True)
    sys.path.insert(0, str(source))
    # Reuse upstream's own integration fixture; its WebSocketServer, ARModule
    # callbacks and authority controller remain production code. Its native
    # publisher records goals instead of commanding physical motors.
    from dimos.ar.replication.test_server_integration import runtime
    from websockets.exceptions import ConnectionClosed

    command = args.command
    if command and command[0] == "--":
        command = command[1:]
    if not command:
        parser.error("Provide the compiled Rust test executable after --")
    fixture = runtime.__wrapped__()
    harness, module, goals, stops = next(fixture)
    # Enable the real preview/bulk path absent from upstream's basic callback
    # fixture. Only robot measurements and the native planning result are synthetic.
    supplier = harness._server._hello_supplier
    harness._server._hello_supplier = lambda identity: replace(supplier(identity), nav_goal_preview=True)
    module._previews._odometry = lambda: SimpleNamespace(position=(0., 0., 0.))
    precise_points = [(i / 499 * 1.2345678901234567, math.sin(i / 499) * .012345678901234567, 0.) for i in range(500)]
    module._previews._planner = SimpleNamespace(plan=lambda *_: precise_points)
    from dimos.msgs.geometry_msgs.PoseStamped import PoseStamped
    from dimos.msgs.nav_msgs.Path import Path as RobotPath
    publish_goal = module.goal_request.publish

    def native_goal(goal):
        publish_goal(goal)
        # Simulated native feedback enters the real coordinator, route encoder,
        # and WebSocket publisher so the concurrent-draft oracle observes actual
        # following_path rather than merely a submitted active_goal record.
        asyncio.run_coroutine_threadsafe(module.handle_path(RobotPath(
            ts=time.time(), frame_id="odom", poses=[
                PoseStamped(position=[0., 0., 0.]),
                PoseStamped(position=[goal.x, goal.y, goal.z],
                            orientation=[goal.orientation.x, goal.orientation.y,
                                         goal.orientation.z, goal.orientation.w]),
            ])), harness.loop)

    module.goal_request.publish = native_goal
    observations = {"replays": 0, "large_route": False, "pongs": 0}

    async def traffic():
        sent = {}
        iteration = 0
        while True:
            # These production enqueue operations create real mixed telemetry
            # control batches while independent RFC6455 ping/pongs run.
            module._broadcast_state()
            module._broadcast_interaction(force=True)
            harness._server.schedule_broadcast_text(json.dumps({"type":"pose", "position":[0.,0.,0.], "orientation":[0.,0.,0.,1.], "ts":time.time()}) + "\n")
            preview = module._interaction_controller.state.snapshot().get("preview") or {}
            reference = preview.get("route_ref")
            if reference:
                asset = harness._server.bulk.get("route", reference)
                if asset:
                    observations["large_route"] |= sum(len(r.encode()) for r in asset.records) > 16_384
                    assert all(len(r.encode()) <= 16_384 for r in asset.records)
                    for peer in harness._server._peers():
                        key = (id(peer), reference["revision"])
                        if not peer.busy and sent.get(key, 0) < 2:
                            # Same production retransmission path used by a
                            # bulk_get arriving after automatic push completes.
                            peer.enqueue(asset)
                            sent[key] = sent.get(key, 0) + 1
                            observations["replays"] += 1
            if iteration % 4 == 0:
                for connection in harness._server._active_connections():
                    try:
                        waiter = await connection.websocket.ping(b"go2-contract")
                        await asyncio.wait_for(waiter, 1.)
                        observations["pongs"] += 1
                    except ConnectionClosed:
                        pass  # The contract deliberately drops observer/owner sockets.
            iteration += 1
            await asyncio.sleep(.05)

    traffic_task = asyncio.run_coroutine_threadsafe(traffic(), harness.loop)
    try:
        result = subprocess.run(
            [*command, "--ignored", "--exact", "ar_module::tests::unchanged_armodule_contract"],
            env={**os.environ, "RERUN_XR_TEST_ARMODULE": f"ws://127.0.0.1:{harness.port}/ws"},
            check=False,
            timeout=30,
        )
        if result.returncode:
            return result.returncode
        assert len(goals) == 2, f"Expected exactly two explicit confirmations, got {len(goals)} native goals"
        for goal in goals:
            assert abs(goal.x - 1.0) < 1e-9 and abs(goal.y - 2.0) < 1e-9
            assert abs(goal.yaw - 0.5) < 1e-9
        assert len(stops) >= 2, "Owned retirement and owner shutdown must both reach native Stop"
        assert module._interaction_controller.state.active_goal is None
        assert observations["large_route"], "High-precision route never exercised real multipart encoding"
        assert observations["replays"] > 0, "Production immutable asset retransmission was not exercised"
        assert observations["pongs"] > 0, "Real control ping/pongs were not exercised"
        if traffic_task.done():
            traffic_task.result()
        print("Unchanged ARModule contract passed: two explicit native goals, bounded authority, passive retirement preserved motion, owned retirement/Stop delivered, " + json.dumps(observations))
        return 0
    finally:
        traffic_task.cancel()
        try:
            next(fixture)
        except StopIteration:
            pass


if __name__ == "__main__":
    raise SystemExit(main())
