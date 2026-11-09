"""Immutable composition of trusted local collaborators, never request-supplied code."""
from __future__ import annotations

import re
import hashlib
from types import MappingProxyType

from .package import canonical


class TrustedRegistry:
    """Build at application startup; extension returns a new closed registry.

    Callers supply actual Python collaborators. This class does not discover
    packages, import dotted names, evaluate strings, or accept model registrations.
    """
    __slots__ = ("_entries", "revision")

    def __setattr__(self, name, value):
        raise AttributeError("Trusted registries are immutable; compose an extended registry at startup")

    def __init__(self, collaborators=(), *, revision):
        if not isinstance(revision, str) or not revision or len(revision.encode()) > 256:
            raise ValueError("Trusted registries require an explicit implementation/configuration revision")
        entries = {}
        for collaborator in collaborators:
            name = getattr(collaborator, "name", None)
            if not isinstance(name, str) or not re.fullmatch(r"[a-z][a-z0-9_]{0,63}", name):
                raise ValueError("Invalid trusted collaborator name")
            if name in entries:
                raise ValueError("Duplicate trusted collaborator: " + name)
            entries[name] = collaborator
            if len(entries) > 64:
                raise ValueError("Trusted registry exceeds 64 collaborators")
        object.__setattr__(self, "_entries", MappingProxyType(entries))
        object.__setattr__(self, "revision", revision)

    def get(self, name):
        return self._entries.get(name) if isinstance(name, str) else None

    def __iter__(self):
        return iter(self._entries.values())

    def extended(self, *collaborators, revision=None):
        if revision is None:
            raise ValueError("Trusted extensions require an explicit implementation/configuration revision")
        return type(self)((*self, *collaborators), revision=revision)

    def identity(self):
        return hashlib.sha256(canonical({"revision": self.revision,
                    "collaborators": [collaborator.name for collaborator in self]})).hexdigest()
