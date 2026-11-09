"""Prepare/query semantic companions without provider credentials."""
import argparse
import json
import sys

from .bundle import SemanticError, SemanticStore, prepare_semantics


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    prepare = sub.add_parser("prepare")
    prepare.add_argument("--package", required=True)
    prepare.add_argument("--output", required=True)
    prepare.add_argument("--profile", default="auto", choices=("auto", "generic", "go2", "arkit", "urdf", "mri"))
    prepare.add_argument("--source")
    prepare.add_argument("--urdf")
    prepare.add_argument("--anatomy", help="Source-bound actual MRI anatomy.json from the scientific worker")
    prepare.add_argument("--trajectory", action="append", default=[], help="Trusted native original-frame trajectory artifact")
    prepare.add_argument("--allow-preview", action="store_true")
    mobile = sub.add_parser("mobile", help="Export a verified portable recording knowledge companion")
    mobile.add_argument("--bundle", required=True)
    mobile.add_argument("--package", required=True)
    mobile.add_argument("--output", required=True)
    convert = sub.add_parser("mri-input")
    convert.add_argument("--package", required=True)
    convert.add_argument("--output", required=True)
    infer = sub.add_parser("mri-infer")
    infer.add_argument("--input", required=True)
    infer.add_argument("--synthseg", required=True)
    infer.add_argument("--threads", type=int, default=2)
    for name in ("mri-surfaces", "mri-review"):
        specialist = sub.add_parser(name)
        specialist.add_argument("--input", required=True)
    for name in ("catalog", "search", "inspect", "measurements", "analyze"):
        command = sub.add_parser(name)
        command.add_argument("--bundle", required=True)
        command.add_argument("--package", required=True)
        if name == "search":
            command.add_argument("query")
        elif name == "inspect":
            command.add_argument("ref")
        elif name == "measurements":
            command.add_argument("stream_ref")
            command.add_argument("--start")
            command.add_argument("--end")
            command.add_argument("--limit", type=int, default=256)
        elif name == "analyze":
            command.add_argument("--spec", required=True, help="JSON trusted analysis specification")
    args = parser.parse_args()
    try:
        if args.command == "prepare":
            result = prepare_semantics(args.package, args.output, args.profile, args.source,
                                       allow_preview=args.allow_preview, urdf_path=args.urdf, anatomy_path=args.anatomy, trajectory_paths=args.trajectory)
        elif args.command == "mobile":
            from .mobile import export_recording
            result = export_recording(args.bundle, args.package, args.output)
        elif args.command.startswith("mri-"):
            from .mri import export_mri_nifti, run_synthseg_v1, export_region_surfaces, render_review_slices
            if args.command == "mri-input":
                result = export_mri_nifti(args.package, args.output)
            elif args.command == "mri-infer":
                result = run_synthseg_v1(args.input, args.synthseg, threads=args.threads)
            elif args.command == "mri-surfaces":
                result = export_region_surfaces(args.input)
            else:
                result = {"review_image": str(render_review_slices(args.input))}
        else:
            with SemanticStore(args.bundle, args.package) as store:
                if args.command == "catalog":
                    result = store.catalog()
                elif args.command == "search":
                    result = store.search(args.query)
                elif args.command == "inspect":
                    result = store.inspect(args.ref)
                elif args.command == "measurements":
                    result = store.query_measurements(args.stream_ref, args.start, args.end, args.limit)
                else:
                    from .package import parse_json
                    result = store.analyze(parse_json(args.spec.encode()))
        print(json.dumps(result, ensure_ascii=False, allow_nan=False, indent=2))
        return 0
    except (SemanticError, OSError) as error:
        print(json.dumps(error.as_dict() if isinstance(error, SemanticError) else
                         {"ok": False, "code": "io_error", "reason": str(error)}, ensure_ascii=False), file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
