"""Trusted analyses over original typed observations, never model-generated code."""
from __future__ import annotations

import math
from dataclasses import dataclass
from types import MappingProxyType
from typing import Callable

from .package import SemanticError, integer
from .registry import TrustedRegistry


@dataclass(frozen=True)
class AnalysisOperator:
    name: str
    arguments: frozenset[str]
    handler: Callable
    revision: str = "1"

    def __post_init__(self):
        arguments = frozenset(self.arguments)
        if (len(arguments) > 32 or any(not isinstance(name, str) or not name or len(name) > 64 for name in arguments)
                or "operation" in arguments or not callable(self.handler)
                or not isinstance(self.revision, str) or not self.revision or len(self.revision.encode()) > 256):
            raise ValueError("Invalid trusted analysis operator contract")
        object.__setattr__(self, "arguments", arguments)


class AnalysisRegistry(TrustedRegistry):
    def __init__(self, collaborators=(), *, revision):
        super().__init__(collaborators, revision=revision)
        if any(not isinstance(operator, AnalysisOperator) for operator in self):
            raise ValueError("Analysis registrations require trusted operator collaborators")

    def execute(self, store, spec):
        if not isinstance(spec, dict):
            raise SemanticError("invalid_analysis", "Expected analysis object")
        operator = self.get(spec.get("operation"))
        if operator is None:
            raise SemanticError("analysis_unavailable", "Unsupported trusted analysis operation")
        if set(spec) - {"operation", *operator.arguments}:
            raise SemanticError("invalid_analysis", "Unknown analysis argument")
        result = operator.handler(store, MappingProxyType(dict(spec)))
        if not isinstance(result, dict) or result.get("binding") != store._binding():
            raise SemanticError("analysis_binding_mismatch", "Analysis operator returned no matching source evidence binding")
        return {**result, "operator": {"name": operator.name, "revision": operator.revision,
                                      "registry_revision": self.revision}}


def execute(store, spec, registry=None):
    operators = default_operators() if registry is None else registry
    if not isinstance(operators, AnalysisRegistry):
        raise TypeError("Expected a trusted analysis operator registry")
    return operators.execute(store, spec)


def _scalar_context(store, spec):
    stream, rows = observations(store, spec.get("stream_ref"), spec)
    finite = [r for r in rows if math.isfinite(r["value"])]
    base = {"ok": True, "binding": store._binding(), "operation": spec["operation"],
            "timeline": stream["timeline"], "time_type": stream["time_type"],
            "evidence_refs": [spec["stream_ref"]], "source_rows": len(rows),
            "nonfinite_rows": len(rows) - len(finite),
            "method": "Original scalar component rows; no interpolation or resampling"}
    return base, rows, finite


def scalar_statistics(store, spec):
    base, rows, finite = _scalar_context(store, spec)
    values = [r["value"] for r in finite]
    return {**base, "count": len(values), "minimum": min(values) if values else None,
            "maximum": max(values) if values else None,
            "mean": math.fsum(v / len(values) for v in values) if values else None,
            "first_time": finite[0]["time"] if finite else None,
            "last_time": finite[-1]["time"] if finite else None,
            "nonfinite_policy": "Excluded and counted; source payload bits remain inspectable"}


def threshold_intervals(store, spec):
    base, rows, finite = _scalar_context(store, spec)
    threshold = spec.get("threshold")
    if isinstance(threshold, bool) or not isinstance(threshold, (int, float)):
        raise SemanticError("invalid_analysis", "Threshold must be a finite number")
    try:
        threshold = float(threshold)
    except (ValueError, OverflowError) as error:
        raise SemanticError("invalid_analysis", "Threshold exceeds finite numerical bounds") from error
    if not math.isfinite(threshold):
        raise SemanticError("invalid_analysis", "Threshold must be a finite number")
    comparison = spec.get("comparison", "lt")
    comparisons = {"lt": lambda v: v < threshold, "le": lambda v: v <= threshold,
                   "gt": lambda v: v > threshold, "ge": lambda v: v >= threshold}
    if not isinstance(comparison, str) or comparison not in comparisons:
        raise SemanticError("invalid_analysis", "Unknown threshold comparison")
    duration = integer(spec.get("minimum_duration_ticks", "0"), minimum=0)
    gap = integer(spec.get("maximum_gap_ticks"), minimum=1)
    intervals, run = [], []
    def finish():
        if run and int(run[-1]["time"]) - int(run[0]["time"]) >= duration:
            intervals.append({"start": run[0]["time"], "end": run[-1]["time"],
                              "first_row_id": run[0]["row_id"], "last_row_id": run[-1]["row_id"],
                              "matching_samples": len(run)})
        run.clear()
    for row in rows:
        if row["static"]:
            raise SemanticError("analysis_unavailable", "Static scalar observations do not define event duration")
        if run and int(row["time"]) - int(run[-1]["time"]) > gap:
            finish()
        if math.isfinite(row["value"]) and comparisons[comparison](row["value"]):
            run.append(row)
        else:
            finish()
    finish()
    return {**base, "comparison": comparison, "threshold": threshold, "intervals": intervals,
            "meaning": "Matching sampled observations only; not proof of a cause or continuous state between samples"}


