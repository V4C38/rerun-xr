#!/usr/bin/env python3
"""Build an APK before media capture; qualification remains a separate verify-ui step."""
import hashlib,importlib.util,json,os,subprocess,sys
from pathlib import Path

def load(name,path):
    spec=importlib.util.spec_from_file_location(name,path);module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);return module

def main():
    builds=Path(os.environ['RERUN_XR_BUILDS']);development=Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT']);audit=builds/'ui-audit';audit.mkdir(exist_ok=True)
    if importlib.util.find_spec('websockets') is None:
        return subprocess.check_call([str(development/'Caches/python/rgbd-verification/bin/python'),__file__])
    project=Path('clients/unity').resolve();helper=load('review_build_snapshot','scripts/verify-image-owners.py');media=load('review_build_identity','scripts/create-review.py')
    (audit/'pre-review-build.json').unlink(missing_ok=True)
    identity=media.runtime_identity(project);backup=audit/'pre-review-source-backup';inventory=helper.snapshot(project,backup)
    configuration=json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text());editor=development/'Applications/Unity'/configuration['unity_version']/'Unity.app/Contents/MacOS/Unity';log=audit/'pre-review-android.log'
    try:
        result=subprocess.run([str(editor),'-batchmode','-quit','-projectPath',str(project),'-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid','-logFile',str(log)],env=dict(os.environ,RERUN_XR_BUILD_OUTPUT=str(audit/'android')),timeout=3600)
    finally:
        restoration=helper.restore(project,backup,inventory)
        assert restoration['original_files_preserved'] and media.runtime_identity(project)==identity,'Build changed runtime sources'
    assert result.returncode==0,f'Android build failed: {log}'
    apk=audit/'android/audio/rerun-xr-replay.apk'
    receipt=dict(apk=str(apk),apk_sha256=hashlib.sha256(apk.read_bytes()).hexdigest(),build_log=str(log),runtime_identity=identity,source_restoration=restoration)
    (audit/'pre-review-build.json').write_text(json.dumps(receipt,indent=2)+'\n');print('APK built before review/testing:',apk,flush=True)
if __name__=='__main__':main()
