#!/usr/bin/env python3
"""Build private, reproducible host archives/wheels without publishing or global installs."""
from __future__ import annotations
import argparse,gzip,hashlib,importlib.util,io,json,os,platform,shutil,subprocess,sys,tarfile,tempfile,tomllib,zipfile
from pathlib import Path

# Rust source targets live in src/bin; never classify source names as build output.
SKIP={'.git','target','__pycache__','.venv'}
def digest(path:Path)->str:
 with path.open('rb')as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def run(args:list[str],*,cwd:Path,env:dict[str,str],output:Path|None=None)->None:
 print('+',' '.join(map(str,args)),flush=True)
 if output:
  with output.open('wb')as stream:subprocess.run(args,cwd=cwd,env=env,stdout=stream,check=True)
 else:subprocess.run(args,cwd=cwd,env=env,check=True)
def files(root:Path):
 for directory,folders,names in os.walk(root):
  folders[:]=sorted(n for n in folders if n not in SKIP)
  for name in sorted(names):
   p=Path(directory)/name
   if p.is_file()and not p.is_symlink():yield p

QUALIFICATION_INPUTS=(
 'pyproject.toml','assistant/__init__.py','assistant/broker.py','assistant/errors.py',
 'assistant/queries.py','assistant/semantic/bundle.py',
 'server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs',
 'server/crates/rerun-xr-server/src/go2_detector.py','scripts/verify-go2-demo.py','scripts/qualified-native-build.py',
 'tests/fixtures/go2-demo/runtime.py','tests/fixtures/go2-demo/camera.py','tests/test_go2_detector.py','tests/test_native_build_receipt.py',
 'scripts/verify-host-distribution.py','scripts/verify-host-install.py','scripts/verify-host-recording.py',
 'scripts/verify-host-public-source.py','scripts/prepare-host-binstall.py','scripts/prepare-isolated-homebrew.py',
 'tests/fixtures/host-distribution/audio-worker.wav','tests/fixtures/host-distribution/audio-worker.json',
 'packaging/host-install-tools.json','packaging/host-public-source.json',
 'tests/test_host_distribution.py','.github/workflows/host-distribution.yml',
)
def validate_source_inputs(root:Path):
 for name in QUALIFICATION_INPUTS:
  path=root/name
  assert path.is_file()and not path.is_symlink(),'Required standalone qualification input missing or symlinked: '+name

def source_inputs(root:Path):
 # Include every standalone installer/source-proof input and the actual CI recipe.
 validate_source_inputs(root)
 for directory in ['server','assistant','docs','packaging/host-license-sources','scripts','tests/fixtures']:
  if(root/directory).is_dir():yield from files(root/directory)
 for name in ['README.md','pyproject.toml','THIRD_PARTY_NOTICES.md',
              'packaging/host-install-tools.json','packaging/host-public-source.json',
              'tests/test_host_distribution.py','tests/test_go2_detector.py','tests/test_native_build_receipt.py','.github/workflows/host-distribution.yml']:
  if(root/name).is_file():yield root/name

def archive(destination:Path,entries:list[tuple[str,Path]],epoch:int)->None:
 with destination.open('wb')as output,gzip.GzipFile(filename='',mode='wb',fileobj=output,mtime=0,compresslevel=9)as compressed,tarfile.open(fileobj=compressed,mode='w',format=tarfile.PAX_FORMAT)as tar:
  for name,path in sorted(entries):
   info=tarfile.TarInfo(name);info.uid=info.gid=0;info.uname=info.gname='';info.mtime=epoch;info.mode=0o755 if os.access(path,os.X_OK)else 0o644;info.size=path.stat().st_size
   with path.open('rb')as content:tar.addfile(info,content)

