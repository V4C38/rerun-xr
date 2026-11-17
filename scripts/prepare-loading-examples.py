#!/usr/bin/env python3
"""Derive smaller bundled replay packages from exact retained, pinned packages.

Original source recordings and measurement companions remain immutable. The native
deriver verifies exact retained subsets and the portable snapshot derivation only
changes replay bindings. This pipeline never claims new original-source or device
qualification and never requires the missing original RRDs.
"""
from __future__ import annotations

import argparse
import copy
import json
from pathlib import Path
import shutil
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT), str(ROOT / 'scripts')]
from assistant.semantic.package import VerifiedPackage, digest
from assistant.semantic.mobile import export_snapshot_derivative
from selection_mri import archive_prepared
from selection_panda import verify_archive
from selection_storage import atomic_cow_copy

BUILD_ROOT = Path('/Volumes/M2_EXT_1/Development/Builds')
DEFAULT_OUTPUT = BUILD_ROOT / 'example-loading'
RESOURCES = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR'
ASSETS = ROOT / 'clients/unity/Assets/StreamingAssets/RerunXRExamples'
IDS = ('go2-moving', 'nuscenes', 'hocap', 'ur5-hanoi', 'openneuro-mri', 'mast3r-slam')


def read(path):
    return json.loads(Path(path).read_bytes())


def write(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = (json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False) + '\n').encode()
    if path.is_file() and path.read_bytes() == raw:
        return
    temporary = path.with_name(path.name + '.loading-pending')
    temporary.write_bytes(raw)
    temporary.replace(path)


def expected(path, sha):
    path = Path(path)
    if path.is_symlink() or not path.is_file() or digest(path) != sha:
        raise ValueError('Pinned input is absent or changed: ' + str(path))
    return path


def configuration(args):
    recipe = read(args.recipe)
    if recipe.get('schema') != 1 or tuple(r['id'] for r in recipe['recordings']) != IDS:
        raise ValueError('Unexpected loading-example recipe')
    if not args.output.resolve().is_relative_to(BUILD_ROOT):
        raise ValueError('Generated output must remain under the external Builds root')
    return recipe


def baseline(args, recipe):
    """Freeze exact current delivery metadata before replacing its generated assets."""
    destination = args.output / 'inputs'
    index = destination / 'index.json'
    if not index.exists():
        source = expected(RESOURCES / 'Examples/index.json', recipe['input_index_sha256'])
        destination.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, index)
    expected(index, recipe['input_index_sha256'])
    value = read(index)
    entries = {r['id']: r for r in value['recordings']}
    for row in recipe['recordings']:
        if entries[row['id']]['manifest_sha256'] != row['input_manifest_sha256']:
            raise ValueError('Baseline catalogue manifest differs: ' + row['id'])
        snapshot = destination / 'knowledge' / (row['id'] + '.json')
        if not snapshot.exists():
            source = expected(RESOURCES / 'AssistantKnowledge' / snapshot.name, row['portable_sha256'])
            snapshot.parent.mkdir(exist_ok=True)
            shutil.copyfile(source, snapshot)
        expected(snapshot, row['portable_sha256'])
    return value


def source_package(recipe, row):
    path = Path(recipe['input_packages']) / row['id']
    expected(path / 'manifest.json', row['input_manifest_sha256'])
    return path


def run_tool(args, operation, source, target, profile):
    tool_sha = digest(args.tool)
    result = subprocess.run([str(args.tool), operation, str(source), str(target), profile],
                            check=True, capture_output=True, text=True)
    try:
        receipt = json.loads(result.stdout)
    except (ValueError, IndexError) as exc:
        raise ValueError('Native deriver did not return its JSON receipt: ' + result.stdout[-2000:]) from exc
    if receipt.get('result') != 'passed':
        raise ValueError('Native derivation did not pass')
    if digest(args.tool) != tool_sha:
        raise ValueError('Native tool changed during verification; retain output and verify with the final tool')
    receipt['native_tool_sha256'] = tool_sha
    return receipt


