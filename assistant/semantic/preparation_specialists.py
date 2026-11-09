"""Trusted semantic preparation collaborators with lazy optional dependencies."""
from __future__ import annotations

from collections.abc import Mapping
from dataclasses import dataclass
from pathlib import Path
from types import MappingProxyType
from typing import Protocol

from .package import SemanticError, VerifiedPackage
from .registry import TrustedRegistry


@dataclass(frozen=True)
class PreparationContext:
    database: object
    package: VerifiedPackage
    profile: str
    pinned: bool
    entity_refs: Mapping[str, str]
    staging: Path

    def __post_init__(self):
        object.__setattr__(self, "entity_refs", MappingProxyType(dict(self.entity_refs)))


class PreparationSpecialist(Protocol):
    name: str

    def prepare(self, context: PreparationContext, artifact) -> None: ...


class SpecialistRegistry(TrustedRegistry):
    def __init__(self, collaborators=(), *, revision):
        super().__init__(collaborators, revision=revision)
        if any(not callable(getattr(specialist, "prepare", None)) for specialist in self):
            raise ValueError("Preparation specialists need a prepare collaborator")

    def prepare(self, context: PreparationContext, inputs):
        if not isinstance(inputs, Mapping) or any(self.get(name) is None for name in inputs):
            raise SemanticError("invalid_specialist_input", "Artifact input has no trusted registered specialist")
        for specialist in self:
            artifact = inputs.get(specialist.name)
            if artifact is not None:
                specialist.prepare(context, artifact)


@dataclass(frozen=True)
class UrdfSpecialist:
    name: str = "urdf"

    def prepare(self, context, artifact):
        from .specialists import import_urdf
        import_urdf(context.database, context.package, context.profile, context.pinned,
                    artifact, context.entity_refs)


@dataclass(frozen=True)
class MriAnatomySpecialist:
    name: str = "anatomy"

    def prepare(self, context, artifact):
        from .mri import import_anatomy
        import_anatomy(context.database, context.package, context.profile, context.pinned,
                       artifact, context.entity_refs, context.staging)


@dataclass(frozen=True)
class TrajectorySpecialist:
    name: str = "trajectories"

    def prepare(self, context, artifact):
        from .trajectories import import_trajectories
        import_trajectories(context.database, context.package, artifact,
                            context.entity_refs, context.staging)


_DEFAULT_SPECIALISTS = SpecialistRegistry((UrdfSpecialist(), MriAnatomySpecialist(), TrajectorySpecialist()),
                                         revision="production-specialists/1")


def default_specialists():
    return _DEFAULT_SPECIALISTS
