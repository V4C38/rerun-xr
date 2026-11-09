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

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',type=Path);p.add_argument('--output',type=Path,required=True);args=p.parse_args()
    secret=Path.home()/'.config/rerun-xr/pico-assistant/openai-api-key';key=secret.read_bytes().strip()
    if not 24<=len(key)<=4096:raise RuntimeError('Private review credential unavailable')
    result=dict(result='failed',credential_value_recorded=False,credential_hash_recorded=False)
    indexed=subprocess.run(['git','grep','--cached','-q','-F','-f',str(secret)],cwd=ROOT,capture_output=True)
    if indexed.returncode not in (0,1):raise RuntimeError('Git credential scan could not complete')
    result['git_index_clean']=indexed.returncode==1
    names=subprocess.check_output(['git','ls-files','--cached','--others','--exclude-standard','-z'],cwd=ROOT).split(b'\0');bad=[]
    for raw in names:
        if not raw:continue
        path=ROOT/raw.decode()
        if path.is_file():
            with path.open('rb') as stream:
                if contains(stream,key):bad.append(str(path.relative_to(ROOT)))
    result['working_source_clean']=not bad;result['source_offenders']=bad
    if args.apk:
        found=[]
        with zipfile.ZipFile(args.apk) as archive:
            for entry in archive.infolist():
                if entry.is_dir():continue
                with archive.open(entry) as stream:
                    if contains(stream,key):found.append(entry.filename)
        result['private_apk_contains_authorized_key']=bool(found)
        result['private_apk_key_entries']=found
    private=ROOT/'clients/unity/Assets/Resources/RerunXRPrivate/OpenAI.json';result['transient_source_removed']=not private.exists()
    passed=result['git_index_clean'] and result['working_source_clean'] and result['transient_source_removed'] and (not args.apk or result['private_apk_contains_authorized_key'])
    result['result']='passed' if passed else 'failed'
    text=json.dumps(result,indent=2).replace(key.decode(),'<redacted>');args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(text+'\n');print(text)
    return 0 if passed else 1
if __name__=='__main__':raise SystemExit(main())
