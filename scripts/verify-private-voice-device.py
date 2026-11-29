#!/usr/bin/env python3
"""Opt-in physical-device voice check of an exact private development APK; never launches an emulator."""
import argparse,hashlib,json,os,re,subprocess,time,zipfile,uuid
from pathlib import Path


def adb_command(serial,*args,adb_port=5037):
    if not 1<=adb_port<=65535:raise ValueError('ADB port must be between 1 and 65535')
    return ['adb','-P',str(adb_port),'-s',serial,*args]


def command(serial,*args,check=True,adb_port=5037,timeout=90):
    return subprocess.run(adb_command(serial,*args,adb_port=adb_port),capture_output=True,text=True,check=check,timeout=timeout)


def read_voice_report(serial, package, report, adb_port=5037):
    # PICO scoped storage denies run-as access to external app files, although
    # the ADB shell can read these explicit, non-secret diagnostic reports.
    if not re.fullmatch(r'[A-Za-z0-9_.]+',package):
        raise RuntimeError('Invalid voice diagnostic package identity')
    allowed={f'/sdcard/Android/data/{package}/files/{name}'
             for name in ('normal-voice-observation.json','private-voice-smoke.json')}
    if report not in allowed:
        raise RuntimeError('Refusing unrelated voice diagnostic path')
    result=command(serial,'shell','run-as',package,'cat',report,check=False,adb_port=adb_port)
    if result.returncode and 'Permission denied' in result.stderr+result.stdout:
        result=command(serial,'shell','cat',report,check=False,adb_port=adb_port)
    return result



def launch_voice_diagnostic(serial, component, extras, adb_port=5037):
    # Wake immediately before launch: a long exact-APK hash read may outlast display timeout.
    command(serial,'shell','input','keyevent','224',adb_port=adb_port)
    launched=command(serial,'shell','am','start','-W','-n',component,*extras,adb_port=adb_port)
    output=launched.stdout+' '+launched.stderr
    if re.search(r'Activity not started|Error:',output,re.IGNORECASE):
        raise RuntimeError('Headset system rejected the voice diagnostic activity launch; finish headset setup and keep it awake')
    return launched


def await_voice_ready(serial, package, report, run_id, adb_port=5037, timeout=45):
    deadline=time.monotonic()+timeout
    while time.monotonic()<deadline:
        process=command(serial,'shell','pidof',package,check=False,adb_port=adb_port)
        if process.returncode==0 and re.fullmatch(r'[0-9 ]+',process.stdout.strip()):
            read=read_voice_report(serial,package,report,adb_port=adb_port)
            try:value=json.loads(read.stdout) if read.returncode==0 else {}
            except json.JSONDecodeError:value={}
            if value.get('run_id')==run_id and value.get('result') in ('running','passed','failed'):
                if value['result']=='failed':
                    raise RuntimeError('Voice diagnostic startup failed: '+str(value.get('stage'))+' '+str(value.get('reason')))
                return value
        time.sleep(1)
    raise RuntimeError('Voice diagnostic did not create a running app and a matching runtime report; check headset foreground setup')