def prepare(args):
    recipe = configuration(args)
    baseline(args, recipe)
    if shutil.disk_usage(BUILD_ROOT).free < 30 * 1024**3:
        raise ValueError('Restore at least 30 GiB free before generating packages')
    if not args.tool.is_file():
        raise ValueError('Install the native derive-loading-package tool first')
    rows = []
    for row in recipe['recordings']:
        identity = row['id']
        source = source_package(recipe, row)
        target = args.output / 'packages' / identity
        target.parent.mkdir(parents=True, exist_ok=True)
        receipt_path = args.output / 'receipts' / (identity + '-derivation.json')
        verification_path = args.output / 'receipts' / (identity + '-verification.json')
        if row['profile'] == 'unchanged':
            if not target.exists():
                subprocess.run(['/bin/cp', '-cR', str(source), str(target)], check=True)
            package = VerifiedPackage(target)
            if package.identity != row['input_manifest_sha256']:
                raise ValueError('Unchanged package differs: ' + identity)
            receipt = dict(schema=1, result='passed', profile='unchanged',
                           method='exact-retained-package', input_manifest_sha256=package.identity,
                           replay_manifest_sha256=package.identity, source_sha256=package.source_sha,
                           store_id=package.store_id)
            write(receipt_path, receipt)
            write(verification_path, receipt)
        else:
            if not target.exists():
                receipt = run_tool(args, 'derive', source, target, row['profile'])
                write(receipt_path, receipt)
                # derive independently verifies its complete staging output before
                # publication. Retain that pass rather than repeat every boundary.
                write(verification_path, dict(receipt, verification_scope='native staging verification before atomic publication'))
            elif not receipt_path.exists():
                # A completed native publication can outlive an interrupted Python
                # caller. Independently verify it; never infer validity from existence.
                receipt = run_tool(args, 'verify', source, target, row['profile'])
                receipt['generation_note'] = 'Existing output independently verified; original generation receipt unavailable'
                write(receipt_path, receipt)
                write(verification_path, receipt)
            receipt = read(receipt_path)
            package = VerifiedPackage(target)
            if receipt['input_manifest_sha256'] != row['input_manifest_sha256'] or receipt['replay_manifest_sha256'] != package.identity:
                raise ValueError('Existing derivative binding differs: ' + identity)
            verification = read(verification_path) if verification_path.exists() else None
            if (verification is None or verification.get('native_tool_sha256') != digest(args.tool)
                    or verification.get('replay_manifest_sha256') != package.identity):
                verification = run_tool(args, 'verify', source, target, row['profile'])
                verification['native_tool_sha256'] = digest(args.tool)
                write(verification_path, verification)
        if row.get('output_manifest_sha256') not in (None, package.identity):
            raise ValueError('Generated package differs from final output pin: ' + identity)
        unpacked = sum(f['length'] for f in package.manifest['files']) + (target / 'manifest.json').stat().st_size
        if unpacked > row['maximum_unpacked_bytes']:
            raise ValueError('Generated recording exceeds its extracted-byte budget: ' + identity)
        if package.manifest['resource_maxima']['required_framed_bytes'] > row['maximum_required_framed_bytes']:
            raise ValueError('Generated recording exceeds its frame-resource budget: ' + identity)
        rows.append(dict(id=identity, package=str(target), source_package=str(source),
                         source_sha256=package.source_sha, source_manifest_sha256=row['input_manifest_sha256'],
                         manifest_sha256=package.identity, complete=package.manifest['complete'],
                         package_derivation_verified=True, source_reference_qualified=False,
                         package_equivalence_verified=True,
                         derivation_receipt_sha256=digest(receipt_path),
                         verification_receipt_sha256=digest(verification_path)))
        print('Prepared ' + identity + ': ' + package.identity, flush=True)
    write(args.output / 'packages.json', dict(schema=1, method='retained-package-loading-derivatives', recordings=rows))


