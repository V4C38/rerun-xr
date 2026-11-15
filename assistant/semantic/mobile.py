"""Export source-bound, queryable observations for the portable headset client.

This is a derived companion, kept outside the immutable semantic bundle to avoid
a manifest/hash cycle. Geometry and original payloads retain their provenance.
"""
from pathlib import Path
import hashlib
import copy
import json
import os
import tempfile

from .bundle import SemanticStore, _decode
from .package import SemanticError, VerifiedPackage, canonical, digest

MAX_BYTES = 16 * 1024 * 1024


def recording_document(bundle, package, *, recording_id=None):
    with SemanticStore(bundle, package) as store:
        binding = store._binding()
        recording_id = recording_id or 'rec-' + binding['replay_manifest_sha256'][:32]
        catalog = store.catalog()
        regions = store.anatomy_regions()['regions']
        references = {row[0] for table in ('objects', 'evidence') for row in store.db.execute('SELECT ref FROM ' + table)}
        references.update(row['ref'] for row in regions)
        inspect = {reference: store.inspect(reference) for reference in sorted(references)}
        knowledge = [dict(row) for row in store.db.execute('SELECT * FROM knowledge ORDER BY ref')]
        for row in knowledge:
            inspect[row['ref']] = {'ok': True, 'knowledge': row}
        measurements = {}
        for meta in store.measurement_streams()['streams']:
            timeline = next(row for row in store.manifest['timelines'] if row['name'] == meta['timeline'])
            rows = []
            for row in store.db.execute('SELECT t,row_id,payload FROM measurements WHERE stream=? ORDER BY t,row_id', (meta['ref'],)):
                rows.append({'time': None if row['t'] == -(1 << 63) else str(row['t']),
                    'static': row['t'] == -(1 << 63), 'row_id': row['row_id'],
                    'values': _decode(row['payload'], meta['encoding']),
                    'original_payload_hex': bytes(row['payload']).hex()})
            measurements[meta['ref']] = {'metadata': {**meta, 'time_type': timeline['time_type']}, 'rows': rows}
        surfaces = {}
        for region in regions:
            if region['properties'].get('surface_asset'):
                surfaces[region['ref']] = store.region_geometry(region['ref'])
        trajectories = {}
        if store.db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='trajectories'").fetchone():
            for row in store.db.execute('SELECT entity_ref FROM trajectories ORDER BY entity_ref'):
                trajectories[row['entity_ref']] = store.trajectory(row['entity_ref'])
        return {'format': 'rerun-xr-local-recording/1', 'recording_id': recording_id,
            'binding': binding, 'semantic_revision': store.identity,
            'catalog': catalog, 'coverage': store.coverage(), 'inspect': inspect,
            'aliases': [dict(row) for row in store.db.execute('SELECT a.ref,a.text FROM aliases a JOIN objects o ON a.ref=o.ref ORDER BY o.entity_idx,a.text')],
            'search_text': [dict(row) for row in store.db.execute('SELECT ref,text FROM search_index ORDER BY rowid')],
            'knowledge': knowledge, 'regions': regions, 'streams': catalog['streams'],
            'measurements': measurements, 'region_geometry': surfaces, 'trajectories': trajectories,
            'provenance': {'method': 'Verified immutable semantic companion; original component payloads and qualified pose/surface artifacts',
                'query_revision': 'portable-query/1', 'analysis_revision': 'portable-analysis/1',
                'source_rerun_required_on_headset': False, 'sqlite_required_on_headset': False}}


def export_recording(bundle, package, output, *, recording_id=None, replace=False):
    document = recording_document(bundle, package, recording_id=recording_id)
    return _write_recording(document, output, replace=replace)


def _write_recording(document, output, *, replace=False):
    raw = canonical(document)
    if len(raw) > MAX_BYTES:
        raise SemanticError('size_limit', 'Portable knowledge exceeds 16 MiB; partition the companion before installation')
    output = Path(output)
    if output.exists():
        if output.read_bytes() == raw:
            return {'recording_id': document['recording_id'], 'binding': document['binding'],
                'semantic_revision': document['semantic_revision'], 'sha256': digest(output), 'bytes': len(raw)}
        if not replace:
            raise SemanticError('output_exists', 'Refusing to replace another portable companion')
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(prefix='.portable-', dir=output.parent, delete=False) as stream:
        pending = Path(stream.name)
        stream.write(raw)
        stream.flush()
        os.fsync(stream.fileno())
    try:
        os.replace(pending, output)
    finally:
        pending.unlink(missing_ok=True)
    return {'recording_id': document['recording_id'], 'binding': document['binding'],
        'semantic_revision': document['semantic_revision'], 'sha256': digest(output), 'bytes': len(raw)}


