#!/usr/bin/env python3
"""Independent struct/hashlib contract: absent vs empty count-prefixed f64 tensors."""
import hashlib
import json
import struct
from pathlib import Path


def main():
    def encode(value):
        return json.dumps(value, sort_keys=True, separators=(",", ":")).encode()

    payloads = [struct.pack("<II", 0, 0), struct.pack("<II", 0, 1),
                struct.pack("<IIQQ", 2, 1, 0x8000000000000000, 0x7ff8000000000042)]
    keys = [(-2, 7), (-1, 8), (0, (1 << 127) + 9)]
    records = bytearray()
    offset = 0
    for (time, row), payload in zip(keys, payloads):
        records += struct.pack("<q", time) + row.to_bytes(16, "little") + struct.pack("<IIQ", 0, len(payload), offset)
        offset += len(payload)
    index = struct.pack("<4sHHIIQQ", b"RXPK", 1, 6, 32, 40, 3, 0) + records
    key = lambda item: {"time": str(item[0]), "row_id": f"{item[1]:032x}"}
    directory = encode({"timeline_id": "frame", "entity_idx": 42, "component": "BarChart:abscissa", "encoding": "f64_tensor", "row_count": 3,
                        "pages": [{"file_id": 1, "first": key(keys[0]), "last": key(keys[-1]), "count": 3}]})
    files = [{"id": i, "path": f"components/00000000/{name}", "length": len(body), "sha256": hashlib.sha256(body).hexdigest(), "hex": body.hex()}
             for i, (name, body) in enumerate([("rows-000000.pack", b"".join(payloads)), ("rows-000000.idx", index), ("directory.json", directory)])]
    base = json.loads(json.loads(Path("tests/fixtures/component-rows.json").read_text())["manifest_json"])
    base.update(files=[{k: v for k, v in file.items() if k != "hex"} for file in files], report_file=2,
                required_features=["component_rows_v1", "bar_rows_v1"])
    manifest = encode(base)
    fixture = {"generator": "Independent Python struct/hashlib; exact IEEE bits, source RowIds and tensor presence", "manifest_json": manifest.decode(),
               "manifest_sha256": hashlib.sha256(manifest).hexdigest(), "directory_file": 2, "files": files,
               "malformed_rows": ["00000000", "0000000002000000", "01000000000000000000000000000000", "000000000100000000"]}
    Path("tests/fixtures/tensor-vector-rows.json").write_text(json.dumps(fixture, indent=2) + "\n")


if __name__ == "__main__":
    main()
