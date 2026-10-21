#!/usr/bin/env python3
"""Reproducible controls Rust checks with mandatory external fixture/target paths."""
import argparse, hashlib, json, os, subprocess, time
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--target-dir', type=Path, required=True, help='Existing external warm Cargo target')
    parser.add_argument('--evidence', type=Path, default=Path(os.environ.get('RERUN_XR_CONTROLS_EVIDENCE', '/Volumes/M2_EXT_1/Development/Builds/m6-controls')))
    parser.add_argument('--cargo', default='cargo')
    parser.add_argument('--steps', nargs='+', choices=['server', 'adapters', 'strict', 'build'], default=['server', 'adapters', 'strict', 'build'])
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    target = args.target_dir.resolve()
    evidence = args.evidence.resolve()
    mount = Path('/Volumes/M2_EXT_1')
    if not mount.is_mount():
        raise RuntimeError('Required external SSD is not mounted')
    for directory in (target, evidence):
        if not directory.is_relative_to(mount):
            raise RuntimeError('Controls target/evidence must stay on the external SSD')
    if not target.is_dir():
        raise RuntimeError('Supply an existing warm target; this driver will not create a cold target')
    evidence.mkdir(parents=True, exist_ok=True)
    fixtures = evidence / 'test-builds'
    fixtures.mkdir(exist_ok=True)
    env = dict(os.environ, RERUN_XR_BUILDS=str(fixtures), CARGO_INCREMENTAL='0')
    env.setdefault('CARGO_HOME', '/Volumes/M2_EXT_1/Development/Caches/cargo')
    env.setdefault('RUSTUP_HOME', '/Volumes/M2_EXT_1/Development/Toolchains/rustup')
    env.setdefault('CARGO_NET_OFFLINE', 'true')
    for key in ('CARGO_HOME', 'RUSTUP_HOME'):
        if not Path(env[key]).resolve().is_relative_to(mount):
            raise RuntimeError(key + ' must stay on the external SSD')
    common = [args.cargo, '--manifest-path', str(root / 'server/Cargo.toml'), '--target-dir', str(target)]
    # Subcommands precede the manifest options in Cargo's command grammar.
    steps = {
        'server': ['test', *common[1:], '-p', 'rerun-xr-server', '-j1'],
        'adapters': ['test', *common[1:], '-p', 'rerun_xr_adapters', '--lib', '--features', 'viewer', '-j1'],
        'strict': ['clippy', *common[1:], '-p', 'rerun-xr-server', '-p', 'rerun_xr_adapters', '--all-targets', '-j1', '--', '-D', 'warnings'],
        'build': ['build', *common[1:], '-p', 'rerun-xr-server', '-p', 'rerun_xr_adapters', '--bins', '--examples', '-j1'],
    }
    receipt = {'fixture_builds': str(fixtures), 'cargo_target': str(target), 'commands': []}
    for step in args.steps:
        command = [args.cargo, *steps[step]]
        started = time.monotonic()
        with (evidence / ('controls-' + step + '.log')).open('w') as log:
            result = subprocess.run(command, cwd=root, env=env, stdout=log, stderr=subprocess.STDOUT)
        receipt['commands'].append({'step': step, 'command': command, 'RERUN_XR_BUILDS': str(fixtures), 'exit_code': result.returncode, 'elapsed_seconds': time.monotonic() - started})
        (evidence / 'controls-rust-verification.json').write_text(json.dumps(receipt, indent=2) + '\n')
        print(step, result.returncode, flush=True)
        if result.returncode:
            raise SystemExit(result.returncode)
    binary = target / 'debug/rerun-xr-server'
    if binary.is_file():
        receipt['server_sha256'] = hashlib.file_digest(binary.open('rb'), 'sha256').hexdigest()
    (evidence / 'controls-rust-verification.json').write_text(json.dumps(receipt, indent=2) + '\n')


if __name__ == '__main__':
    main()