def export_snapshot_derivative(snapshot, old_package, new_package, output, *,
                               expected_snapshot_sha256, replace=False):
    """Rebind retained portable facts after a presentation-only replay correction.

    This does not reconstruct a semantic database or repeat source analysis. The
    caller must supply the independently pinned hash of the retained snapshot.
    Both immutable replay packages are verified before any output is published.
    """
    document, snapshot_sha = _read_snapshot(snapshot, expected_snapshot_sha256)
    old, new = VerifiedPackage(old_package), VerifiedPackage(new_package)
    old_binding = dict(source_sha256=old.source_sha, replay_manifest_sha256=old.identity, store_id=old.store_id)
    new_binding = dict(source_sha256=new.source_sha, replay_manifest_sha256=new.identity, store_id=new.store_id)
    if document.get('binding') != old_binding:
        raise SemanticError('source_mismatch', 'Portable snapshot does not bind the retained replay')
    previous_revision = document.get('semantic_revision')
    if (not isinstance(previous_revision, str) or len(previous_revision) != 64
            or any(c not in '0123456789abcdef' for c in previous_revision)):
        raise SemanticError('invalid_snapshot', 'Portable snapshot has no valid semantic revision')
    if (old.source_sha != new.source_sha or old.store_id != new.store_id
            or _semantic_inventory(old) != _semantic_inventory(new)):
        raise SemanticError('source_mismatch', 'Replay derivation changes source, store or semantic inventory')
    _validate_snapshot_catalog(document, old, old_binding, previous_revision)
    def transform(value, *, facts=False):
        # Only known query response envelopes carry mutable replay identity.
        # Source evidence properties with identically named keys remain facts.
        result = copy.deepcopy(value)
        envelopes = [result, result.get('catalog', {})]
        for field in ('inspect', 'region_geometry', 'trajectories'):
            envelopes.extend(result.get(field, {}).values())
        for envelope in envelopes:
            if 'binding' in envelope:
                if envelope['binding'] != old_binding:
                    raise SemanticError('source_mismatch', 'Stale portable query response binding')
                envelope['binding'] = {'retained_binding': True} if facts else new_binding
            if 'semantic_revision' in envelope:
                if envelope['semantic_revision'] != previous_revision:
                    raise SemanticError('source_mismatch', 'Stale portable query response revision')
                envelope['semantic_revision'] = 'retained_revision' if facts else revision
        return result
    facts = {key: value for key, value in document.items()
             if key not in ('recording_id', 'provenance')}
    facts_sha = hashlib.sha256(canonical(transform(facts, facts=True))).hexdigest()
    descriptor = dict(format='rerun-xr-portable-snapshot-derivation/1',
                      snapshot_sha256=snapshot_sha, previous_semantic_revision=previous_revision,
                      replay_manifest_sha256=new.identity, facts_sha256=facts_sha)
    revision = hashlib.sha256(canonical(descriptor)).hexdigest()
    derived = transform(document)
    derived['recording_id'] = 'rec-' + new.identity[:32]
    derived['provenance'] = dict(method='Retained portable snapshot with replay-binding derivation; no SQLite reconstruction or new source analysis',
                                 derivation=descriptor,
                                 retained_snapshot_provenance=document.get('provenance'),
                                 source_rerun_required_on_headset=False, sqlite_required_on_headset=False)
    receipt = _write_recording(derived, output, replace=replace)
    receipt['derivation'] = descriptor
    return receipt


