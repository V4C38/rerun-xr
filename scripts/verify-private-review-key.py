#!/usr/bin/env python3
"""Check Git exclusion and private APK credential presence without printing a credential or its hash."""
import argparse,json,subprocess,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]

def contains(stream,needle):
    tail=b''
    while True:
        block=stream.read(65536)
        if not block:return False
        sample=tail+block
        if needle in sample:return True
        tail=sample[-max(1,len(needle)-1):]

def verify(root, key_file, apk=None, build_log=None):
    key=key_file.read_bytes().strip()
    if not 24<=len(key)<=512 or any(value<33 or value>126 for value in key):raise RuntimeError('Private review credential unavailable')
    result=dict(result='failed',build_profile='private-voice',credential_value_recorded=False,credential_hash_recorded=False)
    indexed=subprocess.run(['git','grep','--cached','-q','-F','-f','-'],input=key+b'\n',cwd=root,capture_output=True)
    if indexed.returncode not in (0,1):raise RuntimeError('Git credential scan could not complete')
    result['git_index_clean']=indexed.returncode==1
    names=subprocess.check_output(['git','ls-files','--cached','--others','--exclude-standard','-z'],cwd=root).split(b'\0');bad=[]
    for raw in names:
        if not raw:continue
        path=root/raw.decode()
        if path.is_file():
            with path.open('rb') as stream:
                if contains(stream,key):bad.append(str(path.relative_to(root)))
    result['working_source_clean']=not bad;result['source_offenders']=bad
    if apk:
        import hashlib
        found=[]
        payload_prefix=json.dumps({'format':'rerun-xr-private-openai/1','api_key':key.decode('ascii')},separators=(',',':')).encode()[:-1]+b',"model":'
        with zipfile.ZipFile(apk) as archive:
            for entry in archive.infolist():
                if entry.is_dir() or not entry.filename.startswith('assets/bin/Data/') or '/Managed/' in entry.filename:continue
                with archive.open(entry) as stream:
                    if contains(stream,payload_prefix):found.append(entry.filename)
        with apk.open('rb') as source:result['apk_sha256']=hashlib.file_digest(source,'sha256').hexdigest()
        result['private_apk_contains_authorized_key']=bool(found)
        result['private_apk_key_entries']=found
        marker='RERUN_XR_PRIVATE_ASSISTANT_PACKED Assets/Resources/RerunXRPrivate/OpenAI.json'
        result['runtime_resource_path_verified']=build_log is not None and marker in build_log.read_text(errors='replace')
    private=root/'clients/unity/Assets/Resources/RerunXRPrivate/OpenAI.json';result['transient_source_removed']=not private.exists()
    passed=result['git_index_clean'] and result['working_source_clean'] and result['transient_source_removed'] and (not apk or result['private_apk_contains_authorized_key'] and result['runtime_resource_path_verified'])
    result['result']='passed' if passed else 'failed'
    return result


def main():
    import os
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',type=Path);p.add_argument('--build-log',type=Path);p.add_argument('--output',type=Path,required=True)
    p.add_argument('--key-file',type=Path,default=Path(os.environ.get('RERUN_XR_PRIVATE_OPENAI_KEY_FILE',str(Path.home()/'.config/rerun-xr/pico-assistant/openai-api-key'))))
    args=p.parse_args();result=verify(ROOT,args.key_file,args.apk,args.build_log)
    text=json.dumps(result,indent=2);args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(text+'\n');print(text)
    return 0 if result['result']=='passed' else 1
if __name__=='__main__':raise SystemExit(main())
