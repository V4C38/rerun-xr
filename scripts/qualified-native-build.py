#!/usr/bin/env python3
"""Build the host once and bind exact native source inputs to the resulting binary.

This receipt proves successful compilation of unchanged inputs. It does not claim
that all tests were rerun; retain baseline and targeted test receipts separately.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from datetime import datetime,timezone

SKIP={'.git','target','__pycache__','.venv','legal'}
DOC_SUFFIXES={'.md','.txt','.rst'}


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()


def source_inputs(root):
    root=Path(root).resolve()
    paths=[]
    for directory,folders,names in os.walk(root/'server'):
        folders[:]=sorted(name for name in folders if name not in SKIP)
        for name in sorted(names):
            path=Path(directory)/name
            if name!='.DS_Store' and path.is_file() and not path.is_symlink() and path.suffix.lower() not in DOC_SUFFIXES:
                paths.append(path)
    paths.append(root/'rust-toolchain.toml')
    return {str(path.relative_to(root)):digest(path) for path in sorted(paths)}


def source_digest(inputs):
    return hashlib.sha256(json.dumps(inputs,sort_keys=True,separators=(',',':')).encode()).hexdigest()


def receipt_fields(root,binary,inputs,command):
    assert source_inputs(root)==inputs,'Native sources changed while Cargo was compiling; rebuild the completed source'
    binary=Path(binary).resolve()
    assert binary.is_file(),'Cargo did not produce the expected native host'
    return dict(native_sha256=digest(binary),native_source_identity_sha256=source_digest(inputs),native_source_files=inputs,
                native_build_command=list(command),native_build_scope='successful compilation; test evidence is separate',
                native_build_time=datetime.now(timezone.utc).isoformat(),native_binary=str(binary))


def validate(root,binary,receipt):
    value=json.loads(Path(receipt).read_text())
    assert value.get('native_sha256')==digest(binary),'Native executable differs from its successful build receipt'
    inputs=source_inputs(root)
    assert value.get('native_source_identity_sha256')==source_digest(inputs),'Native source differs from the successfully compiled source'
    assert value.get('native_source_files')==inputs,'Native source input inventory differs from build receipt'
    return value


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source',type=Path,default=Path(__file__).resolve().parents[1])
    parser.add_argument('--target-dir',type=Path,default=Path(os.environ.get('CARGO_TARGET_DIR','target')))
    parser.add_argument('--output',type=Path,default=Path(os.environ.get('RERUN_XR_BUILDS','.'))/'native-build.json')
    parser.add_argument('--profile',choices=['dev','release'],default='dev')
    parser.add_argument('--jobs',type=int,default=2)
    args=parser.parse_args()
    assert 1<=args.jobs<=4
    root=args.source.resolve();target=args.target_dir.resolve()
    inputs=source_inputs(root)
    command=['cargo','build','--manifest-path',str(root/'server/Cargo.toml'),'--locked','--target-dir',str(target),'-p','rerun-xr-server','--bins','--profile',args.profile,'-j',str(args.jobs)]
    subprocess.run(command,cwd=root,check=True)
    binary=target/('debug' if args.profile=='dev' else 'release')/'rerun-xr-server'
    value=receipt_fields(root,binary,inputs,command)
    args.output.parent.mkdir(parents=True,exist_ok=True)
    temporary=args.output.with_suffix('.next');temporary.write_text(json.dumps(value,indent=2,sort_keys=True)+'\n');temporary.replace(args.output)
    print(json.dumps({'result':'passed','receipt':str(args.output),'native_sha256':value['native_sha256'],
                      'native_source_identity_sha256':value['native_source_identity_sha256'],'tests_rerun':False},indent=2))


if __name__=='__main__':
    main()