def _read_snapshot(snapshot, expected_snapshot_sha256):
    snapshot = Path(snapshot)
    if snapshot.is_symlink() or not snapshot.is_file() or snapshot.stat().st_size > MAX_BYTES:
        raise SemanticError('invalid_snapshot', 'Portable snapshot is absent, linked or oversized')
    raw = snapshot.read_bytes()
    snapshot_sha = hashlib.sha256(raw).hexdigest()
    if snapshot_sha != expected_snapshot_sha256:
        raise SemanticError('snapshot_integrity', 'Portable snapshot differs from its pinned SHA256')
    def unique(items):
        result = {}
        for key, value in items:
            if key in result:
                raise SemanticError('invalid_snapshot', 'Duplicate portable snapshot member')
            result[key] = value
        return result
    try:
        document = json.loads(raw, object_pairs_hook=unique,
                              parse_constant=lambda value: (_ for _ in ()).throw(ValueError(value)))
    except (ValueError, UnicodeError) as exc:
        raise SemanticError('invalid_snapshot', 'Invalid portable snapshot JSON') from exc
    if not isinstance(document, dict) or document.get('format') != 'rerun-xr-local-recording/1':
        raise SemanticError('invalid_snapshot', 'Unsupported portable snapshot format')
    return document, snapshot_sha


def _semantic_inventory(package):
    timelines = [{key: row[key] for key in ('name', 'time_type', 'range')}
                 for row in package.timelines]
    # File addresses change during recheckpointing; source query identities do not.
    queries = {path: package.json_path(path) for path in sorted(package.paths)
               if path.startswith('queries/') and path.endswith('.json')}
    def logical(value):
        if isinstance(value, dict):
            return {key: logical(item) for key, item in value.items() if key != 'directory_file'}
        if isinstance(value, list):
            return [logical(item) for item in value]
        return value
    return canonical([package.entities, timelines, logical(queries)])


def _validate_snapshot_catalog(document, old, old_binding, previous_revision):
    catalog = document.get('catalog', {})
    expected_timelines = [{key: row[key] for key in ('name', 'time_type', 'range')} for row in old.timelines]
    if (catalog.get('binding') != old_binding or catalog.get('semantic_revision') != previous_revision
            or catalog.get('timelines') != expected_timelines
            or {row['entity_idx']: row['path'] for row in catalog.get('entities', [])} != old.entities):
        raise SemanticError('source_mismatch', 'Portable catalog differs from retained replay inventory')


def pinned_recording_document(row, builds, package):
    """Admit one explicitly pinned portable source, or the existing SQLite export.

    Recipe admission and derivation live here so packaging and integration use
    identical integrity rules. Snapshot paths are relative to the build root.
    """
    builds = Path(builds)
    def location(value):
        path = Path(value)
        return path if path.is_absolute() else builds / path
    retained = row.get('portable_snapshot')
    derivative = row.get('portable_snapshot_derivative')
    if retained is not None and derivative is not None:
        raise SemanticError('invalid_snapshot', 'Recipe specifies two portable source modes')
    if derivative is not None:
        output = location(derivative['artifact'])
        receipt = export_snapshot_derivative(location(derivative['snapshot']),
                    location(derivative['old_package']), package, output,
                    expected_snapshot_sha256=derivative['expected_snapshot_sha256'])
        document, _ = _read_snapshot(output, row['sha256'])
        if receipt['semantic_revision'] != row['semantic_revision'] or receipt['bytes'] != row['bytes']:
            raise SemanticError('snapshot_integrity', 'Derived portable receipt differs from recipe')
        return document
    if retained is not None:
        document, _ = _read_snapshot(location(retained['path']), row['sha256'])
        if location(retained['path']).stat().st_size != row['bytes'] or document.get('semantic_revision') != row['semantic_revision']:
            raise SemanticError('snapshot_integrity', 'Retained portable receipt differs from recipe')
        verified = VerifiedPackage(package)
        binding = dict(source_sha256=verified.source_sha, replay_manifest_sha256=verified.identity,
                       store_id=verified.store_id)
        if document.get('binding') != binding:
            raise SemanticError('source_mismatch', 'Retained portable snapshot has a stale replay binding')
        _validate_snapshot_catalog(document, verified, binding, document['semantic_revision'])
        return document
    return recording_document(location(row['semantic_bundle']), package,
                              recording_id=row.get('recording_id'))


def export_pinned_recording(row, builds, package, output, *, replace=False):
    """Publish an admitted recipe document with the standard atomic export receipt."""
    return _write_recording(pinned_recording_document(row, builds, package), output,
                            replace=replace)