def main()->None:
 parser=argparse.ArgumentParser(description=__doc__)
 parser.add_argument('--source',type=Path,default=Path(__file__).resolve().parents[1]);parser.add_argument('--out',type=Path,required=True);parser.add_argument('--target-dir',type=Path,required=True);parser.add_argument('--profile',default='release',choices=['dev','release']);parser.add_argument('--jobs',type=int,default=1);parser.add_argument('--maturin',default='maturin');parser.add_argument('--epoch',type=int,default=int(os.environ.get('SOURCE_DATE_EPOCH','0')));parser.add_argument('--artifact-base-url',default='https://github.com/V4C38/pico-rerun-integration/releases/download');args=parser.parse_args()
 assert args.epoch>=315532800,'Set SOURCE_DATE_EPOCH or --epoch to a fixed source timestamp >=1980';assert 1<=args.jobs<=4
 root=args.source.resolve();validate_source_inputs(root);out=args.out.resolve();out.mkdir(parents=True,exist_ok=True);target=args.target_dir.resolve();target.mkdir(parents=True,exist_ok=True)
 env=dict(os.environ,SOURCE_DATE_EPOCH=str(args.epoch),CARGO_TARGET_DIR=str(target));manifest=root/'server/Cargo.toml';crate=root/'server/crates/rerun-xr-server/Cargo.toml';version=tomllib.loads(crate.read_text())['package']['version'];rust=subprocess.check_output(['rustc','-vV'],env=env,text=True);triple=next(line.removeprefix('host: ')for line in rust.splitlines()if line.startswith('host: '));assert triple in ['aarch64-apple-darwin','x86_64-unknown-linux-gnu','aarch64-unknown-linux-gnu'],'No package recipe for this target'
 if triple.endswith('apple-darwin'):env.setdefault('MACOSX_DEPLOYMENT_TARGET','11.0')
 spec=importlib.util.spec_from_file_location('qualified_native_build',root/'scripts/qualified-native-build.py');native_identity=importlib.util.module_from_spec(spec);spec.loader.exec_module(native_identity);native_inputs=native_identity.source_inputs(root)
 run(['cargo','build','--manifest-path',str(manifest),'--locked','-j',str(args.jobs),'--profile',args.profile,'-p','rerun-xr-server','--bins'],cwd=root,env=env)
 binary=target/('debug'if args.profile=='dev'else'release')/'rerun-xr-server';assert binary.is_file();native_hash=digest(binary);worker=binary.with_name('rerun-xr-audio-worker');assert worker.is_file();worker_hash=digest(worker);assert subprocess.check_output([str(worker),'--version'],text=True).strip()==f'rerun-xr-audio-worker {version} SDK da3164fcb09437b5b32375460a8626cd3f960ddd'
 metadata=out/'cargo-metadata.json';run(['cargo','metadata','--manifest-path',str(manifest),'--locked','--format-version','1','--filter-platform',triple],cwd=root,env=env,output=metadata)
 legal=root/'server/py/legal';run([sys.executable,str(root/'scripts/build-host-notices.py'),'--metadata',str(metadata),'--lock',str(root/'server/Cargo.lock'),'--output',str(legal),'--supplement',str(root/'packaging/host-license-sources')],cwd=root,env=env)
 snapshot={str(p.relative_to(root)):digest(p)for directory in ['server','assistant'] for p in files(root/directory)}
 snapshot['pyproject.toml']=digest(root/'pyproject.toml')
 source_hash=hashlib.sha256(json.dumps(snapshot,sort_keys=True,separators=(',',':')).encode()).hexdigest()
 stage=Path(tempfile.mkdtemp(prefix='.host-stage-',dir=out));shutil.copytree(legal,stage/'legal')
 for name in ['THIRD_PARTY_NOTICES.md']:
  if(root/name).is_file():shutil.copy2(root/name,stage/name)
 build=dict(schema=1,name='rerun-xr-server',version=version,rerun_version='0.39.0',protocol='rerun-xr/1',target=triple,profile=args.profile,macos_deployment_target=env.get('MACOSX_DEPLOYMENT_TARGET'),source_date_epoch=args.epoch,native_sha256=native_hash,audio_worker_sha256=worker_hash,audio_worker_heap_limit=33554432,go2_detector_source_sha256=digest(root/'server/crates/rerun-xr-server/src/go2_detector.py'),go2_detector_protocol=1,python_bundled=False,source_tree_sha256=source_hash,cargo_lock_sha256=digest(root/'server/Cargo.lock'),rustc=rust.strip(),license_status='Private development; no project open-source license assigned',ffmpeg_bundled=False,published=False)
 compilation=native_identity.receipt_fields(root,binary,native_inputs,['cargo','build','--locked','--profile',args.profile,'-p','rerun-xr-server','--bins'])
 # Portable archive metadata must remain deterministic; wall-clock/local-path evidence stays outside the archives.
 build.update({k:v for k,v in compilation.items()if k not in {'native_build_time','native_binary'}})
 (out/'native-build.json').write_text(json.dumps(dict(build,**compilation),sort_keys=True,indent=2)+'\n')
 (stage/'BUILD.json').write_text(json.dumps(build,sort_keys=True,indent=2)+'\n')
 (stage/'SOURCE_FILES.json').write_text(json.dumps(snapshot,sort_keys=True,indent=2)+'\n')
 native=out/f'rerun-xr-server-{version}-{triple}.tar.gz';native_entries=[('bin/rerun-xr-server',binary),('bin/rerun-xr-audio-worker',worker),*[(str(p.relative_to(stage)),p)for p in files(stage)]];archive(native,native_entries,args.epoch);again=out/'native-repeat.tar.gz';archive(again,native_entries,args.epoch);assert digest(native)==digest(again),'Native archive is not reproducible';again.unlink()
 source_entries=[(str(p.relative_to(root)),p)for p in source_inputs(root)]
 source_entries.extend((name,stage/name)for name in ['BUILD.json','SOURCE_FILES.json'])
 source=out/f'rerun-xr-server-{version}-source.tar.gz';archive(source,source_entries,args.epoch)
 source_repeat=out/'source-repeat.tar.gz';archive(source_repeat,source_entries,args.epoch);assert digest(source)==digest(source_repeat),'Source archive is not reproducible';source_repeat.unlink()
 wheels=out/'wheels';wheels.mkdir(exist_ok=True)
 run([args.maturin,'build','--profile',args.profile,'--locked','-j',str(args.jobs),'--target-dir',str(target),'--out',str(wheels)],cwd=root/'server/py',env=env)
 wheel_files=sorted(wheels.glob('*.whl'));assert len(wheel_files)==1,'Wheel output must contain exactly the current target artifact'
 with zipfile.ZipFile(wheel_files[0]) as wheel:
  for name,expected in [('rerun-xr-server',native_hash),('rerun-xr-audio-worker',worker_hash)]:
   entries=[entry for entry in wheel.namelist()if Path(entry).name==name];assert len(entries)==1,'Wheel must install both exact native commands'
   assert hashlib.sha256(wheel.read(entries[0])).hexdigest()==expected,'Wheel command differs from admitted native binary'
 repeat=out/'wheels-repeat';repeat.mkdir(exist_ok=True);run([args.maturin,'build','--profile',args.profile,'--locked','-j',str(args.jobs),'--target-dir',str(target),'--out',str(repeat)],cwd=root/'server/py',env=env);assert digest(wheel_files[0])==digest(next(repeat.glob('*.whl'))),'Wheel is not reproducible for the same native artifact'
 assert digest(worker)==worker_hash,'Wheel build changed decoder helper';
 assert digest(binary)==native_hash,'Wheel build unexpectedly changed native source artifact'
 formula=out/'rerun-xr-server.rb';asset_url=args.artifact_base_url.rstrip('/')+'/v'+version+'/'+native.name
 platform_requirements='  depends_on :macos\n  depends_on arch: :arm64'if triple=='aarch64-apple-darwin'else('  depends_on :linux\n  depends_on arch: :'+('arm64'if triple.startswith('aarch64')else'x86_64'))
 formula.write_text('''# Generated private-artifact formula. No release upload is performed by this build.
class RerunXrServer < Formula
  desc "Rerun 0.39 recording and live-stream host for Rerun XR"
  homepage "https://github.com/V4C38/pico-rerun-integration"
  url %s
  version %s
  sha256 %s
  license :cannot_represent
%s
  def install
    bin.install "bin/rerun-xr-server", "bin/rerun-xr-audio-worker"
    pkgshare.install "legal", "BUILD.json"
  end
  def caveats
    "Private development artifact; optional FFmpeg: brew install ffmpeg, or set RERUN_XR_FFMPEG. No FFmpeg is bundled."
  end
  test do
    assert_match version.to_s, shell_output("#{bin}/rerun-xr-server --version")
    assert_match "SDK da3164f", shell_output("#{bin}/rerun-xr-audio-worker --version")
    report = JSON.parse(shell_output("#{bin}/rerun-xr-server --doctor"))
    assert_equal "rerun-xr/1", report.fetch("protocol")
    assert_equal false, report.fetch("ffmpeg").fetch("required")
    assert_equal true, report.fetch("audio").fetch("available")
  end
end
'''%(json.dumps(asset_url),json.dumps(version),json.dumps(digest(native)),platform_requirements))
 artifacts=[native,source,wheel_files[0],formula]
 result=dict(**build,artifacts=[dict(file=str(p.relative_to(out)),sha256=digest(p),bytes=p.stat().st_size)for p in artifacts],reproducible_archive=True,reproducible_source_archive=True,reproducible_wheel=True,unverified=['Other operating systems/architectures until their native CI runs','macOS Developer ID signing/notarization','Registry/tap/release publication is intentionally not performed'])
 (out/'distribution-manifest.json').write_text(json.dumps(result,indent=2,sort_keys=True)+'\n');(out/'SHA256SUMS').write_text(''.join(digest(p)+'  '+str(p.relative_to(out))+'\n'for p in artifacts));print(json.dumps(result,indent=2));shutil.rmtree(stage)
if __name__=='__main__':main()
