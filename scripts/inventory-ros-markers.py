#!/usr/bin/env python3
"""Inventory original ROS bags without conversion or production lifecycle code.

Counts are source-discovery evidence, not rendered lifecycle acceptance. Run with
rosbags, mcap and numpy in the configured external uv cache; original recordings stay read-only.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path


def marker_messages(source):
    if source.suffix == ".mcap":
        # Mixed-schema MCAPs may contain binary protobuf video schemas. Decode
        # only original ROS CDR marker channels, never unrelated schemas.
        import importlib.util
        from mcap.reader import make_reader
        spec = importlib.util.spec_from_file_location("marker_oracle", Path(__file__).with_name("verify-ros-replay.py"))
        oracle = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(oracle)
        with source.open("rb") as stream:
            for schema, channel, message in make_reader(stream, validate_crcs=True).iter_messages():
                if schema is None or not schema.name.endswith(("/Marker", "/MarkerArray")):
                    continue
                if channel.message_encoding != "cdr":
                    raise ValueError("MCAP marker channel is not ROS CDR: " + channel.message_encoding)
                reader = oracle.Cdr(message.data)
                count = reader.count() if schema.name.endswith("MarkerArray") else 1
                values = []
                for _ in range(count):
                    marker = oracle.marker(reader, schema.data.decode("utf-8"))
                    values.append(dict(action=marker['action'], kind=marker['kind'], lifetime_ns=marker['lifetime'],
                        header_time=marker['header']['stamp'], frame=marker['header']['frame'], namespace=marker['namespace'], id=marker['id']))
                reader.done()
                yield channel.topic, message.log_time, message.data, values
    else:
        from rosbags.highlevel import AnyReader
        from rosbags.typesys import Stores, get_typestore
        with AnyReader([source], default_typestore=get_typestore(Stores.ROS2_HUMBLE)) as reader:
            connections = [c for c in reader.connections if c.msgtype in
                           ("visualization_msgs/msg/Marker", "visualization_msgs/msg/MarkerArray")]
            if not connections:
                return
            for connection, timestamp, raw in reader.messages(connections=connections):
                message = reader.deserialize(raw, connection.msgtype)
                values = []
                for marker in message.markers if connection.msgtype.endswith("MarkerArray") else [message]:
                    values.append(dict(action=int(marker.action), kind=int(marker.type),
                        lifetime_ns=int(marker.lifetime.sec)*1_000_000_000+int(marker.lifetime.nanosec),
                        header_time=int(marker.header.stamp.sec)*1_000_000_000+int(marker.header.stamp.nanosec),
                        frame=marker.header.frame_id, namespace=marker.ns, id=int(marker.id)))
                yield connection.topic, timestamp, raw, values


def inventory(source):
    topics = {}
    examples = {"positive_lifetime": [], "deleteall": []}
    for topic, timestamp, raw, values in marker_messages(source):
        stats = topics.setdefault(topic, dict(messages=0, markers=0,
            actions=Counter(), types=Counter(), positive_lifetimes=Counter()))
        stats["messages"] += 1
        for index, marker in enumerate(values):
            stats["markers"] += 1
            stats["actions"][marker['action']] += 1
            stats["types"][marker['kind']] += 1
            lifetime = marker['lifetime_ns']
            if lifetime > 0:
                stats["positive_lifetimes"][lifetime] += 1
            for kind, selected in [("positive_lifetime", lifetime > 0), ("deleteall", marker['action'] == 3)]:
                if selected and len(examples[kind]) < 64:
                    examples[kind].append(dict(topic=topic, log_time=timestamp,
                        header_time=marker['header_time'], array_index=index, namespace=marker['namespace'], id=marker['id'],
                        action=marker['action'], lifetime_ns=lifetime, frame=marker['frame'],
                        original_message_sha256=hashlib.sha256(raw).hexdigest()))
    files = [source] if source.is_file() else sorted(p for p in source.rglob("*") if p.is_file())
    identities = []
    for path in files:
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        identities.append(dict(file=str(path), bytes=path.stat().st_size, sha256=digest))
    return dict(source=str(source.resolve()), files=identities, topics=topics,
        examples=examples, real_world_provenance_verified=False, lifecycle_acceptance=False,
        schema_fallback="ROS2 Humble standard definitions when the original recording omits definitions",
        limitation="Raw inventory only; establish provenance and independently verify expiry/DELETEALL effects before acceptance.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = inventory(args.source)
    args.output.write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps({"source": result["source"], "topics": result["topics"]}, indent=2))


if __name__ == "__main__":
    main()
