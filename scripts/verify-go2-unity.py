#!/usr/bin/env python3
"""Focused production Unity Go2 journey against owned unchanged ARModule fixtures.

Run after native contract qualification. This does not repeat or claim to run the
native fault matrix, build an APK, use a physical headset, or verify real stopping.
"""
import argparse
import asyncio
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import signal
import subprocess
import time


def module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


async def main(args):
    repo = Path(__file__).resolve().parents[1]
    out = args.output.resolve()
    out.mkdir(parents=True, exist_ok=False)
    native = module('go2_native_identity', repo/'scripts/qualified-native-build.py')
    native.validate(repo, args.server, args.build_receipt)
    contract = module('go2_contract_helpers', repo/'scripts/verify-go2-demo.py')
    media = module('go2_unity_identity', repo/'scripts/create-review.py')
    entry = 'RerunXR.Spikes.Editor.Go2LiveVerification.Run'
    project = repo/'clients/unity'
    before = media.go2_live_identity(project, entry)
    env = {k:v for k,v in os.environ.items() if k not in {'ROBOT_IP','ROBOT_IPS','CAN_PORT','REPLAY','REPLAY_DB','SIMULATION','DIMOS_AR_SIMULATION','PYTHONPATH'}}
    env['PYTHONUNBUFFERED'] = '1'
    children = []
    logs = []
    started = time.monotonic()
    passed = False
    def start(command, log_name):
        log = (out/log_name).open('w');logs.append(log)
        child = subprocess.Popen(list(map(str, command)), cwd=repo, env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        children.append(child)
        return child
    try:
        fixture = start([args.dimos_python, repo/'tests/fixtures/go2-demo/runtime.py', '--output', out, '--ar-port', contract.port(), '--proxy-port', contract.port()], 'fixture.log')
        ready = await contract.wait_file(out/'fixture-ready.json', process=fixture, timeout=120)
        config = {'schema':1, 'ar_endpoint':ready['ar_endpoint'], 'rerun_proxy':ready['rerun_proxy'], 'python':str(args.dimos_python), 'same_stack':True, 'application_id':'go2-demo-fixture'}
        contract.write_json(out/'showcase.json', config)
        wsport, statusport = contract.port(), contract.port()
        host = start([args.server, '--go2-showcase', out/'showcase.json', '--bind', f'127.0.0.1:{wsport}', '--tls', '--status-bind', f'127.0.0.1:{statusport}', '--no-discovery'], 'host.log')
        deadline = time.monotonic()+120
        while True:
            if host.poll() is not None:raise RuntimeError('Owned host exited; inspect host.log')
            try:
                credentials, token, identity, context = await asyncio.to_thread(contract.pinned_qr_credentials, f'http://127.0.0.1:{statusport}', wsport, out)
                break
            except OSError:
                if time.monotonic()>deadline:raise TimeoutError('Owned host startup')
                await asyncio.sleep(.1)
        unity_env = dict(env, RERUN_XR_GO2_REVIEW_URL=f'wss://127.0.0.1:{wsport}/rerun-xr', RERUN_XR_GO2_REVIEW_TOKEN=token,
            RERUN_XR_GO2_REVIEW_CODE=credentials, RERUN_XR_GO2_REVIEW_FIXTURE=str(out), RERUN_XR_GO2_REVIEW_CONTROL=str(out), RERUN_XR_GO2_OUTPUT=str(out/'unity'))
        command = ['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',entry,'-logFile',str(out/'unity.log')]
        result = await asyncio.to_thread(subprocess.run, command, cwd=repo, env=unity_env, timeout=900)
        if result.returncode:raise RuntimeError('Production Unity journey failed; inspect unity/go2-live-verification.json')
        binding = media.bind_go2_live_proof(project, before, out/'unity/go2-live-verification.json', entry)
        contract.write_json(out/'unity-source-proof.json', binding)
        native.validate(repo, args.server, args.build_receipt)
        report = {'result':'passed', 'scope':'focused production Unity Go2 journey', 'native_fault_matrix_repeated':False,
            'actual_unchanged_armodule':True, 'ar_module_sha256':ready['ar_module_sha256'], 'sdk032_actual_proxy':True,
            'native_binary':str(args.server), 'native_sha256':contract.digest(args.server), 'build_receipt':str(args.build_receipt),
            'unity_source_proof':str(out/'unity-source-proof.json'), 'elapsed_seconds':time.monotonic()-started,
            'physical_headset_verified':False, 'physical_robot_connected':False, 'physical_stopping_verified':False}
        contract.write_json(out/'verification.json', report)
        passed = True
        print(json.dumps(report, indent=2), flush=True)
    finally:
        for child in reversed(children):
            if child.poll() is None:
                os.killpg(child.pid, signal.SIGTERM)
                try:await asyncio.to_thread(child.wait, 10)
                except subprocess.TimeoutExpired:
                    os.killpg(child.pid, signal.SIGKILL);await asyncio.to_thread(child.wait, 5)
        for log in logs:log.close()
        contract.write_json(out/'shutdown.json', {'passed':passed, 'children':[{'pid':p.pid,'exit_code':p.returncode} for p in children], 'all_owned_children_reaped':all(p.poll() is not None for p in children)})


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dimos-python', type=Path, required=True)
    parser.add_argument('--server', type=Path, required=True)
    parser.add_argument('--build-receipt', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    asyncio.run(main(parser.parse_args()))
