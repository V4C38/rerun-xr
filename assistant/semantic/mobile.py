"""Export source-bound, queryable observations for the portable headset client.

This is a derived companion, kept outside the immutable semantic bundle to avoid
a manifest/hash cycle. Geometry and original payloads retain their provenance.
"""
from pathlib import Path
import os
import tempfile

from .bundle import SemanticStore, _decode
from .package import SemanticError, canonical, digest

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