def archive(args):
    recipe = configuration(args)
    packages = {r['id']: r for r in read(args.output / 'packages.json')['recordings']}
    rows = []
    for row in recipe['recordings']:
        identity = row['id']
        package = Path(packages[identity]['package'])
        if digest(package / 'manifest.json') != packages[identity]['manifest_sha256']:
            raise ValueError('Package changed after derivation')
        path = args.output / 'archives' / (identity + '.rxba.zst')
        path.parent.mkdir(parents=True, exist_ok=True)
        proof = args.output / 'receipts' / (identity + '-archive.json')
        if not path.exists():
            if row['profile'] == 'unchanged':
                source = expected(ASSETS / path.name, row['input_archive_sha256'])
                atomic_cow_copy(source, path, expected_sha256=row['input_archive_sha256'])
            else:
                temporary = path.with_name('.' + identity + '-' + uuid.uuid4().hex + '.zst')
                try:
                    generation = archive_prepared(package, temporary)
                    write(args.output / 'receipts' / (identity + '-archive-generation.json'), generation)
                    temporary.replace(path)
                finally:
                    # archive_prepared waits for, or kills and drains, its own compressor.
                    temporary.unlink(missing_ok=True)
                    temporary.with_suffix('.json').unlink(missing_ok=True)
        if (not proof.exists() or read(proof).get('archive_sha256') != digest(path)
                or read(proof).get('package_manifest_sha256') != packages[identity]['manifest_sha256']):
            verification = verify_archive(path, package, proof)
            verification['package_manifest_sha256'] = packages[identity]['manifest_sha256']
            write(proof, verification)
        if row.get('output_archive_sha256') not in (None, digest(path)):
            raise ValueError('Archive differs from final output pin: ' + identity)
        if path.stat().st_size > row['maximum_archive_bytes']:
            raise ValueError('Archive exceeds the pinned delivery budget: ' + identity)
        rows.append(dict(id=identity, archive_file=path.name, archive_bytes=path.stat().st_size,
                         archive_sha256=digest(path), manifest_sha256=packages[identity]['manifest_sha256'],
                         archive_roundtrip_verified=True))
        print('Archived ' + identity + ': ' + str(path.stat().st_size), flush=True)
    write(args.output / 'archives.json', dict(schema=1, recordings=rows))


def companions(args):
    recipe = configuration(args)
    baseline(args, recipe)
    entries = []
    for row in recipe['recordings']:
        identity = row['id']
        source = source_package(recipe, row)
        target = args.output / 'packages' / identity
        snapshot = args.output / 'inputs/knowledge' / (identity + '.json')
        artifact = args.output / 'portable' / snapshot.name
        artifact.parent.mkdir(parents=True, exist_ok=True)
        package = VerifiedPackage(target)
        if package.identity == row['input_manifest_sha256']:
            atomic_cow_copy(snapshot, artifact, expected_sha256=row['portable_sha256'])
            doc = read(artifact)
            receipt = dict(recording_id=doc['recording_id'], binding=doc['binding'],
                           semantic_revision=doc['semantic_revision'], sha256=digest(artifact),
                           bytes=artifact.stat().st_size)
        else:
            receipt = export_snapshot_derivative(snapshot, source, target, artifact,
                                                 expected_snapshot_sha256=row['portable_sha256'])
        receipt.update(example_id=identity, playback_package=str(target),
                       portable_snapshot=dict(path=str(artifact)))
        entries.append(receipt)
    write(args.output / 'portable-recipe.json', dict(format='rerun-xr-bundled-local-inputs/1', recordings=entries))


