#!/usr/bin/env python3
"""Export a trusted DimOS recording using ReplayStream and message.to_rerun().

Run through scripts/dev run with the adjacent DimOS virtualenv Python. A private
SQLite backup is used because DimOS opens WAL connections. The source is only
opened immutable/read-only. No sensors, commands, or calibration are fabricated.
"""
import argparse
from contextlib import closing
import heapq
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).parent))
from importlib import import_module
corpus = import_module("recording-corpus")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    source, output = args.source.resolve(), args.output.resolve()
    root = Path(os.environ["RERUN_XR_DATASETS"]).resolve()
    if not output.is_relative_to(root) or output.exists():
        parser.error("Supply a new output under RERUN_XR_DATASETS")
    report = corpus.inventory(source)
    output.parent.mkdir(parents=True, exist_ok=True)
    private = output.with_suffix(".replay.db")
    if private.exists():
        parser.error("Private replay copy already exists")
    with closing(sqlite3.connect(source.as_uri() + "?mode=ro&immutable=1", uri=True)) as a, closing(sqlite3.connect(private)) as b:
        a.backup(b)
    # Import here so inventory/argument checks need no optional DimOS dependencies.
    import rerun as rr
    import dimos
    from dimos.memory.store.sqlite import SqliteStore
    store = SqliteStore(path=str(private), must_exist=True)
    rr.init("rerun-xr-authentic-go2-export", spawn=False)
    rr.save(str(output))
    counts = {}
    try:
        streams = []
        for name in store.list_streams():
            # Bind the stream name; merge on recorded timestamps, not wall time.
            def rows(name=name):
                for ts, message in store.replay().stream(name).iterate_ts():
                    yield ts, name, message
            streams.append(rows())
        for ts, name, message in heapq.merge(*streams, key=lambda row: (row[0], row[1])):
            rr.set_time("recording", timestamp=ts)
            converted = message.to_rerun()
            if isinstance(converted, list):
                for path, archetype in converted:
                    rr.log(path, archetype)
            else:
                rr.log("/recorded/" + name, converted)
            counts[name] = counts.get(name, 0) + 1
        rr.get_global_data_recording().flush()
        rr.disconnect()
    finally:
        store.stop()
    if report["sha256"] != corpus.sha256(source):
        raise RuntimeError("Source changed during export")
    report.update(output=str(output), output_sha256=corpus.sha256(output),
                  exported_counts=counts, rerun_sdk=rr.__version__,
                  conversion="DimOS ReplayStream.iterate_ts -> message.to_rerun -> rr.log",
                  derived_streams=[], calibration="none supplied by source registry",
                  missing_for_go2_demo=["recorded cmd_vel", "map", "costmap"],
                  license="DimOS repository Apache-2.0; recording-specific grant unverified")
    report["dimos_commit"] = subprocess.check_output(
        ["git", "-C", str(Path(dimos.__file__).resolve().parents[1]), "rev-parse", "HEAD"],
        text=True).strip()
    output.with_suffix(".provenance.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(counts))


if __name__ == "__main__":
    main()
