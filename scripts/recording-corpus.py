#!/usr/bin/env python3
"""Inventory an authentic DimOS SQLite recording without writing to the source.

Run through scripts/dev run. Binary copies and reports belong on the SSD.
This command never claims that a recording passes a rendering acceptance gate.
"""
import argparse
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import sqlite3


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def inventory(source):
    # immutable suppresses SQLite WAL/SHM creation, including on read-only sources.
    # Refuse an active WAL: immutable would otherwise silently omit recent rows.
    wal = Path(str(source) + "-wal")
    if wal.exists() and wal.stat().st_size:
        raise ValueError("Source has a nonempty WAL; supply a quiescent SQLite snapshot")
    before = sha256(source)
    with closing(sqlite3.connect(source.as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        streams = []
        for name, config in db.execute("SELECT name, config FROM _streams ORDER BY name"):
            quoted = '"' + name.replace('"', '""') + '"'
            count, first, last = db.execute(
                f"SELECT count(*), min(ts), max(ts) FROM {quoted}"
            ).fetchone()
            streams.append(dict(name=name, count=count, first_ts=first, last_ts=last,
                                config=json.loads(config)))
    if before != sha256(source):
        raise ValueError("Source changed during inventory")
    return dict(source=str(source), sha256=before, bytes=source.stat().st_size,
                streams=streams, acceptance="not_run")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    root = Path(os.environ["RERUN_XR_DATASETS"]).resolve()
    output = args.output.resolve()
    if not output.is_relative_to(root):
        parser.error("Reports must be written under RERUN_XR_DATASETS")
    report = inventory(args.source.resolve())
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
