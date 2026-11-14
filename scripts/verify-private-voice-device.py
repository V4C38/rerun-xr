#!/usr/bin/env python3
"""Opt-in physical-device voice check of an exact private development APK; never launches an emulator."""
import argparse,hashlib,json,os,re,subprocess,time,zipfile
from pathlib import Path


def command(serial,*args,check=True):
    return subprocess.run(['adb','-s',serial,*args],capture_output=True,text=True,check=check,timeout=90)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--serial',required=True);parser.add_argument('--apk',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args();result={'result':'failed','scope':'Installed private development APK, physical microphone samples and generated-utterance live API/playback check','hardware_verified':False}
    started=False;package=None
    try:
        marker=b'rerun-xr-private-openai/1';private=False
        with zipfile.ZipFile(args.apk) as archive:
            for entry in archive.infolist():
                if not entry.filename.startswith('assets/bin/Data/') or '/Managed/' in entry.filename or entry.is_dir():continue
                with archive.open(entry) as stream:
                    tail=b''
                    while block:=stream.read(65536):
                        sample=tail+block
                        if marker in sample:private=True;break
                        tail=sample[-len(marker):]
                if private:break
        if not private:raise RuntimeError('Private voice payload is missing from the APK; refusing an unconfigured device run')
        if args.serial.startswith('emulator-') or command(args.serial,'shell','getprop','ro.kernel.qemu').stdout.strip()=='1':raise RuntimeError('Physical headset required; emulator execution is not authorized')
        sdk=Path(os.environ.get('ANDROID_HOME') or os.environ['ANDROID_SDK_ROOT']);tools=list((sdk/'build-tools').glob('*/aapt2'))
        if not tools:raise RuntimeError('Android package inspection tool unavailable')
        aapt=max(tools,key=lambda p:tuple(map(int,re.findall(r'\d+',p.parent.name))))
        dump=subprocess.check_output([str(aapt),'dump','badging',str(args.apk)],text=True,timeout=30)
        match=re.search(r"package: name='([A-Za-z0-9_.]+)'",dump)
        if match is None:raise RuntimeError('APK package identity unavailable')
        package=match.group(1);result['package']=package
        with args.apk.open('rb') as source:apk_hash=hashlib.file_digest(source,'sha256').hexdigest()
        result['apk_sha256']=apk_hash
        command(args.serial,'install','-r',str(args.apk))
        paths=command(args.serial,'shell','pm','path',package).stdout.strip().splitlines()
        base=next((line[len('package:'):] for line in paths if line.endswith('/base.apk')),None)
        if base is None or not re.fullmatch(r'/[A-Za-z0-9_./=+\-]+',base):raise RuntimeError('Installed base APK path unavailable')
        process=subprocess.Popen(['adb','-s',args.serial,'exec-out','cat',base],stdout=subprocess.PIPE,stderr=subprocess.PIPE)
        actual=hashlib.file_digest(process.stdout,'sha256').hexdigest();process.communicate(timeout=90)
        if process.returncode or actual!=apk_hash:raise RuntimeError('Installed APK differs from the inspected artifact')
        result['installed_apk_matches']=True
        component=command(args.serial,'shell','cmd','package','resolve-activity','--brief',package).stdout.strip().splitlines()[-1]
        if not re.fullmatch(r'[A-Za-z0-9_.$/]+',component):raise RuntimeError('Launch activity unavailable')
        report=f'/sdcard/Android/data/{package}/files/private-voice-smoke.json'
        command(args.serial,'shell','am','force-stop',package)
        command(args.serial,'shell','run-as',package,'rm','-f',report,check=False)
        command(args.serial,'shell','am','start','-W','-n',component,'--ez','rerun_xr_verify_private_voice','true');started=True
        deadline=time.monotonic()+420
        while time.monotonic()<deadline:
            read=command(args.serial,'shell','run-as',package,'cat',report,check=False)
            if read.returncode==0:
                try:smoke=json.loads(read.stdout)
                except json.JSONDecodeError:smoke={}
                if smoke.get('result') in ('passed','failed'):
                    result['runtime']=smoke
                    if smoke['result']!='passed':raise RuntimeError('Android voice smoke failed: '+str(smoke.get('stage'))+' '+str(smoke.get('reason')))
                    if not smoke.get('playback_completed') or smoke.get('microphone_samples',0)<=0:raise RuntimeError('Voice smoke lacks microphone/playback evidence')
                    result['result']='passed';result['hardware_verified']=True;break
            time.sleep(2)
        else:raise RuntimeError('Android voice check timed out; microphone permission may require approval on the headset')
    except (OSError,KeyError,RuntimeError,subprocess.SubprocessError) as error:
        result['reason']=str(error) if isinstance(error,RuntimeError) else 'Device/tool operation failed'
    finally:
        if started and package:
            try:command(args.serial,'shell','am','force-stop',package,check=False)
            except (OSError,subprocess.SubprocessError):pass
            # Subsequent user launch follows the normal UI; the diagnostic flag is not persisted.
        args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2));return 0 if result['result']=='passed' else 1
if __name__=='__main__':raise SystemExit(main())
