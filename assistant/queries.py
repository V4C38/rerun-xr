"""Explicitly registered recording queries; model inference does not grant source access."""
from __future__ import annotations

from pathlib import Path
import re
import threading

from assistant.errors import BrokerError


class RecordingQueries:
    def __init__(self, *, analysis_registry=None):
        from assistant.semantic.analysis import AnalysisRegistry, default_operators
        self._analysis_registry = default_operators() if analysis_registry is None else analysis_registry
        if not isinstance(self._analysis_registry, AnalysisRegistry):
            raise TypeError('Expected a trusted analysis operator registry')
        self._recordings = {}
        self._lock = threading.Lock()

    def register(self, recording_id, bundle, package, *, allow_existing=False):
        if not re.fullmatch(r'[a-zA-Z0-9_-]{1,64}', recording_id):
            raise ValueError('Invalid recording registration')
        from assistant.semantic.bundle import SemanticStore
        with SemanticStore(bundle, package, analysis_registry=self._analysis_registry) as store:
            store.catalog()
            new_binding, new_revision = store._binding(), store.identity
        paths = (Path(bundle).resolve(), Path(package).resolve())
        with self._lock:
            existing = self._recordings.get(recording_id)
            if existing is not None and (not allow_existing or existing != paths):
                if not allow_existing:
                    raise ValueError('Recording registration cannot replace another source')
                with SemanticStore(*existing, analysis_registry=self._analysis_registry) as prior:
                    if prior._binding() != new_binding or prior.identity != new_revision:
                        raise ValueError('Recording registration cannot replace another source')
            self._recordings[recording_id] = paths

    def query(self, value):
        from assistant.semantic.bundle import SemanticStore
        from assistant.semantic.package import SemanticError
        if not isinstance(value, dict) or set(value) - {'context', 'recording_id', 'operation', 'arguments'}:
            raise BrokerError('invalid_query')
        context = value.get('context')
        if not isinstance(context, dict):
            raise BrokerError('missing_context')
        for key in ('source_generation', 'intent_revision', 'turn_id', 'focus_revision'):
            if type(context.get(key)) is not int or not 0 <= context[key] < 2**63:
                raise BrokerError('invalid_context')
        operation, arguments = value.get('operation'), value.get('arguments', {})
        if not isinstance(operation, str) or not isinstance(arguments, dict):
            raise BrokerError('invalid_arguments')
        if operation == 'recordings':
            if arguments:
                raise BrokerError('invalid_arguments')
            with self._lock:
                identities = sorted(self._recordings)
            return {'context': context, 'result': {'recordings': identities}}
        recording_id = value.get('recording_id')
        if not isinstance(recording_id, str):
            raise BrokerError('invalid_recording_id')
        with self._lock:
            registered = self._recordings.get(recording_id)
        if operation == 'preparation_status':
            if arguments:
                raise BrokerError('invalid_arguments')
            if registered is None:
                return {'context': context, 'result': {
                    'status': 'preparation_required', 'code': 'semantic_preparation_required',
                    'recording_id': recording_id,
                    'action': 'Prepare this recording with rerun-xr-prepare export and configure the semantic job worker. Direct-open source playback does not create a semantic package.'}}
            try:
                with SemanticStore(*registered, analysis_registry=self._analysis_registry) as store:
                    return {'context': context, 'result': {'status': 'available',
                        'semantic_status': store.manifest['semantic_status'], 'binding': store._binding(),
                        'semantic_revision': store.identity}}
            except SemanticError as error:
                raise BrokerError(error.code) from None
        if registered is None:
            raise BrokerError('recording_not_registered', 404)
        parameters = {
            'catalog': set(), 'coverage': set(), 'search': {'query', 'limit'},
            'inspect': {'ref'}, 'measurement_streams': set(),
            'query_measurements': {'stream_ref', 'start', 'end', 'limit', 'cursor'},
            'analyze': {'spec'},
            'anatomy_regions': set(), 'region_geometry': {'ref'},
            'trajectory': {'entity_ref', 'start', 'end', 'maximum_gap_ticks'},
        }
        if operation not in parameters or set(arguments) - parameters[operation]:
            raise BrokerError('unsupported_operation')
        try:
            with SemanticStore(*registered, analysis_registry=self._analysis_registry) as store:
                result = getattr(store, operation)(**arguments)
                result['binding'] = {key: store.manifest[key] for key in
                                     ('source_sha256', 'replay_manifest_sha256', 'store_id')}
                result['semantic_revision'] = store.identity
        except SemanticError as error:
            raise BrokerError(getattr(error, 'code', 'semantic_query_failed')) from None
        except TypeError:
            raise BrokerError('invalid_arguments') from None
        return {'context': context, 'result': result}
