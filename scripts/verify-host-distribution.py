#!/usr/bin/env python3
"""Install only into a fresh explicit prefix and check every real host entrypoint."""
from __future__ import annotations
import argparse,contextlib,functools,hashlib,http.server,json,os,shutil,subprocess,sys,tarfile,threading
from pathlib import Path

def run(command:list[str],env:dict[str,str],*,cwd:Path|None=None):
 print('+',' '.join(map(str,command)),flush=True);subprocess.run(command,env=env,cwd=cwd,check=True)
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--artifacts',type=Path,required=True);parser.add_argument('--prefix',type=Path,required=True);parser.add_argument('--target-dir',type=Path,required=True);parser.add_argument('--go2-python',type=Path,help='Optional absolute installed DimOS interpreter for embedded Go2 worker/native+pip smoke');parser.add_argument('--binstall',type=Path);parser.add_argument('--brew',type=Path);parser.add_argument('--cases',nargs='+',choices=['native','pip','cargo','binstall','brew'],default=['native','pip','cargo','binstall','brew']);args=parser.parse_args()
 out=args.artifacts.resolve();prefix=args.prefix.resolve();assert not prefix.exists(),'Use a fresh prefix; existing installations are never deleted';prefix.mkdir(parents=True);manifest=json.loads((out/'distribution-manifest.json').read_text());artifacts={}
 for record in manifest['artifacts']:
  file=out/record['file'];assert hashlib.sha256(file.read_bytes()).hexdigest()==record['sha256'],file;artifacts[file.name]=file
 native=next(p for p in artifacts.values()if p.name.endswith(manifest['target']+'.tar.gz'));source=next(p for p in artifacts.values()if p.name.endswith('-source.tar.gz'));wheel=next(p for p in artifacts.values()if p.suffix=='.whl');env=dict(os.environ,PIP_CONFIG_FILE=os.devnull,PIP_DISABLE_PIP_VERSION_CHECK='1',PIP_CACHE_DIR=str(prefix/'pip-cache'),CARGO_TARGET_DIR=str(args.target_dir.resolve()),SOURCE_DATE_EPOCH=str(manifest['source_date_epoch']));results=[];verifier=Path(__file__).with_name('verify-host-install.py')
 if args.go2_python:
  assert args.go2_python.is_absolute() and args.go2_python.is_file(),'Provide the existing absolute DimOS interpreter; it is never installed or upgraded by this verifier'
  assert manifest['go2_detector_protocol']==1 and manifest['python_bundled'] is False
  with tarfile.open(source) as archive:
   embedded=archive.extractfile('server/crates/rerun-xr-server/src/go2_detector.py').read()
   assert hashlib.sha256(embedded).hexdigest()==manifest['go2_detector_source_sha256'],'Published Go2 detector source identity differs'
 if manifest['target'].endswith('apple-darwin'):env['MACOSX_DEPLOYMENT_TARGET']=manifest.get('macos_deployment_target')or'11.0'
 def verify(case,binary):
  worker=binary.with_name('rerun-xr-audio-worker');assert worker.is_file(),'Installed sibling worker is missing'
  worker_hash=hashlib.sha256(worker.read_bytes()).hexdigest();assert case=='cargo'or worker_hash==manifest['audio_worker_sha256'],'Installed worker differs from admitted artifact'
  actual_hash=hashlib.sha256(binary.read_bytes()).hexdigest();assert case=='cargo'or actual_hash==manifest['native_sha256'],'Installed prebuilt binary differs from the admitted artifact';destination=prefix/(case+'-verification.json');run([sys.executable,str(verifier),'--binary',str(binary),'--output',str(destination)]+(['--go2-python',str(args.go2_python),'--build-receipt',str(prefix/'native/BUILD.json' if case=='native' else out/'native-build.json')]if args.go2_python else[]),env);record=json.loads(destination.read_text());record['binary_sha256']=actual_hash;record['audio_worker_sha256']=worker_hash
  if args.go2_python:record['go2_detector_source_sha256']=manifest['go2_detector_source_sha256']
  results.append(record)
 if'native'in args.cases:
  destination=prefix/'native';destination.mkdir()
  with tarfile.open(native)as tar:tar.extractall(destination,filter='data')
  verify('native',destination/'bin/rerun-xr-server')
 if'pip'in args.cases:
  destination=prefix/'pip';run([sys.executable,'-m','venv',str(destination)],env);python=destination/'bin/python';run([str(python),'-m','pip','install','--no-index','--no-deps',str(wheel)],env);verify('pip',destination/'bin/rerun-xr-server')
 extracted=prefix/'source'
 if {'cargo','binstall'}&set(args.cases):
  extracted.mkdir()
  with tarfile.open(source)as tar:tar.extractall(extracted,filter='data')
  source_files=json.loads((extracted/'SOURCE_FILES.json').read_text());assert hashlib.sha256(json.dumps(source_files,sort_keys=True,separators=(',',':')).encode()).hexdigest()==manifest['source_tree_sha256'],'Source identity map differs'
  for relative,expected in source_files.items():
   file=extracted/relative;assert file.resolve().is_relative_to(extracted)and hashlib.sha256(file.read_bytes()).hexdigest()==expected,'Source file differs: '+relative
  assert hashlib.sha256((extracted/'server/Cargo.lock').read_bytes()).hexdigest()==manifest['cargo_lock_sha256'],'Locked dependencies differ'
 if'cargo'in args.cases:
  destination=prefix/'cargo';cmd=['cargo','install','--locked','--offline','--path',str(extracted/'server/crates/rerun-xr-server'),'--root',str(destination),'--target-dir',str(args.target_dir.resolve()),'--jobs','1'];cmd+=['--debug']if manifest['profile']=='dev'else[];run(cmd,env);verify('cargo',destination/'bin/rerun-xr-server')
 class QuietHandler(http.server.SimpleHTTPRequestHandler):
  def log_message(self,*_):pass
  def handle(self):
   try:super().handle()
   except(BrokenPipeError,ConnectionResetError):pass # binstall cancels alternate URL probes after one succeeds.
 with contextlib.ExitStack()as stack:
  artifact_server=http.server.ThreadingHTTPServer(('127.0.0.1',0),functools.partial(QuietHandler,directory=str(out)));thread=threading.Thread(target=artifact_server.serve_forever,daemon=True);thread.start();stack.callback(artifact_server.server_close);stack.callback(artifact_server.shutdown);base=f'http://127.0.0.1:{artifact_server.server_port}';url=base+'/'+native.name
  if'binstall'in args.cases:
   assert args.binstall and args.binstall.is_file(),'Provide the independently verified local cargo-binstall executable';destination=prefix/'binstall';run([str(args.binstall),'--manifest-path',str(extracted/'server/crates/rerun-xr-server/Cargo.toml'),'--root',str(destination),'--pkg-url',url,'--pkg-fmt','tgz','--bin-dir','bin/{ bin }{ binary-ext }','--strategies','crate-meta-data','--allow-insecure-http','--disable-telemetry','--no-discover-github-token','--no-confirm','rerun-xr-server@'+manifest['version']],env);verify('binstall',destination/'bin/rerun-xr-server')
  if'brew'in args.cases:
   assert args.brew and args.brew.is_file(),'Provide an isolated Homebrew executable';probe_env=dict(env,HOMEBREW_NO_AUTO_UPDATE='1',HOMEBREW_NO_ANALYTICS='1',HOMEBREW_CACHE=str(prefix/'homebrew-cache'),HOMEBREW_LOGS=str(prefix/'homebrew-logs'),HOMEBREW_TEMP=str(prefix/'homebrew-temp'),HOMEBREW_BUNDLE_USER_CACHE=str(prefix/'homebrew-bundle-cache'),BUNDLE_USER_HOME=str(prefix/'homebrew-bundle-user'));brew_prefix=Path(subprocess.check_output([str(args.brew),'--prefix'],env=probe_env,text=True).strip()).resolve();assert brew_prefix.is_relative_to(prefix.parent)and brew_prefix not in [Path('/opt/homebrew'),Path('/usr/local')],'Normal/global Homebrew prefix is forbidden';brew_env=dict(env,HOMEBREW_NO_AUTO_UPDATE='1',HOMEBREW_NO_ANALYTICS='1',HOMEBREW_NO_ENV_HINTS='1',HOMEBREW_NO_INSTALL_FROM_API='1',HOMEBREW_CACHE=str(prefix/'homebrew-cache'),HOMEBREW_LOGS=str(prefix/'homebrew-logs'),HOMEBREW_TEMP=str(prefix/'homebrew-temp'),HOMEBREW_BUNDLE_USER_CACHE=str(prefix/'homebrew-bundle-cache'),BUNDLE_USER_HOME=str(prefix/'homebrew-bundle-user'));formula=prefix/'rerun-xr-server.rb';text=(out/'rerun-xr-server.rb').read_text();line=next(line for line in text.splitlines()if line.strip().startswith('url '));formula.write_text(text.replace(line,'  url '+json.dumps(url)));repository=Path(subprocess.check_output([str(args.brew),'--repository'],env=brew_env,text=True).strip()).resolve();assert repository.is_relative_to(prefix.parent),'Isolated Homebrew repository required';tap='rerun-xr/host-distribution-test';tap_root=repository/'Library/Taps/rerun-xr/homebrew-host-distribution-test'
   if not tap_root.exists():run([str(args.brew),'tap-new','--no-git',tap],brew_env)
   (tap_root/'Formula').mkdir(exist_ok=True);shutil.copy2(formula,tap_root/'Formula/rerun-xr-server.rb');qualified=tap+'/rerun-xr-server';run([str(args.brew),'install','--formula','--build-from-source',qualified],brew_env);run([str(args.brew),'test',qualified],brew_env);verify('brew',brew_prefix/'bin/rerun-xr-server');assert not Path('/opt/homebrew/Cellar/rerun-xr-server').exists(),'Global Homebrew was unexpectedly modified'
 (prefix/'verification.json').write_text(json.dumps(dict(result='passed',target=manifest['target'],version=manifest['version'],profile=manifest['profile'],cases=args.cases,installs=results,published=False,global_installs=False,hardware_verified=False),indent=2)+'\n')
if __name__=='__main__':main()
