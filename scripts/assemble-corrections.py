#!/usr/bin/env python3
"""Stage and register correction packages without rebuilding sources.

prepare performs the four necessary recheckpoint operations. register only binds
existing outputs. verify is read-only. MRI and MASt3R are never passed to
the recheckpoint tool. Package staging never installs app resources or retires data.
After registration, anchors runs the source-bound nuScenes pose-sidecar generator
with the current SDK-enabled Python, before catalogue materialization.

Development preparation uses --development --native-tool PATH on each action.
It preserves immutable report flags and does not claim source/runtime/public
qualification. After the complete candidate is integrated, strict registration
can consume receipts/source-reference/ID.json and receipts/recheckpoint/ID.json
from the standalone native verifiers without regenerating package bytes.
Development mode defers source/equivalence checks and records pending status;
bound external receipts can later qualify the same package bytes in strict mode.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT), str(ROOT / 'scripts')]
from assistant.semantic.package import VerifiedPackage, digest
from assistant.semantic.bundle import SemanticStore

_spec = importlib.util.spec_from_file_location('correction_integration', ROOT / 'scripts/integrate-selection.py')
integration = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(integration)
knowledge = integration.module('correction_knowledge_inputs', ROOT / 'scripts/prepare-selection-knowledge.py')
IDS = integration.IDS
REUSES = {'openneuro-mri', 'mast3r-slam'}
RECHECKPOINT_SOURCE = ROOT / 'server/crates/rerun_xr_package/src/recheckpoint.rs'


def development(args):
    return getattr(args, 'development', False)


def generation_tool(args):
    native = getattr(args, 'native_tool', None)
    if development(args) and native is None:
        raise ValueError('Development staging requires --native-tool')
    return native or args.recheckpoint


def verification_tool(args):
    return getattr(args, 'verification_tool', None) or getattr(args, 'native_tool', None) or args.recheckpoint


def package_at(args, path):
    # Development staging checks manifest structure and resource sizes, leaving
    # full resource hashing and replay qualification to final verification.
    return VerifiedPackage(path, verify_all=not development(args))


def positive_count(value):
    return type(value) is int and value > 0


def receipt_matches(proof, expected):
    return isinstance(proof, dict) and all(type(proof.get(key)) is type(value) and proof[key] == value for key, value in expected.items())


def profile_sha(package):
    raw = json.dumps(package.manifest.get('profile'), sort_keys=True, separators=(',', ':'), ensure_ascii=False, allow_nan=False).encode()
    return hashlib.sha256(raw).hexdigest()


def source_reference_qualified(args, identity, package, report):
    if report.get('reference_verified') is True:
        return True
    path = args.output / 'receipts/source-reference' / (identity + '.json')
    if not path.exists():
        return False
    proof = read(path)
    expected = dict(schema=1, result='passed', source_sha256=package.source_sha,
                    native_manifest_sha256=package.identity, store_id=package.store_id,
                    profile_sha256=profile_sha(package), native_tool_sha256=digest(verification_tool(args)))
    if not receipt_matches(proof, expected) or not positive_count(proof.get('checked_source_targets')):
        raise ValueError('External source-reference receipt is stale: ' + identity)
    return True


def external_equivalence(args, identity, original, package):
    path = args.output / 'receipts/recheckpoint' / (identity + '.json')
    if not path.exists():
        return False
    proof = read(path)
    expected = dict(schema=1, result='passed', source_sha256=original.source_sha,
                    native_manifest_sha256=original.identity, replay_manifest_sha256=package.identity,
                    store_id=package.store_id, recheckpoint_tool_sha256=digest(verification_tool(args)))
    if not receipt_matches(proof, expected) or not positive_count(proof.get('checked_boundaries')):
        raise ValueError('External recheckpoint receipt is stale: ' + identity)
    return True


def read(path):
    return json.loads(Path(path).read_text())


def atomic_write(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    data = json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False) + '\n'
    with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent, prefix='.' + path.name, delete=False) as stream:
        pending = Path(stream.name)
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    try:
        pending.replace(path)
    finally:
        pending.unlink(missing_ok=True)


def location(output, value):
    if not isinstance(value, str) or not value:
        raise ValueError('Missing assembly path')
    path = Path(value)
    if not path.is_absolute():
        if '..' in path.parts:
            raise ValueError('Assembly paths cannot traverse their output root')
        path = output / path
    return path


def non_timeline_files(package):
    return {row['path']: (row['length'], row['sha256']) for row in package.manifest['files'] if not row['path'].startswith('timelines/')}


def preflight(args):
    """Read every source and qualified input before prepare creates any output."""
    generation_tool(args)  # Development mode always requires the deferred CLI.
    config = read(args.config)
    rows = config.get('recordings', [])
    if config.get('schema') != 1 or tuple(row.get('id') for row in rows) != IDS:
        raise ValueError('Assembly recipe must contain the six correction IDs in order')
    catalogue = integration.recipe(args.catalogue)
    catalogue_rows = {row['id']: row for row in catalogue['recordings']}
    checked = []
    for row in rows:
        identity = row['id']
        reuse = identity in REUSES
        if ('reuse_package' in row) != reuse or ('native_package' in row) == reuse:
            raise ValueError('Only MRI and MASt3R may reuse qualified packages: ' + identity)
        expected = row.get('expected_source_sha256')
        if expected != catalogue_rows[identity].get('source_sha256'):
            raise ValueError('Assembly/catalogue source binding differs: ' + identity)
        source = location(args.output, row['source'])
        if source.is_symlink() or not source.is_file() or digest(source) != expected:
            raise ValueError('Original source is absent or changed: ' + identity)
        input_path = location(args.output, row['reuse_package' if reuse else 'native_package'])
        if not (input_path / 'manifest.json').is_file():
            raise ValueError('Qualified native package is still pending: ' + identity)
        package = package_at(args, input_path)
        if package.source_sha != expected:
            raise ValueError('Native package source binding differs: ' + identity)
        if reuse:
            if package.identity != row.get('reuse_manifest_sha256'):
                raise ValueError('Qualified reuse package changed: ' + identity)
            if not development(args):
                integration.bounded(input_path)
        report_path = input_path / 'metadata/report.json'
        report = read(report_path) if report_path.is_file() else {}
        reference_qualified = source_reference_qualified(args, identity, package, report)
        if not reference_qualified and not development(args):
            raise ValueError('Native source-reference qualification is absent: ' + identity)
        final = args.output / 'packages' / identity
        if not reuse and final.resolve() == input_path.resolve():
            raise ValueError('Native and final package paths must be distinct: ' + identity)
        inputs = row.get('semantic_inputs', {})
        if not isinstance(inputs, dict) or set(inputs) != set(knowledge.INPUTS[identity][1]):
            raise ValueError('Invalid semantic inputs: ' + identity)
        for value in inputs.values():
            path = location(args.output, value)
            if path.is_symlink() or not path.exists():
                raise ValueError('Semantic input is absent or linked: ' + identity)
        if 'reuse_archive' in row:
            archive = row['reuse_archive']
            path = location(args.output, archive['path'])
            if path.is_symlink() or not path.is_file() or path.stat().st_size != archive['bytes'] or digest(path) != archive['sha256']:
                raise ValueError('Qualified reuse archive changed: ' + identity)
        if 'reuse_semantic_bundle' in row:
            path = location(args.output, row['reuse_semantic_bundle'])
            with SemanticStore(path, input_path) as store:
                if store.identity != row.get('reuse_semantic_revision'):
                    raise ValueError('Qualified reuse semantic companion changed: ' + identity)
        checked.append(dict(row=row, source=source, input_path=input_path, package=package, final=final, reuse=reuse,
                            source_reference_qualified=reference_qualified))
    return catalogue, checked


def receipt_path(args, identity):
    return args.output / 'receipts/assembly' / (identity + '.json')


def verify_final(args, item):
    row, original, final = item['row'], item['package'], item['final']
    if not (final / 'manifest.json').is_file():
        raise ValueError('Final bounded package is still pending: ' + row['id'])
    package = package_at(args, final)
    if not development(args):
        integration.bounded(final)
    if (package.source_sha != original.source_sha or package.store_id != original.store_id
            or package.manifest.get('complete') != original.manifest.get('complete')
            or (not development(args) and non_timeline_files(package) != non_timeline_files(original))):
        raise ValueError('Final package changed original source resources or status: ' + row['id'])
    if item['reuse']:
        if package.identity != row['reuse_manifest_sha256']:
            raise ValueError('Reused final package identity differs: ' + row['id'])
    else:
        path = receipt_path(args, row['id'])
        if not path.is_file():
            raise ValueError('Existing derivative lacks a native equivalence receipt: ' + row['id'])
        proof = read(path)
        expected = dict(schema=1,source_manifest_sha256=original.identity, manifest_sha256=package.identity,
                        source_sha256=original.source_sha)
        if not receipt_matches(proof,expected):
            raise ValueError('Native equivalence receipt is stale: ' + row['id'])
        if proof.get('verification_deferred') is True:
            if proof.get('store_id') != package.store_id or any(not isinstance(proof.get(key), str) or re.fullmatch('[0-9a-f]{64}', proof[key]) is None for key in ('generation_tool_sha256', 'generation_source_sha256')) or proof.get('native_recheckpoint_verified') is not False:
                raise ValueError('Deferred generation receipt is invalid: ' + row['id'])
            item['package_equivalence_verified'] = external_equivalence(args, row['id'], original, package)
            if not item['package_equivalence_verified'] and not development(args):
                raise ValueError('Deferred package equivalence qualification is pending: ' + row['id'])
        else:
            expected = dict(recheckpoint_binary_sha256=digest(generation_tool(args)), recheckpoint_source_sha256=digest(RECHECKPOINT_SOURCE), native_recheckpoint_verified=True)
            if not receipt_matches(proof,expected):
                raise ValueError('Native equivalence receipt is stale: ' + row['id'])
            item['package_equivalence_verified'] = True
    if item['reuse']:
        item['package_equivalence_verified'] = True
    return package


def clone_once(source, target):
    if source.resolve() == target.resolve():
        return
    if target.exists() or target.is_symlink():
        raise ValueError('Refusing to replace existing assembly output: ' + str(target))
    target.parent.mkdir(parents=True, exist_ok=True)
    # These packages live on the configured APFS drive. No full-copy fallback.
    subprocess.run(['/bin/cp', '-cR' if source.is_dir() else '-c', str(source), str(target)], check=True)


def prepare(args):
    _, items = preflight(args)
    tool = generation_tool(args)
    if not tool.is_file():
        raise ValueError('Qualified recheckpoint tool is absent')
    for item in items:
        if item['final'].exists():
            verify_final(args, item)  # Reject stale outputs before any new work.
    estimated_copy_bytes = sum(sum(row['length'] for row in item['package'].manifest['files'])
                               + (item['input_path'] / 'manifest.json').stat().st_size
                               for item in items if not item['reuse'] and not item['final'].exists())
    reserve=getattr(args,'copy_reserve_bytes',int(os.environ.get('RERUN_XR_COPY_RESERVE_BYTES',33*1024**3)))
    if reserve<30*1024**3:raise ValueError('Assembly copy reserve is below 30 GiB')
    # The new CLI explicitly COW-clones immutable packs and independently admits
    # any full-copy fallback. Legacy examples retain their full logical budget.
    copy_budget=0 if getattr(args,'native_tool',None) is not None else estimated_copy_bytes
    if shutil.disk_usage(args.output).free < reserve + copy_budget:
        raise ValueError('Restore the required free-space reserve before assembly')
    for item in items:
        row, original, final = item['row'], item['package'], item['final']
        if not final.exists():
            final.parent.mkdir(parents=True, exist_ok=True)
            if item['reuse']:
                clone_once(item['input_path'], final)
            else:
                if shutil.disk_usage(args.output).free < reserve:
                    raise ValueError('Restore the required storage reserve before recheckpointing')
                binary_sha, source_code_sha = digest(tool), digest(RECHECKPOINT_SOURCE)
                if getattr(args, 'native_tool', None) is not None:
                    command=[str(tool),'recheckpoint','--package',str(item['input_path']),'--output',str(final),
                             '--copy-reserve-mib',str((reserve+1024**2-1)//1024**2)]
                    if development(args):command.append('--defer-verification')
                else:
                    command=[str(tool),str(item['input_path']),str(final)]
                environment=dict(os.environ,RERUN_XR_COPY_RESERVE_BYTES=str(reserve))
                result = subprocess.run(command, check=True, capture_output=True, text=True,env=environment)
                if digest(tool) != binary_sha or digest(RECHECKPOINT_SOURCE) != source_code_sha:
                    raise ValueError('Recheckpoint tool or source changed while assembly was running')
                package = package_at(args, final)
                returned = result.stdout.strip().splitlines()[-1] if result.stdout.strip() else None
                if getattr(args, 'native_tool', None) is not None:
                    try:returned=json.loads(returned)
                    except (TypeError,ValueError):returned=None
                if returned != package.identity:
                    raise ValueError('Native recheckpoint did not return its exact manifest identity')
                if package_at(args, item['input_path']).identity != original.identity:
                    raise ValueError('Native source package changed during recheckpointing')
                proof = dict(schema=1, source_manifest_sha256=original.identity, manifest_sha256=package.identity,
                             source_sha256=original.source_sha, recheckpoint_binary_sha256=binary_sha,
                             recheckpoint_source_sha256=source_code_sha, native_recheckpoint_verified=not development(args),
                             verification_deferred=development(args), store_id=package.store_id,
                             generation_tool_sha256=binary_sha, generation_source_sha256=source_code_sha,
                             source_package=str(item['input_path']), package=str(final),
                             equivalence='Verification deferred' if development(args) else 'Native recheckpoint validates every original boundary and adjacent cursor; non-timeline source resources remain unchanged')
                atomic_write(receipt_path(args, row['id']), proof)
        verify_final(args, item)
        if 'reuse_archive' in row:
            descriptor = row['reuse_archive']
            source = location(args.output, descriptor['path'])
            target = args.output / 'archives' / (row['id'] + '.rxba.zst')
            if not target.exists():
                clone_once(source, target)
            if target.stat().st_size != descriptor['bytes'] or digest(target) != descriptor['sha256']:
                raise ValueError('Existing reuse archive is stale: ' + row['id'])
        if 'reuse_semantic_bundle' in row:
            source = location(args.output, row['reuse_semantic_bundle'])
            target = args.output / 'semantic' / row['id']
            if not target.exists():
                clone_once(source, target)
            with SemanticStore(target, final) as store:
                if store.identity != row['reuse_semantic_revision']:
                    raise ValueError('Existing reused semantic companion is stale: ' + row['id'])
    return dict(result='passed', action='prepare', recordings=list(IDS), development_staged=development(args), runtime_qualification='not_claimed',runtime_qualified=False,public_release_qualified=False, app_materialized=False)


def registration_rows(args, items):
    rows, sources = [], []
    for item in items:
        package = verify_final(args, item)
        row = item['row']
        entry = dict(id=row['id'], package=str(item['final']), source_package=str(item['input_path']),
                     source_sha256=package.source_sha, source_manifest_sha256=item['package'].identity,
                     manifest_sha256=package.identity, complete=package.manifest.get('complete'), bounded_replay=not development(args),
                     source_reference_qualified=item['source_reference_qualified'],package_equivalence_verified=item['package_equivalence_verified'],development_staged=development(args),
                     runtime_qualified=False,public_release_qualified=False,
                     admission_method='reused_qualified_package' if item['reuse'] else 'native_recheckpoint')
        if not item['reuse']:
            entry['native_recheckpoint_verified'] = item['package_equivalence_verified']
            entry['equivalence_receipt'] = str(receipt_path(args, row['id']))
            entry['equivalence_receipt_sha256'] = digest(receipt_path(args, row['id']))
        rows.append(entry)
        sources.append(dict(id=row['id'], source=str(item['source']), binding=dict(source_sha256=package.source_sha,
                            replay_manifest_sha256=package.identity, store_id=package.store_id),
                            inputs={name: str(location(args.output, path)) for name, path in row.get('semantic_inputs', {}).items()}))
    return rows, sources


def verify(args):
    catalogue, items = preflight(args)
    rows, sources = registration_rows(args, items)
    packages_path, sources_path = args.output / 'packages.json', args.output / 'semantic-sources.json'
    if packages_path.exists() and read(packages_path).get('recordings') != rows:
        raise ValueError('Registered package identities differ from verified outputs')
    if packages_path.exists():
        if not sources_path.exists() or read(sources_path).get('recordings') != sources:
            raise ValueError('Registered semantic source identities differ from verified outputs')
        if any(row.get('source_manifest_sha256') != package['manifest_sha256'] for row, package in zip(catalogue['recordings'], rows)):
            raise ValueError('Registered catalogue manifest identities differ from verified outputs')
    return dict(result='passed', action='verify', recordings=list(IDS), registered=packages_path.exists() and sources_path.exists(),
                development_staged=development(args),runtime_qualification='not_claimed',runtime_qualified=False,public_release_qualified=False, app_materialized=False)


def register(args):
    catalogue, items = preflight(args)
    rows, sources = registration_rows(args, items)
    for row, item, entry in zip(catalogue['recordings'], items, rows):
        row['source_sha256'] = entry['source_sha256']
        row['source_manifest_sha256'] = entry['manifest_sha256']
        row['native_manifest_sha256'] = item['package'].identity
        if development(args):row['preparation_status']='development_staged_source_reference_pending'
        else:row.pop('preparation_status', None)
    atomic_write(args.output / 'packages.json', dict(schema=1, assembly_recipe_sha256=digest(args.config), recordings=rows))
    atomic_write(args.output / 'semantic-sources.json', dict(schema=1, recordings=sources))
    atomic_write(args.catalogue, catalogue)
    receipt = dict(result='passed', action='register', recordings=list(IDS), packages_sha256=digest(args.output / 'packages.json'),
                   semantic_sources_sha256=digest(args.output / 'semantic-sources.json'), catalogue_sha256=digest(args.catalogue),
                   development_staged=development(args),runtime_qualification='not_claimed',runtime_qualified=False,public_release_qualified=False, app_materialized=False)
    atomic_write(args.output / 'receipts/assembly/registration.json', receipt)
    return receipt


def anchors(args):
    if not verify(args)['registered']:
        raise ValueError('Register final packages before preparing source pose anchors')
    config=read(args.config)
    row=next(row for row in config['recordings'] if row['id']=='nuscenes')
    package_path=args.output/'packages/nuscenes'
    package=package_at(args,package_path)
    acquisition=location(args.output,row['semantic_inputs']['source_root'])/'acquisition.json'
    destination=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples/nuscenes-anchors.json'
    command=[sys.executable,str(ROOT/'scripts/prepare-nuscenes-anchors.py'),'--acquisition',str(acquisition),
             '--source',str(location(args.output,row['source'])),'--package',str(package_path),'--output',str(destination)]
    subprocess.run(command,check=True,capture_output=True,text=True)
    descriptor=integration.anchor_descriptor(destination.parent,dict(id='nuscenes',source_sha256=package.source_sha,manifest_sha256=package.identity),package.store_id)
    if not descriptor:raise ValueError('Verified nuScenes source pose anchor is absent')
    receipt=dict(result='passed',action='anchors',id='nuscenes',source_sha256=package.source_sha,
                 replay_manifest_sha256=package.identity,**descriptor,development_staged=development(args),runtime_qualification='not_claimed',runtime_qualified=False,public_release_qualified=False)
    atomic_write(args.output/'receipts/assembly/nuscenes-anchors.json',receipt)
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('prepare', 'register', 'verify','anchors'))
    parser.add_argument('--config', type=Path, default=ROOT / 'preparation/selection-six/assembly.json')
    parser.add_argument('--catalogue', type=Path, default=ROOT / 'preparation/selection-six/catalogue.json')
    parser.add_argument('--output', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/recording-corrections'))
    parser.add_argument('--recheckpoint', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/cargo/release/examples/recheckpoint'))
    parser.add_argument('--copy-reserve-bytes',type=int,default=int(os.environ.get('RERUN_XR_COPY_RESERVE_BYTES',33*1024**3)),help='Free bytes retained by COW/full-copy staging; defaults to 33 GiB including the main APK slot')
    parser.add_argument('--native-tool',type=Path,help='New native CLI used to generate bounded packages')
    parser.add_argument('--verification-tool',type=Path,help='Native CLI identity used by external final qualification receipts')
    parser.add_argument('--development',action='store_true',help='Stage packages with source/equivalence qualification deferred; never claims runtime or public qualification')
    args = parser.parse_args()
    print(json.dumps(globals()[args.action](args), ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
