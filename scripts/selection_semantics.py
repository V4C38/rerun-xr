#!/usr/bin/env python3
"""Validate and freeze source-bound enrichment inputs, without installing knowledge.

Input schema 1: binding (source_sha256/replay_manifest_sha256/store_id), timeline
(name/start/end, decimal tick strings), evidence, objects, measurements, events,
and labels. Each observation has provenance {kind, evidence_refs, review}; model
observations additionally identify model/checkpoint/software. This is a staging
format, deliberately NOT rerun-xr-local-recording/1.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import tempfile
import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

FORMAT = 'rerun-xr-enrichment-input/1'
KINDS = {'recorded', 'publisher', 'derived', 'model'}
REVIEWS = {'pending', 'passed', 'rejected'}
HASH = re.compile(r'[0-9a-f]{64}\Z')
MAX_BYTES = 16 * 1024 * 1024


def canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(',', ':'), allow_nan=False).encode()


def digest(path):
    h = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()


def read(path):
    path = Path(path)
    if path.is_symlink() or not path.is_file() or path.stat().st_size > MAX_BYTES:
        raise ValueError('Input JSON is absent, symlinked or exceeds 16 MiB')
    return json.loads(path.read_bytes(), parse_constant=lambda value: (_ for _ in ()).throw(ValueError('Nonfinite JSON')))


def tick(value):
    if not isinstance(value, str) or not re.fullmatch(r'-?(0|[1-9][0-9]*)', value):
        raise ValueError('Clock ticks must be exact decimal strings')
    v = int(value)
    if not -(2**63) <= v < 2**63:
        raise ValueError('Tick exceeds i64')
    return v


def required_text(value, field):
    if not isinstance(value, str) or not value.strip() or len(value) > 2048:
        raise ValueError('Missing or invalid ' + field)
    return value


def finite_vector(value, n):
    if not isinstance(value, list) or len(value) != n or any(type(x) not in (int, float) or not math.isfinite(x) for x in value):
        raise ValueError('Invalid finite vector')


def validate(value, source, replay_manifest):
    source, replay_manifest = Path(source), Path(replay_manifest)
    if source.is_symlink() or not source.is_file() or replay_manifest.is_symlink():
        raise ValueError('Source/manifest must be regular files')
    manifest = read(replay_manifest)
    from assistant.semantic.package import VerifiedPackage
    package = VerifiedPackage(replay_manifest.parent)
    expected = dict(source_sha256=digest(source), replay_manifest_sha256=digest(replay_manifest), store_id=manifest.get('store_id'))
    required_text(expected['store_id'], 'store_id')
    if manifest.get('source_sha256') != expected['source_sha256'] or value.get('binding') != expected:
        raise ValueError('Source/replay binding mismatch')
    if value.get('schema') != 1:
        raise ValueError('Unsupported enrichment schema')
    timeline = value.get('timeline', {})
    required_text(timeline.get('name'), 'timeline name')
    lo, hi = tick(timeline.get('start')), tick(timeline.get('end'))
    if hi < lo:
        raise ValueError('Reversed timeline')
    declared = [t for t in package.timelines if t.get('name') == timeline['name']]
    if len(declared) != 1 or declared[0].get('range') != [str(lo), str(hi)]:
        raise ValueError('Timeline differs from replay manifest')
    evidence = value.get('evidence', [])
    if not isinstance(evidence, list):
        raise ValueError('Evidence must be a list')
    refs = {}
    for row in evidence:
        ref = required_text(row.get('ref'), 'evidence ref')
        if ref in refs:
            raise ValueError('Duplicate evidence reference')
        required_text(row.get('locator'), 'source evidence locator')
        if row.get('source_sha256') != expected['source_sha256']:
            raise ValueError('Evidence source differs')
        refs[ref] = row
    pending = []; targets = {}; ids = set()
    def provenance(row):
        p = row.get('provenance', {})
        if p.get('kind') not in KINDS or p.get('review') not in REVIEWS:
            raise ValueError('Invalid provenance kind/review')
        rr = p.get('evidence_refs', [])
        if not isinstance(rr, list) or not rr or any(r not in refs for r in rr):
            raise ValueError('Unknown/missing source evidence')
        if p['kind'] == 'derived':
            required_text(p.get('method'), 'derivation method')
            if not p.get('inputs') or any(r not in refs for r in p['inputs']):
                raise ValueError('Derived inputs must cite source evidence')
        if p['kind'] == 'model':
            for key in ['model_id', 'software_revision']:
                required_text(p.get(key), key)
            if not HASH.fullmatch(p.get('checkpoint_sha256', '')):
                raise ValueError('Missing pinned model checksum')
        if p['review'] != 'passed':
            pending.append(row['ref'] + ': ' + p['review'])
    def identity(row):
        ref = required_text(row.get('ref'), 'observation ref')
        if ref in ids or ref in refs:
            raise ValueError('Duplicate observation reference')
        ids.add(ref); provenance(row)
    def interval(row):
        validity = row.get('validity', {})
        if validity.get('timeline') != timeline['name']:
            raise ValueError('Validity timeline mismatch')
        a, b = tick(validity.get('start')), tick(validity.get('end'))
        if not lo <= a <= b <= hi:
            raise ValueError('Validity escapes replay interval')
    for row in value.get('objects', []):
        identity(row); interval(row)
        required_text(row.get('entity_path'), 'entity path')
        for lang in ['en', 'zh']:
            required_text(row.get('names', {}).get(lang), 'bilingual name ' + lang)
        aliases = row.get('aliases', [])
        if not isinstance(aliases, list) or any(not isinstance(a, str) or not a for a in aliases):
            raise ValueError('Invalid aliases')
        targets[row['ref']] = row
    for row in value.get('measurements', []):
        identity(row)
        if row.get('object_ref') not in targets:
            raise ValueError('Measurement target absent')
        required_text(row.get('units'), 'measurement units')
        previous = None
        for sample in row.get('samples', []):
            t = tick(sample.get('time'))
            if not lo <= t <= hi or previous is not None and t <= previous:
                raise ValueError('Invalid measurement clock ordering')
            previous = t
            finite_vector(sample.get('values'), 1)
    for row in value.get('events', []):
        identity(row); interval(row)
        for lang in ['en', 'zh']:
            required_text(row.get('names', {}).get(lang), 'event name ' + lang)
    for row in value.get('labels', []):
        identity(row); interval(row)
        if row.get('object_ref') not in targets:
            raise ValueError('Label target absent')
        anchor = row.get('anchor', {})
        if anchor.get('space') == 'image':
            required_text(anchor.get('camera_entity'), 'camera entity')
            finite_vector(anchor.get('uv'), 2)
            if any(v < 0 or v > 1 for v in anchor['uv']):
                raise ValueError('Image anchor requires normalized UV')
        elif anchor.get('space') == 'recording_root':
            finite_vector(anchor.get('xyz'), 3)
            required_text(anchor.get('frame'), 'anchor frame')
            if anchor.get('units') not in ['m', 'mm'] or anchor.get('calibration_ref') not in refs:
                raise ValueError('Metric anchor requires source calibration evidence')
        else:
            raise ValueError('Unsupported anchor space')
    if not targets:
        pending.append('No source-bound objects')
    if not value.get('labels'):
        pending.append('No reviewed presentation labels')
    canonical(value)  # reject nested NaN or non-JSON values
    return dict(binding=expected, reviewed_inputs_ready=not pending, blockers=pending,
                portable_query_compatible=False, portable_export_status='requires_existing_semantic_compiler_and_mobile_export',
                counts={k:len(value.get(k, [])) for k in ['objects','measurements','events','labels','evidence']})


def stage(input_path, source, replay_manifest, output):
    value = read(input_path); report = validate(value, source, replay_manifest)
    raw = canonical(value); revision = hashlib.sha256(raw).hexdigest()
    output = Path(output)
    if output.exists():
        raise ValueError('Refusing to replace immutable staging directory')
    output.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix='.semantic-', dir=output.parent))
    try:
        (staging/'input.json').write_bytes(raw)
        manifest = dict(format=FORMAT, input_sha256=revision, input_bytes=len(raw), **report)
        (staging/'manifest.json').write_bytes(canonical(manifest))
        os.rename(staging, output)
    finally:
        if staging.exists(): shutil.rmtree(staging)
    return manifest


def verify(output, source, replay_manifest):
    output = Path(output); manifest = read(output/'manifest.json'); value = read(output/'input.json')
    if manifest.get('format') != FORMAT or manifest.get('input_sha256') != digest(output/'input.json') or manifest.get('input_bytes') != (output/'input.json').stat().st_size:
        raise ValueError('Immutable input content differs')
    report = validate(value, source, replay_manifest)
    if any(manifest.get(k) != v for k, v in report.items()):
        raise ValueError('Staged qualification differs')
    return report



PANDA_ZH = {'Car':'汽车','Other Vehicle - Uncommon':'其他车辆（少见）','Towed Object':'牵引物','Cones':'交通锥','Pedestrian':'行人','Pickup Truck':'皮卡','Personal Mobility Device':'个人代步工具','Construction Signs':'施工标志','Other Vehicle - Construction Vehicle':'工程车辆','Signs':'标志','Motorcycle':'摩托车','Semi-truck':'半挂卡车'}


def panda_prepare(source, replay_manifest, bindings_path, output):
    """Compile publisher annotation evidence through existing trusted specialists.

    No new source entity IDs are invented. UUIDs remain inspectable evidence
    associated with the actual batched box entity; individual-instance highlight
    is explicitly not an available capability in the current portable reader.
    """
    from collections import defaultdict
    from assistant.semantic.bundle import prepare_semantics, SemanticStore, _ref, _text, _coverage
    from assistant.semantic.preparation_specialists import SpecialistRegistry
    from assistant.semantic.mobile import export_recording
    from assistant.semantic.package import VerifiedPackage
    source, replay_manifest, bindings_path, output = map(Path, (source,replay_manifest,bindings_path,output))
    package=VerifiedPackage(replay_manifest.parent)
    binding=digest(bindings_path);annotations=read(bindings_path)
    provenance=read(source.with_suffix('.provenance.json'))
    if provenance.get('rrd_sha256') != digest(source) or provenance.get('source_revision') != annotations.get('source_revision') or provenance.get('scene') != annotations.get('scene') or provenance.get('source_acquisition_sha256') != annotations.get('source_acquisition_sha256'):
        raise ValueError('Publisher annotations acquisition binding differs')
    timeline=next(t for t in package.timelines if t['name']=='timestamp')
    lo,hi=map(int,timeline['range'])
    source_times=[int(row['lidar_timestamp_ns']) for row in provenance.get('rows',[])]
    if not source_times:raise ValueError('Missing original ego/box sample clocks')
    label_start,label_end=str(max(lo,min(source_times))),str(min(hi,max(source_times)))
    if int(label_start)>int(label_end):raise ValueError('No source ego/box samples in replay interval')
    grouped=defaultdict(list)
    for row in annotations['bindings']:
        t=tick(row['timestamp_ns'])
        if lo<=t<=hi:grouped[row['source_uuid']].append(row)
    class PublisherPanda:
        name='panda_publisher_annotations'
        def prepare(self, context, artifact):
            box_ref=context.entity_refs.get('/world/boxes')
            if box_ref is None:raise ValueError('No actual box entity in replay')
            db=context.database;refs=[]
            for label in annotations['class_observation_counts']:
                if label not in PANDA_ZH:raise ValueError('Unreviewed translation for publisher class '+label)
                for name in (label,PANDA_ZH[label]):
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(box_ref,name))
                    db.execute('INSERT INTO search_index VALUES(?,?)',(box_ref,name))
            for uuid,rows in sorted(grouped.items()):
                rows.sort(key=lambda r:int(r['timestamp_ns']))
                ref=_ref('publisher_track',package.source_sha,package.store_id,uuid);refs.append(ref)
                # Split at missing source frame indices; no held/interpolated visibility.
                intervals=[];start=previous=rows[0]
                for row in rows[1:]:
                    if row['frame'] != previous['frame']+1:
                        intervals.append(dict(start=start['timestamp_ns'],end=previous['timestamp_ns']));start=row
                    previous=row
                intervals.append(dict(start=start['timestamp_ns'],end=previous['timestamp_ns']))
                properties=dict(kind='publisher_annotation',review='source_labels_preserved',entity_ref=box_ref,source_uuid=uuid,label=rows[0]['label'],chinese=PANDA_ZH[rows[0]['label']],timeline='timestamp',coordinate_space='recording_root',frame='world',units='m',intervals=intervals,observations=rows,source_bindings_sha256=binding,source_acquisition_sha256=annotations['source_acquisition_sha256'],converter_provenance_sha256=digest(source.with_suffix('.provenance.json')),individual_instance_highlight_available=False)
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(ref,'publisher_track_annotations',_text(dict(source_bindings_sha256=binding,source_uuid=uuid)),_text(properties)))
                kr=_ref('knowledge',package.source_sha,uuid)
                db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(kr,uuid,rows[0]['label']+' track '+uuid+'; publisher annotation presence intervals: '+str(intervals),PANDA_ZH[rows[0]['label']]+'轨迹 '+uuid,'https://github.com/scaleapi/pandaset-devkit','publisher_annotation_index'))
                db.execute('INSERT INTO relations VALUES(?,?,?,?)',(box_ref,'contains_publisher_track',ref,ref))
            _coverage(db,'publisher_track_annotations','available','Original cuboid class/UUID/positions and discontinuous frame-presence intervals; not inferred actions',refs)
            _coverage(db,'individual_instance_highlight','unavailable','Current portable target contract is entity-level; all publisher UUIDs share /world/boxes')
            _coverage(db,'traffic_action_classification','unavailable','No crossing, intent, collision or causality classifier has been run')
    registry=SpecialistRegistry((PublisherPanda(),),revision='pandaset-publisher-annotations/1')
    result=prepare_semantics(package.root,output,profile='generic',source_path=source,allow_preview=True,specialist_registry=registry,specialist_inputs={'panda_publisher_annotations':bindings_path})
    portable=output.with_name(output.name+'.local.json')
    mobile=export_recording(output,package.root,portable)
    with SemanticStore(output,package.root) as store:
        refs={r['path']:r['ref'] for r in store.db.execute('SELECT path,ref FROM objects')}
        checks={term:len(store.search(term)['matches']) for label in annotations['class_observation_counts'] for term in (label,PANDA_ZH[label])}
        track_refs=[r['ref'] for r in store.db.execute("SELECT ref FROM evidence WHERE kind='publisher_track_annotations'")]
        if len(track_refs)!=len(grouped) or not all(checks.values()):raise ValueError('Publisher search or inspection verification failed')
        for ref in track_refs:store.inspect(ref)
        labels=[dict(names={'en':'Publisher object annotations','zh':'发布者物体标注'},reference=refs['/world/boxes'],anchor={'space':'recording_root','frame':'world','target_entity':'/world/boxes'},validity={'timeline':'timestamp','start':label_start,'end':label_end},review='source_identity_verified',presentation_status='requires_instance_anchor_integration')]
    if '/world/ego' in refs:
        labels.insert(0,dict(names={'en':'Recording vehicle','zh':'采集车辆'},reference=refs['/world/ego'],anchor={'space':'recording_root','frame':'world','target_entity':'/world/ego','mode':'original_transform_origin'},validity={'timeline':'timestamp','start':label_start,'end':label_end},review='source_identity_verified',presentation_status='requires_runtime_anchor_binding'))
    receipt=dict(presentation_receipt_revision=2,presentation_clock_provenance='Ego and cuboids first/last original source samples; camera-only prefix excluded',source_sha256=package.source_sha,replay_manifest_sha256=package.identity,semantic_revision=digest(output/'manifest.json'),portable=mobile,source_bindings_sha256=binding,publisher_tracks=len(grouped),bilingual_class_search=checks,labels=labels,individual_instance_highlight_available=False,traffic_action_classification_available=False,actual_anatomy_available=False)
    output.with_name(output.name+'.verification.json').write_bytes(canonical(receipt))
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['stage','verify','panda'])
    parser.add_argument('--input', type=Path)
    parser.add_argument('--source-bindings', type=Path)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--replay-manifest', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.command == 'stage':
            if args.input is None: parser.error('stage requires --input')
            result = stage(args.input, args.source, args.replay_manifest, args.output)
        elif args.command == 'panda':
            if args.source_bindings is None: parser.error('panda requires --source-bindings')
            result = panda_prepare(args.source,args.replay_manifest,args.source_bindings,args.output)
        else: result = verify(args.output, args.source, args.replay_manifest)
        print(json.dumps(result, indent=2));return 0
    except (ValueError, OSError, KeyError, TypeError) as error:
        print(json.dumps(dict(ok=False, error=str(error))));return 2

if __name__ == '__main__':
    raise SystemExit(main())