def observations(store, ref, spec):
    if not isinstance(ref, str):
        raise SemanticError("invalid_analysis", "Missing scalar stream reference")
    cursor, rows = None, []
    while True:
        page = store.query_measurements(ref, spec.get("start"), spec.get("end"), limit=1024, cursor=cursor)
        if page["encoding"] not in ("f64", "f32"):
            raise SemanticError("analysis_unavailable", "Analysis requires original float scalar observations")
        for row in page["rows"]:
            if len(row["values"]) != 1:
                raise SemanticError("analysis_unavailable", "Analysis requires one value per source row; clear/empty/multi-instance rows need an explicit reducer")
            value = row["values"][0]
            if isinstance(value, dict):
                value = float("nan")
            rows.append({"time": row["time"], "static": row["static"], "row_id": row["row_id"], "value": value})
            if len(rows) > 100_000:
                raise SemanticError("size_limit", "Analysis exceeds 100,000 observations; narrow the requested interval")
        cursor = page["next_cursor"]
        if cursor is None:
            return page, rows


def trajectory(store, spec):
    xmeta, xs = observations(store, spec.get("x_stream_ref"), spec)
    ymeta, ys = observations(store, spec.get("y_stream_ref"), spec)
    if xmeta["timeline"] != ymeta["timeline"]:
        raise SemanticError("analysis_unavailable", "Trajectory axes use different clocks")
    if any(r["static"] for r in xs + ys):
        raise SemanticError("analysis_unavailable", "Static samples are not a trajectory")
    gap = integer(spec.get("maximum_gap_ticks"), minimum=1)
    def unique(rows):
        result = {}
        # Greatest original RowID at a duplicate clock wins, as declared here.
        for r in rows:
            result[r["time"]] = r
        return result
    xx, yy = unique(xs), unique(ys)
    vertices, previous = [], None
    for t in sorted(xx.keys() & yy.keys(), key=int):
        x, y = xx[t], yy[t]
        if not math.isfinite(x["value"]) or not math.isfinite(y["value"]):
            previous = None
            continue
        if len(vertices) >= 10000:
            raise SemanticError("size_limit", "Trajectory exceeds 10,000 vertices; narrow the interval")
        vertices.append({"time": t, "xy": [x["value"], y["value"]],
                         "source_row_ids": [x["row_id"], y["row_id"]],
                         "break_before": previous is None or int(t) - previous > gap})
        previous = int(t)
    return {"ok": True, "binding": store._binding(), "operation": "trajectory_xy",
            "timeline": xmeta["timeline"], "time_type": xmeta["time_type"],
            "coordinate_space": "source_scalar_axes", "world_frame_available": False,
            "units": "unresolved", "vertices": vertices,
            "evidence_refs": [spec["x_stream_ref"], spec["y_stream_ref"]],
            "unpaired_x_samples": len(xx.keys() - yy.keys()),
            "unpaired_y_samples": len(yy.keys() - xx.keys()),
            "method": "Exact-time join; greatest original RowID per axis; no interpolation; breaks at explicit maximum gaps"}


_DEFAULT_OPERATORS = AnalysisRegistry((
    AnalysisOperator("scalar_statistics", frozenset({"stream_ref", "start", "end"}), scalar_statistics),
    AnalysisOperator("threshold_intervals", frozenset({"stream_ref", "start", "end", "comparison", "threshold",
                      "minimum_duration_ticks", "maximum_gap_ticks"}), threshold_intervals),
    AnalysisOperator("trajectory_xy", frozenset({"x_stream_ref", "y_stream_ref", "start", "end", "maximum_gap_ticks"}), trajectory),
), revision="production-analysis/1")


def default_operators():
    return _DEFAULT_OPERATORS