def materialize(args):
    recipe = configuration(args)
    value = copy.deepcopy(baseline(args, recipe))
    packages = {r['id']: r for r in read(args.output / 'packages.json')['recordings']}
    archives = {r['id']: r for r in read(args.output / 'archives.json')['recordings']}
    portable = read(args.output / 'portable-recipe.json')
    knowledge = {r['example_id']: r for r in portable['recordings']}
    recipe_rows = {r['id']: r for r in recipe['recordings']}
    replacements = {}
    for entry in value['recordings']:
        identity = entry['id']
        row, package, arc, companion = recipe_rows[identity], packages[identity], archives[identity], knowledge[identity]
        verified = VerifiedPackage(package['package'])
        verification = read(args.output / 'receipts' / (identity + '-verification.json'))
        if verification.get('result') != 'passed' or verification['replay_manifest_sha256'] != verified.identity:
            raise ValueError('Package lacks exact independent verification: ' + identity)
        if arc['manifest_sha256'] != verified.identity or not arc['archive_roundtrip_verified']:
            raise ValueError('Archive/package verification differs')
        if companion['binding']['replay_manifest_sha256'] != verified.identity:
            raise ValueError('Portable facts have stale replay binding')
        unpacked = sum(f['length'] for f in verified.manifest['files']) + (verified.root / 'manifest.json').stat().st_size
        if (unpacked > row['maximum_unpacked_bytes']
                or arc['archive_bytes'] > row['maximum_archive_bytes']
                or verified.manifest['resource_maxima']['required_framed_bytes'] > row['maximum_required_framed_bytes']):
            raise ValueError('Delivery exceeds its extracted/archive/frame budgets: ' + identity)
        replacements[entry['manifest_sha256']] = verified.identity
        entry.update(archive_bytes=arc['archive_bytes'], archive_sha256=arc['archive_sha256'],
                     manifest_sha256=verified.identity,
                     unpacked_bytes=unpacked,
                     semantic_manifest_sha256=companion['semantic_revision'], portable_sha256=companion['sha256'],
                     package_derivation_verified=True, development_staged=True)
        binding = dict(source_sha256=verified.source_sha, replay_manifest_sha256=verified.identity,
                       archive_sha256=arc['archive_sha256'], semantic_revision=companion['semantic_revision'],
                       portable_sha256=companion['sha256'])
        qualification = entry['runtime_qualification']
        qualification.update(binding, runtime_qualified=False)
        qualification['checks'] = {key: False for key in qualification['checks']}
        qualification['limitations'] = ['Retained package derivative; source evidence retained, no new original-source or device qualification claimed']
        archive_path = args.output / 'archives' / arc['archive_file']
        atomic_cow_copy(archive_path, ASSETS / arc['archive_file'], expected_sha256=arc['archive_sha256'])
        anchors = RESOURCES / 'Examples' / (identity + '-anchors.json')
        if anchors.exists() and verified.identity != row['input_manifest_sha256']:
            descriptor = read(anchors)
            old_binding = descriptor['binding']
            if old_binding['source_sha256'] != verified.source_sha or old_binding['store_id'] != verified.store_id:
                raise ValueError('Anchor source inventory differs')
            descriptor['retained_source_binding'] = dict(old_binding)
            descriptor['binding']['replay_manifest_sha256'] = verified.identity
            write(anchors, descriptor)
            entry['source_anchor_sha256'] = digest(anchors)
        row.update(output_manifest_sha256=verified.identity, output_archive_sha256=arc['archive_sha256'])
    value.update(development_staged=True, retire_obsolete_content=False)
    # Credits retain original source identity and rights; only describe this delivery derivative.
    credits = read(ASSETS / 'data-notices.json')
    for entry in credits['recordings']:
        settings = recipe_rows[entry['id']]['description']
        original = entry['changes'].split(' Loading derivative:')[0]
        entry['changes'] = original + ' Loading derivative: ' + settings
    write(ASSETS / 'data-notices.json', credits)
    (RESOURCES / 'Examples/DataCredits.json').write_bytes((ASSETS / 'data-notices.json').read_bytes())
    value['data_notices_sha256'] = digest(ASSETS / 'data-notices.json')
    write(RESOURCES / 'Examples/index.json', value)
    write(ASSETS / 'index.json', value)
    subprocess.run([sys.executable, str(ROOT / 'scripts/prepare-motion-companions.py'), '--packages', str(args.output / 'packages'), '--portable', str(args.output / 'portable')], check=True)
    value = read(RESOURCES / 'Examples/index.json')
    write(ROOT / 'assistant/semantic/bundled-local-inputs.json', portable)
    subprocess.run([sys.executable, str(ROOT / 'scripts/prepare-assistant-knowledge.py'),
                    '--builds', str(BUILD_ROOT)], check=True)
    # These pins qualify the runtime delivery; historical intro-source pins stay unchanged.
    for path in (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Editor/SixRecordingProof.cs',
                 ROOT / 'clients/unity/Assets/RerunXRUnityClient/Runtime/SixRecordingRuntimeProof.cs',
                 ROOT / 'scripts/create-review.py'):
        text = path.read_text()
        for old, new in replacements.items():
            text = text.replace(old, new)
        path.write_text(text)
    write(args.recipe, recipe)
    subprocess.run([sys.executable, str(ROOT / 'scripts/prepare-hocap-delivery-proof.py'),
                    '--recipe', str(args.recipe), '--packages', str(args.output / 'packages'),
                    '--receipt', str(args.output / 'receipts/hocap-delivery-witness.json')], check=True)
    report = dict(schema=1, result='passed', method='retained-package-loading-derivatives',
                  development_staged=True, runtime_qualified=False, public_release_qualified=False,
                  recordings=value['recordings'], hard_apk_limit_bytes=599000000,
                  actual_apk_verified=False)
    write(args.output / 'materialization.json', report)
    print(json.dumps(dict(result='materialized', recordings=len(value['recordings']),
                          archive_bytes=sum(r['archive_bytes'] for r in value['recordings']))))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('prepare', 'archive', 'companions', 'materialize', 'all'))
    parser.add_argument('--recipe', type=Path, default=ROOT / 'preparation/selection-six/loading.json')
    parser.add_argument('--output', type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument('--tool', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Toolchains/rerun-xr/bin/derive-loading-package'))
    args = parser.parse_args()
    for name in (('prepare', 'archive', 'companions', 'materialize') if args.action == 'all' else (args.action,)):
        globals()[name](args)


if __name__ == '__main__':
    main()
