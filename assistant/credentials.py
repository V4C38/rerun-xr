"""Host-only provider credential loading. Never formats credential contents in errors."""
from __future__ import annotations

import os
from pathlib import Path
import stat

from assistant.errors import BrokerError

MAX_KEY_BYTES = 4096


def _key(value):
    if not isinstance(value, str):
        raise BrokerError('api_key_invalid')
    value = value.strip()
    if len(value) > MAX_KEY_BYTES or any(not 33 <= ord(character) <= 126 for character in value):
        raise BrokerError('api_key_invalid')
    return value


def load_api_key(environment=None, *, default_path=None):
    """An explicitly empty environment key or file override disables file fallback."""
    environment = os.environ if environment is None else environment
    if 'OPENAI_API_KEY' in environment:
        return _key(environment['OPENAI_API_KEY'])
    selected = environment.get('RERUN_XR_ASSISTANT_API_KEY_FILE')
    if selected == '':
        return ''
    path = Path(selected).expanduser() if selected is not None else (
        Path(default_path) if default_path is not None else
        Path.home() / '.config/rerun-xr/pico-assistant/openai-api-key')
    descriptor = None
    try:
        descriptor = os.open(path, os.O_RDONLY | getattr(os, 'O_NOFOLLOW', 0))
        identity = os.fstat(descriptor)
        if not stat.S_ISREG(identity.st_mode):
            raise BrokerError('api_key_file_invalid')
        if os.name == 'posix' and (identity.st_uid != os.getuid() or identity.st_mode & 0o077):
            raise BrokerError('api_key_file_not_private')
        if identity.st_size > MAX_KEY_BYTES:
            raise BrokerError('api_key_file_invalid')
        with os.fdopen(descriptor, 'rb') as source:
            descriptor = None
            raw = source.read(MAX_KEY_BYTES + 1)
        if len(raw) > MAX_KEY_BYTES:
            raise BrokerError('api_key_file_invalid')
        try:
            return _key(raw.decode('ascii'))
        except UnicodeError:
            raise BrokerError('api_key_file_invalid') from None
    except FileNotFoundError:
        return ''
    except OSError:
        raise BrokerError('api_key_file_unreadable') from None
    finally:
        if descriptor is not None:
            os.close(descriptor)