def qualify_runtime(smoke, spoken_capture=False, normal_flow=False):
    if smoke.get('result')!='passed':
        raise RuntimeError('Android voice smoke failed: '+str(smoke.get('stage'))+' '+str(smoke.get('reason')))
    if normal_flow:
        required=('normal_flow_requested','normal_ui_observation','sphere_activated','listening_observed',
                  'capture_admitted','transcript_received','thinking_observed','model_response_received','status_caption_observed',
                  'user_caption_observed','agent_response_started','agent_caption_observed',
                  'agent_response_completed','same_turn_evidence')
        if not all(smoke.get(key) is True for key in required) or smoke.get('caption_line_limit')!=2:
            raise RuntimeError('Normal voice flow lacks same-turn sphere/capture/model/caption/playback evidence')
        return True
    if not smoke.get('playback_completed') or smoke.get('microphone_samples',0)<=0:
        raise RuntimeError('Voice smoke lacks microphone/playback evidence')
    if spoken_capture:
        required=('spoken_capture_requested','microphone_recording_event','canonical_capture_path_admitted',
                  'capture_configuration_generation_owned','captured_wav_validated')
        if not all(smoke.get(key) is True for key in required) or smoke.get('api_chain',{}).get('captured_wav_transcribed') is not True:
            raise RuntimeError('Spoken capture lacks canonical WAV/transcription evidence')
    return True


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--serial',required=True);parser.add_argument('--apk',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--adb-port',type=int,default=5037,help='ADB server port (5038 for the isolated HMD connection)')
    modes=parser.add_mutually_exclusive_group()
    modes.add_argument('--spoken-capture',action='store_true',help='Require an eight-second human microphone capture, canonical WAV admission and actual capture transcription')
    modes.add_argument('--normal-flow',action='store_true',help='Observe human use of the normal sphere through capture, coordinator/model, captions and live playback; no automatic input or navigation')
    parser.add_argument('--existing-install',action='store_true',help='Verify the exact installed APK hash without reinstalling it')
    args=parser.parse_args();result={'result':'failed','scope':'Installed private development APK, physical microphone samples and generated-utterance live API/playback check','hardware_verified':False}
    if not 1<=args.adb_port<=65535:parser.error('--adb-port must be between 1 and 65535')
    result['adb_port']=args.adb_port
    result['spoken_capture_requested']=args.spoken_capture
    result['normal_flow_requested']=args.normal_flow
    if args.spoken_capture:result['scope']='Physical headset spoken WAV through canonical admission, production transcription, model response and PCM playback; user speech required'
    if args.normal_flow:result['scope']='Human normal sphere activation through production capture, narrator, coordinator/model, two-line captions and live playback; observation only'
    started=False;package=None
    def device(*arguments,**kwargs):return command(args.serial,*arguments,adb_port=args.adb_port,**kwargs)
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
        if args.serial.startswith('emulator-') or device('shell','getprop','ro.kernel.qemu').stdout.strip()=='1':raise RuntimeError('Physical headset required; emulator execution is not authorized')
        sdk=Path(os.environ.get('ANDROID_HOME') or os.environ['ANDROID_SDK_ROOT']);tools=list((sdk/'build-tools').glob('*/aapt2'))
        if not tools:raise RuntimeError('Android package inspection tool unavailable')
        aapt=max(tools,key=lambda p:tuple(map(int,re.findall(r'\d+',p.parent.name))))
        dump=subprocess.check_output([str(aapt),'dump','badging',str(args.apk)],text=True,timeout=30)
        match=re.search(r"package: name='([A-Za-z0-9_.]+)'",dump)
        if match is None:raise RuntimeError('APK package identity unavailable')
        package=match.group(1);result['package']=package
        with args.apk.open('rb') as source:apk_hash=hashlib.file_digest(source,'sha256').hexdigest()
        result['apk_sha256']=apk_hash
        if not args.existing_install:
            device('install','-r',str(args.apk),timeout=180)
        result['installation_tool']='existing exact hash verified' if args.existing_install else 'ADB'
        paths=device('shell','pm','path',package).stdout.strip().splitlines()
        base=next((line[len('package:'):] for line in paths if line.endswith('/base.apk')),None)
        if base is None or not re.fullmatch(r'/[A-Za-z0-9_./=+~\-]+',base):raise RuntimeError('Installed base APK path unavailable')
        process=subprocess.Popen(adb_command(args.serial,'exec-out','cat',base,adb_port=args.adb_port),stdout=subprocess.PIPE,stderr=subprocess.PIPE)
        actual=hashlib.file_digest(process.stdout,'sha256').hexdigest();process.communicate(timeout=90)
        if process.returncode or actual!=apk_hash:raise RuntimeError('Installed APK differs from the inspected artifact')
        result['installed_apk_matches']=True
        component=device('shell','cmd','package','resolve-activity','--brief',package).stdout.strip().splitlines()[-1]
        if not re.fullmatch(r'[A-Za-z0-9_.$/]+',component):raise RuntimeError('Launch activity unavailable')
        report_name='normal-voice-observation.json' if args.normal_flow else 'private-voice-smoke.json'
        report=f'/sdcard/Android/data/{package}/files/{report_name}'
        device('shell','am','force-stop',package)
        device('shell','run-as',package,'rm','-f',report,check=False)
        run_id=uuid.uuid4().hex;result['run_id']=run_id
        mode_flag='rerun_xr_observe_normal_voice' if args.normal_flow else 'rerun_xr_verify_private_voice'
        extras=['--ez',mode_flag,'true','--es','rerun_xr_private_voice_run_id',run_id]
        if args.spoken_capture:extras+=['--ez','rerun_xr_verify_spoken_capture','true']
        launch_voice_diagnostic(args.serial,component,extras,adb_port=args.adb_port);started=True
        ready=await_voice_ready(args.serial,package,report,run_id,adb_port=args.adb_port)
        result['runtime_started']=True
        if args.normal_flow:print('Normal voice observation started: complete or skip the tutorial, tap the sphere, speak naturally, and wait for its answer.',flush=True)
        announced_speech=False
        deadline=time.monotonic()+420
        while time.monotonic()<deadline:
            read=read_voice_report(args.serial,package,report,adb_port=args.adb_port)
            if read.returncode==0:
                try:smoke=json.loads(read.stdout)
                except json.JSONDecodeError:smoke={}
                if smoke.get('run_id')!=run_id:
                    time.sleep(2);continue
                if args.spoken_capture and smoke.get('stage')=='awaiting_spoken_capture' and not announced_speech:
                    print('Headset microphone is listening: speak now for the eight-second capture.',flush=True);announced_speech=True
                if smoke.get('result') in ('passed','failed'):
                    result['runtime']=smoke
                    qualify_runtime(smoke,args.spoken_capture,args.normal_flow)
                    result['result']='passed';result['hardware_verified']=args.spoken_capture or args.normal_flow;result['android_runtime_verified']=True;break
            time.sleep(2)
        else:raise RuntimeError('Android voice check timed out; microphone permission may require approval on the headset')
    except (OSError,KeyError,RuntimeError,subprocess.SubprocessError) as error:
        result['reason']=str(error) if isinstance(error,RuntimeError) else 'Device/tool operation failed'
    finally:
        if started and package and not args.normal_flow:
            try:device('shell','am','force-stop',package,check=False)
            except (OSError,subprocess.SubprocessError):pass
            # Passive normal-flow observation leaves the user's app running after success or timeout.
            # Active transport diagnostics stop their own playback/capture on exit.
        args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2));return 0 if result['result']=='passed' else 1
if __name__=='__main__':raise SystemExit(main())
