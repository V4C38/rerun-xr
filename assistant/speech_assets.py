"""Fixed, inventoried local speech assets. Never exposes arbitrary host paths."""
from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path, PurePosixPath
import re

from assistant.errors import BrokerError


class SpeechPack:
    MAX_CHUNK = 256 * 1024
    MAX_ASSET_BYTES = 1024 * 1024 * 1024
    MAX_PACK_BYTES = 2 * 1024 * 1024 * 1024

    @classmethod
    def inventory_bytes(cls, files):
        """Reject excessive inventories before opening any large model file."""
        total = 0
        for item in files:
            size = item.get('bytes') if isinstance(item, dict) else None
            if type(size) is not int or not 0 < size <= cls.MAX_ASSET_BYTES:
                raise ValueError('Invalid speech asset size')
            total += size
            if total > cls.MAX_PACK_BYTES:
                raise ValueError('Excessive speech inventory')
        return total

    def __init__(self, root):
        self.root = Path(root).resolve(strict=True)
        self.raw = (self.root / 'manifest.json').read_bytes()
        if len(self.raw) > 1024 * 1024:
            raise ValueError('Speech manifest exceeds limit')
        manifest = json.loads(self.raw)
        if not isinstance(manifest, dict) or manifest.get('format') != 'rerun-xr-speech-pack/1' or manifest.get('runtime_version') not in ('2.0.1', '1.13.8'):
            raise ValueError('Unsupported speech manifest')
        files = manifest.get('files')
        if not isinstance(files, list) or not 1 <= len(files) <= 1024:
            raise ValueError('Invalid speech inventory')
        self.inventory_bytes(files)
        self.files = {}
        for item in files:
            if not isinstance(item, dict):
                raise ValueError('Invalid speech inventory entry')
            relative, size, sha = item.get('path'), item.get('bytes'), item.get('sha256')
            if not isinstance(relative, str) or len(relative) > 512 or '\\' in relative or ':' in relative:
                raise ValueError('Unsafe speech asset')
            parts = relative.split('/')
            if any(part in ('', '.', '..') for part in parts) or PurePosixPath(relative).is_absolute():
                raise ValueError('Unsafe speech asset')
            if type(size) is not int or not 0 < size <= self.MAX_ASSET_BYTES or not isinstance(sha, str) or not re.fullmatch('[0-9a-f]{64}', sha):
                raise ValueError('Invalid speech asset identity')
            if relative in self.files:
                raise ValueError('Excessive or duplicate speech inventory')
            path = (self.root / relative).resolve(strict=True)
            if not path.is_relative_to(self.root) or not path.is_file() or path.stat().st_size != size:
                raise ValueError('Speech asset is outside pack or has wrong size')
            with path.open('rb') as source:
                actual = hashlib.file_digest(source, 'sha256').hexdigest()
            if actual != sha:
                raise ValueError('Speech asset integrity differs')
            self.files[relative] = (path, size)
        self.identity = hashlib.sha256(self.raw).hexdigest()

    def query(self, value):
        if not isinstance(value, dict):
            raise BrokerError('invalid_speech_request')
        if value.get('operation') == 'manifest' and set(value) == {'operation'}:
            return {'manifest_base64': base64.b64encode(self.raw).decode('ascii'), 'sha256': self.identity}
        if value.get('operation') != 'chunk' or set(value) != {'operation', 'path', 'offset', 'limit'}:
            raise BrokerError('invalid_speech_request')
        relative, offset, limit = value['path'], value['offset'], value['limit']
        if not isinstance(relative, str) or relative not in self.files:
            raise BrokerError('speech_asset_not_found', 404)
        path, total = self.files[relative]
        if type(offset) is not int or not 0 <= offset < total or type(limit) is not int or not 1 <= limit <= self.MAX_CHUNK:
            raise BrokerError('invalid_speech_range')
        try:
            if path.resolve(strict=True) != path or path.stat().st_size != total:
                raise OSError()
            with path.open('rb') as source:
                source.seek(offset)
                raw = source.read(min(limit, total - offset))
            if len(raw) != min(limit, total - offset):
                raise OSError()
        except OSError:
            raise BrokerError('speech_asset_unavailable', 503) from None
        return {'path': relative, 'offset': offset, 'total_bytes': total,
                'bytes_base64': base64.b64encode(raw).decode('ascii')}
