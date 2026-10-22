#!/usr/bin/env python3
"""Fetch one checksum-pinned official install-test tool into an explicit fresh directory."""
import argparse,hashlib,io,json,os,subprocess,tarfile,urllib.request,zipfile
from pathlib import Path
VERSION="1.26.0"
ASSETS={'aarch64-apple-darwin': {'url': 'https://github.com/cargo-bins/cargo-binstall/releases/download/v1.26.0/cargo-binstall-aarch64-apple-darwin.zip', 'sha256': '8cb681294876c8fdc1750bf79cd24aa0fa810cb91ecbd869d9e540a00dd08624'}, 'aarch64-unknown-linux-gnu': {'url': 'https://github.com/cargo-bins/cargo-binstall/releases/download/v1.26.0/cargo-binstall-aarch64-unknown-linux-musl.tgz', 'sha256': '4c7fdaa9fb6803ef66d282dfb671dc81f36fc03d469fb9a177b4aa4fade6b91b'}, 'x86_64-unknown-linux-gnu': {'url': 'https://github.com/cargo-bins/cargo-binstall/releases/download/v1.26.0/cargo-binstall-x86_64-unknown-linux-musl.tgz', 'sha256': 'dd7ff9451d8ba2e437a8d861889b630746f82f09d931df2d893b0c3f28656f87'}}

def main():
 parser=argparse.ArgumentParser();parser.add_argument('--target',choices=ASSETS,required=True);parser.add_argument('--prefix',type=Path,required=True);args=parser.parse_args()
 prefix=args.prefix.resolve();assert not prefix.exists(),"Use a fresh tool prefix";prefix.mkdir(parents=True)
 record=ASSETS[args.target]
 with urllib.request.urlopen(record['url'],timeout=60)as response:raw=response.read(32*1024*1024+1)
 assert len(raw)<=32*1024*1024,"Tool archive exceeds bound"
 assert hashlib.sha256(raw).hexdigest()==record['sha256'],"Official tool archive checksum mismatch"
 if record['url'].endswith('.zip'):
  with zipfile.ZipFile(io.BytesIO(raw))as archive:
   candidates=[name for name in archive.namelist()if Path(name).name=='cargo-binstall'];assert len(candidates)==1
   binary=archive.read(candidates[0])
 else:
  with tarfile.open(fileobj=io.BytesIO(raw),mode='r:gz')as archive:
   candidates=[entry for entry in archive.getmembers()if entry.isfile()and Path(entry.name).name=='cargo-binstall'];assert len(candidates)==1
   binary=archive.extractfile(candidates[0]).read(64*1024*1024+1)
 assert len(binary)<=64*1024*1024
 executable=prefix/'cargo-binstall';executable.write_bytes(binary);executable.chmod(0o755)
 version=subprocess.check_output([str(executable),'-V'],text=True,timeout=30).strip();assert version==VERSION,version
 (prefix/'provenance.json').write_text(json.dumps(dict(**record,target=args.target,version=version,binary_sha256=hashlib.sha256(binary).hexdigest(),published=False),indent=2)+'\n')
 print(executable)
if __name__=='__main__':main()
