#!/usr/bin/env python3
"""Run production Unity UI renders and window interactions through scripts/dev run."""
import os
from pathlib import Path
import subprocess
import sys
import hashlib
import re
import json
import time


def unity_log_errors(text):
    """Compiler failures can be logged even when a Unity batch process exits zero."""
    pattern=re.compile(r'\b(?:shader|compute shader)(?: compiler)? error in\b|\berror\s+CS\d{4}\b|\binternal error communicating with the shader compiler\b',re.IGNORECASE)
    return [line for line in text.splitlines() if pattern.search(line)]


def require_clean_unity_log(path):
    failures=unity_log_errors(path.read_text(errors='replace'))
    if failures:raise RuntimeError('Unity compilation failed in '+str(path)+':\n'+'\n'.join(failures[:8]))

class GateCollector:
    """Candidate runs retain every independent failure without claiming qualification."""
    def __init__(self, output, enabled=False, *, existing_apk=False):
        self.enabled=enabled;self.output=Path(output);self.rows=[];self.compile_failed=False
        self.existing_apk=existing_apk
        self.mode='existing-apk-collect-failures' if existing_apk else 'candidate-collect-failures'
        self.apk_build_completed=False;self.apk_checks_passed=False

    def save(self):
        if self.enabled:
            (self.output/'candidate-report.json').write_text(json.dumps({
                'schema':1,'mode':self.mode,'result':'failed' if self.failed else 'running',
                'qualified':False,'checks':self.rows,'existing_apk_reused':self.existing_apk,
                'apk_build_completed':self.apk_build_completed,'apk_checks_passed':self.apk_checks_passed,
            },indent=2)+'\n')

    @property
    def failed(self):return any(row['result'] in {'failed','blocked'} for row in self.rows)

    def check(self, name, action, phase='software', log=None):
        if not self.enabled:return action()
        row={'name':name,'phase':phase,'result':'running','log':str(log) if log else None};self.rows.append(row);self.save();started=time.monotonic()
        try:
            result=action();row['result']='passed';return result
        except Exception as error:
            row.update(result='failed',error_type=type(error).__name__,error=str(error)[:2000])
            print('CANDIDATE CHECK FAILED:',name, type(error).__name__,flush=True)
            return False
        finally:
            row['seconds']=round(time.monotonic()-started,3);self.save()

    def run(self, name, command, *, log=None, **kwargs):
        if self.enabled and log is not None and self.compile_failed:
            self.rows.append({'name':name,'phase':'software','result':'blocked','log':str(log),'reason':'An earlier Unity invocation found compiler errors'});self.save();return False
        def execute():
            try:result=subprocess.run(command,**kwargs)
            finally:
                if log is not None and Path(log).is_file():
                    errors=unity_log_errors(Path(log).read_text(errors='replace'))
                    if errors:self.compile_failed=True
            if log is not None:require_clean_unity_log(log)
            if result.returncode:
                if not self.enabled and log is not None:print(Path(log).read_text(errors='replace')[-12000:])
                raise subprocess.CalledProcessError(result.returncode,command)
            return True
        return self.check(name,execute,log=log)

    def finish(self, apk=None):
        if not self.enabled:return
        artifact={'path':str(apk) if apk else None,'exists':bool(apk and apk.is_file()),'build_completed':self.apk_build_completed,'package_checks_passed':self.apk_checks_passed,'reused':self.existing_apk,'fresh_build':self.apk_build_completed}
        if artifact['exists']:artifact['sha256']=hashlib.sha256(apk.read_bytes()).hexdigest()
        software=[row for row in self.rows if row['phase']=='software']
        (self.output/'candidate-report.json').write_text(json.dumps({
            'schema':1,'mode':self.mode,'result':'failed' if self.failed else 'passed',
            'qualified':not self.failed,'checks':self.rows,'apk':artifact,'existing_apk_reused':self.existing_apk,
            'software_passed':bool(software) and all(row['result']=='passed' for row in software),
        },indent=2)+'\n')


def run_unity_batch(gates, command, *, names, report, log, environment):
    """Keep each check's result while sharing one Editor startup."""
    if gates.compile_failed:
        for name in names:
            gates.rows.append({'name':name,'phase':'software','result':'blocked','log':str(log),'reason':'An earlier Unity invocation found compiler errors'})
        gates.save();return
    report=Path(report)
    if report.exists():report.unlink()  # Never accept a receipt from an older launch.
    result=subprocess.run(command,env=environment,timeout=900)
    if Path(log).is_file() and unity_log_errors(Path(log).read_text(errors='replace')):
        gates.compile_failed=True
    require_clean_unity_log(log)
    payload=json.loads(report.read_text())
    rows=payload.get('checks',[])
    expected=[name.rsplit('/',1)[-1] for name in names]
    if [row.get('name') for row in rows]!=expected:
        raise RuntimeError('Unity batch receipt is incomplete or out of order')
    for name,row in zip(names,rows):
        if row.get('result') not in {'passed','failed'}:raise RuntimeError('Invalid Unity batch result')
        gates.rows.append(dict(row,name=name,phase='software',log=str(log),shared_unity_process=True))
    gates.save()
    failed=any(row['result']=='failed' for row in rows)
    if (result.returncode==0)!= (not failed) or payload.get('result')!=('failed' if failed else 'passed'):
        raise RuntimeError('Unity batch process and check results disagree')
    if failed and not gates.enabled:raise subprocess.CalledProcessError(result.returncode or 1,command)


def source_identity():
    roots=[Path('clients/unity/Assets/RerunXRUnityClient'),Path('clients/unity/Packages/com.rerunxr.client/Runtime'),Path('clients/dotnet/RerunXRClient.Tests')]
    paths=[path for root in roots for path in root.rglob('*') if path.is_file() and not any(part in {'bin','obj'} for part in path.parts) and ('Resources' in path.parts or 'Settings' in path.parts or path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc','.asmdef'} or path.name.endswith(('.cs.meta','.shader.meta','.compute.meta','.java.txt')))]
    speech = Path('clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib')
    paths += [path for path in speech.rglob('*') if path.is_file()]
    for name in ('rerunxr-sherpa.aar', 'rerunxr-onnxruntime.aar'):
        speech_runtime = Path('clients/unity/Assets/Plugins/Android') / name
        if speech_runtime.is_file(): paths.append(speech_runtime)
    paths += [Path('clients/unity/Assets/XR/Settings/OpenXRPackageSettings.asset'),
              Path('clients/unity/Assets/Resources/PICOProjectSetting.asset')]
    paths += [Path(__file__),Path('scripts/verify-example-loading.py'),Path('tests/test_playback_loop_ui.py'),Path('tests/test_onboarding_assets.py'),Path('tests/test_ui_localization.py'),Path('tests/test_data_credits.py'),Path('scripts/prepare-onboarding-assets.py'),Path('scripts/prepare-go2-model.py'),Path('scripts/prepare-local-speech.py'),Path('scripts/verify-speech-package.py'),Path('scripts/verify-private-review-key.py'),Path('scripts/verify-private-voice-device.py'),Path('tests/test_private_voice_build.py'),Path('tests/test_ui_unity_log_failures.py'),Path('tests/test_ui_candidate_run.py'),Path('scripts/prepare-authored-narration.py'),Path('scripts/prepare-assistant-knowledge.py'),Path('scripts/verify-local-assistant-knowledge.py'),Path('scripts/python-unit-receipt.py'),Path('assistant/semantic/mobile.py'),Path('assistant/semantic/bundled-local-inputs.json')]
    return {str(path):hashlib.sha256(path.read_bytes()).hexdigest() for path in sorted(set(paths))}


def main():
    import argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--android',action='store_true')
    parser.add_argument('--candidate',action='store_true',help='Collect all software failures once and still attempt an inspection APK; write candidate-report.json and return nonzero if any gate fails')
    parser.add_argument('--existing-apk',action='store_true',help='Inspect the unchanged APK from pre-review-build.json after running software checks')
    parser.add_argument('--collect-failures',action='store_true',help='Run all software gates against --android --existing-apk, collecting failures without rebuilding or claiming a fresh APK')
    parser.add_argument('--package-only',action='store_true',help='Build and inspect the Android APK only; reuse separately completed software checks')
    parser.add_argument('--defer-package',action='store_true',help='Build a fresh Android APK only after every software gate passes; default remains APK first')
    parser.add_argument('--private-voice',action='store_true',help='Require the authorized private OpenAI configuration in the Android APK')
    parser.add_argument('--selection-root',type=Path,help='Materialized selection output containing packages, archives and their receipts (or RERUN_XR_SELECTION_ROOT)')
    parser.add_argument('--python-repair-coverage',type=Path,help='Consume retained completed Python-suite evidence plus explicit exact-input targeted repairs')
    parser.add_argument('--locales',default='en',help='Comma-separated UI locales to verify (English required by default; Chinese is opt-in)')
    parser.add_argument('--checks',default='localization,renders,windows,menu-depth,usability,onboarding,review-encoder',help='Comma-separated check groups')
    args=parser.parse_args()
    private_mode='1' if args.private_voice else os.environ.get('RERUN_XR_PRIVATE_OPENAI','0')
    if private_mode not in {'0','1'}:parser.error('RERUN_XR_PRIVATE_OPENAI must be 0 or 1')
    if args.private_voice and not (args.android or args.package_only):parser.error('--private-voice requires Android packaging')
    os.environ['RERUN_XR_PRIVATE_OPENAI']=private_mode
    if not set(args.locales.split(',')) <= {'en','zh-Hans'}:parser.error('Supported UI locales: en,zh-Hans')
    args.android=args.android or args.package_only
    if args.existing_apk and not args.android:parser.error("--existing-apk requires --android")
    if args.candidate and (not args.android or args.package_only or args.existing_apk):parser.error('--candidate requires --android and a fresh build with software checks')
    if args.collect_failures and (not args.android or not args.existing_apk or args.package_only or args.candidate):parser.error('--collect-failures requires --android --existing-apk with software checks; it cannot be combined with --candidate or --package-only')
    if args.defer_package and (not args.android or args.existing_apk or args.package_only):parser.error('--defer-package requires a fresh --android build with software checks; it cannot be combined with --existing-apk or --package-only')
    collect_failures=args.candidate or args.collect_failures
    # Existing-APK qualification validates immutable shipped assets; it must not prepare them.
    os.environ['RERUN_XR_VERIFY_EXISTING_APK']='1' if args.existing_apk else '0'
    unknown=set(args.checks.split(","))-{"localization","renders","windows","menu-depth","usability","onboarding","review-encoder"}
    if unknown:parser.error("Unknown check groups: "+",".join(sorted(unknown)))
    root=Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    selection_root=Path(args.selection_root or os.environ.get('RERUN_XR_SELECTION_ROOT',root/'Builds/selection-six-integration')).resolve()
    import json
    configuration=json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text())
    editor=root/'Applications/Unity'/configuration['unity_version']/'Unity.app/Contents/MacOS/Unity'
    import importlib.util
    if args.android and importlib.util.find_spec('websockets') is None:
        python=root/'Caches/python/rgbd-verification/bin/python'
        if not python.is_file():raise RuntimeError('Android verification requires the installed websocket-enabled verification Python')
        print('Using installed verification Python for Android source guards',flush=True)
        return subprocess.call([str(python),__file__,*sys.argv[1:]])
    if args.android:
        # Materialize the verified native runtime before hashing final APK inputs.
        subprocess.run([sys.executable,'scripts/prepare-local-speech.py'],check=True)
    subprocess.run([sys.executable,'scripts/prepare-authored-narration.py','--verify'],check=True)
    subprocess.run([sys.executable,'scripts/prepare-assistant-knowledge.py'],check=True)
    output=Path(os.environ['RERUN_XR_BUILDS'])/'ui-audit'
    output.mkdir(parents=True,exist_ok=True)
    gates=GateCollector(output,collect_failures,existing_apk=args.existing_apk)
    gi_cache=Path(os.environ.get('RERUN_XR_GI_CACHE',root/'Caches/UnityGI')).resolve()
    gi_cache.relative_to(root.resolve());gi_cache.mkdir(parents=True,exist_ok=True)
    def unity_command(*parts):return [str(editor),'-giCustomCacheLocation',str(gi_cache),*parts]
    if args.android and private_mode=='1':
        verified=gates.check('private-voice-source',lambda:subprocess.run([sys.executable,'scripts/verify-private-review-key.py','--output',str(output/'private-voice-source.json')],check=True),phase='credential')
        if collect_failures and verified is False:
            gates.finish(output/'android/audio/rerun-xr-replay.apk');return 1
    if not args.package_only and not args.existing_apk:
        gates.run('localization-prepare',unity_command('-batchmode','-quit','-projectPath','clients/unity','-buildTarget','Android','-executeMethod','RerunXR.Spikes.Editor.UiLocalizationVerification.Prepare','-logFile',str(output/'localization-prepare.log')),check=True,timeout=180,log=output/'localization-prepare.log')
    initial_source=source_identity()
    def qualify_android():
        import importlib.util
        import shutil
        spec=importlib.util.spec_from_file_location('ui_build_snapshot','scripts/verify-image-owners.py')
        helpers=importlib.util.module_from_spec(spec);spec.loader.exec_module(helpers)
        project=Path('clients/unity').resolve();backup=output/'build-source-backup'
        prebuild_receipt=None
        inventory=None if args.existing_apk else helpers.snapshot(project,backup)
        environment=dict(os.environ,RERUN_XR_BUILD_OUTPUT=str(output/'android'))
        log=output/'android.log'
        try:
            if args.existing_apk:
                prebuild_receipt=json.loads((output/'pre-review-build.json').read_text());log=Path(prebuild_receipt['build_log'])
                receipt_apk=Path(prebuild_receipt['apk']);assert receipt_apk.resolve()==(output/'android/audio/rerun-xr-replay.apk').resolve(), 'Pre-review receipt points to a different APK'
                assert hashlib.sha256(receipt_apk.read_bytes()).hexdigest()==prebuild_receipt['apk_sha256'], 'Pre-review APK changed'
                media_spec=importlib.util.spec_from_file_location('ui_runtime_identity','scripts/create-review.py');media=importlib.util.module_from_spec(media_spec);media_spec.loader.exec_module(media)
                assert media.runtime_identity(project)==prebuild_receipt['runtime_identity'], 'Runtime changed since the pre-review APK was built'
                assert prebuild_receipt['source_restoration']['original_files_preserved'], 'Pre-review build modified source files'
            else:
                result=subprocess.run(unity_command('-batchmode','-quit','-projectPath',str(project),'-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid','-logFile',str(log)),env=environment,timeout=1800)
                if result.returncode:raise subprocess.CalledProcessError(result.returncode,result.args)
            require_clean_unity_log(log)
            if 'RERUN_XR_ANDROID_INPUT_CONFIG hand_joints=true hand_interaction=true eye_gaze=true' not in log.read_text(errors='replace'):
                raise RuntimeError('Android build did not attest hand tracking, hand interaction and eye gaze')
            apk=output/'android/audio/rerun-xr-replay.apk'
            gates.apk_build_completed=not args.existing_apk and apk.is_file()
            gates.save()  # Publish artifact availability while software qualification is pending.
            if private_mode=='1':
                subprocess.run([sys.executable,'scripts/verify-private-review-key.py','--apk',str(apk),'--build-log',str(log),'--output',str(output/'private-voice-package.json')],check=True)
                live_report=output/'private-voice-live.json'
                resources=Path('clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/AssistantKnowledge').resolve()
                subprocess.run(['dotnet','run','--project','clients/dotnet/RerunXRClient.Tests','--artifacts-path',str(output.parent/'ui-audit-dotnet'),'--','assistant-standalone-live',str(resources),str(live_report)],check=True,timeout=1200)
                live=json.loads(live_report.read_text())
                assert live.get('result')=='passed','Private voice live provider qualification failed'
                live['apk_sha256']=hashlib.sha256(apk.read_bytes()).hexdigest()
                live['packaged_credential_verified']=True
                live_report.write_text(json.dumps(live,indent=2)+'\n')
            else:
                subprocess.run([sys.executable,'scripts/verify-public-apk.py','--apk',str(apk)],check=True)
            subprocess.run([sys.executable,'scripts/verify-audio-package.py','--apk',str(apk),'--build-log',str(log)],check=True)
            subprocess.run([sys.executable,'scripts/verify-apk-size.py','--apk',str(apk)],check=True)
            subprocess.run([sys.executable,'scripts/verify-speech-package.py','--apk',str(apk),'--output',str(output/'speech-package.json')],check=True)
            with (output/'bundled-apk.json').open('w') as receipt:
                subprocess.run([sys.executable,'scripts/integrate-selection.py','verify-apk','--apk',str(apk),'--output',str(selection_root)],check=True,stdout=receipt)
            import zipfile
            with zipfile.ZipFile(apk) as package:
                metadata=package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
                for name in (b'PlaybackLoop\0',b'UiButton\0',b'ScaleDetent\0',b'DerivedPosePlot\0',b'PanelDescription\0',b'OnboardingController\0',b'StartupArtwork\0',b'TutorialSilhouette\0',b'RadialHoverFeedback\0',b'PanelReveal\0',b'NarrativeScreen\0',b'ExampleModelResource\0',b'ExampleHero\0',b'ExampleIntroductionController\0',b'FeatureAnnotation\0',b'IllustratedDocument\0',b'NarrativeBackdropFeature\0',b'NarrativeBrushVolume\0'):
                    if name not in metadata:raise RuntimeError('New UI type missing from Android package: '+repr(name))
        finally:
            if log.is_file() and unity_log_errors(log.read_text(errors='replace')):gates.compile_failed=True
            restoration=(prebuild_receipt or {}).get("source_restoration",{"original_files_preserved":True,"existing_apk_receipt_unavailable":True}) if args.existing_apk else helpers.restore(project,backup,inventory)
            (output/"source-restoration.json").write_text(json.dumps(restoration,indent=2))
            if not restoration["original_files_preserved"]:raise RuntimeError("Unity sources changed during the build; rerun verification on the final source")
        gates.apk_checks_passed=True
    if args.android and not args.defer_package:
        if collect_failures and gates.compile_failed:
            gates.rows.append({'name':'android-package','phase':'apk','result':'blocked','reason':'Unity compiler errors prevent building a fresh APK'});gates.save()
        else:gates.check('android-package',qualify_android,phase='apk',log=output/'android.log')
    if not args.package_only:
        unit_environment=dict(os.environ,RERUN_XR_PACKAGE_TEST_ROOT=str(output/'package-tests'),RERUN_XR_AUDIO_WORKER_SOURCE=str(Path('server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs').resolve()))
        python_check=[sys.executable,'scripts/python-unit-receipt.py','--receipt',str(output.parent/'python-unit-tests.json')]
        if args.python_repair_coverage:python_check+=['--repair-coverage',str(args.python_repair_coverage)]
        gates.run('python-unit-tests',python_check,env=unit_environment,check=True)
        gates.run('managed-loop-policy',['dotnet','run','--project','clients/dotnet/RerunXRClient.Tests','--artifacts-path',str(output.parent/'ui-audit-dotnet'),'--','loop-only'],check=True)
        if 'review-encoder' in args.checks.split(','):
            log=output/'review-encoder.log'
            encoder_passed=gates.run('review-encoder',unity_command('-batchmode','-quit','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.ReviewFrameEncoderVerification.Run','-logFile',str(log)),check=True,timeout=180,log=log)
            if encoder_passed:
                def encoder_receipt():
                    assert 'RERUN_XR_REVIEW_ENCODER_VERIFICATION passed' in log.read_text(), 'Review encoder verification did not finish'
                    encoder_inputs=[Path('clients/unity/Assets/RerunXRUnityClient/Editor')/(name+suffix)
                        for name in ('ReviewFrameEncoder','ReviewFrameEncoderVerification','ReviewCaptureClock') for suffix in ('.cs','.cs.meta')]
                    (output/'review-encoder.json').write_text(json.dumps({'result':'passed','log':str(log),
                        'source_files':{str(path):hashlib.sha256(path.read_bytes()).hexdigest() for path in encoder_inputs},
                        'bounded_queue_including_active_write':True,'producer_not_blocked_by_pipe':True,
                        'ordered_drain_and_eof':True,'encoder_failure_rejected':True,'presentation_clock_admitted_before_update':True,'physical_headset_verified':False},indent=2)+'\n')
                gates.check('review-encoder-receipt',encoder_receipt,log=log)
        for locale in args.locales.split(','):
            locale_output=output/locale;locale_output.mkdir(parents=True,exist_ok=True)
            locale_environment=dict(os.environ,RERUN_XR_UI_LANGUAGE=locale,RERUN_XR_BUILDS=str(output/locale))
            synchronous=[name for name in ('localization','renders','windows','menu-depth','usability') if name in args.checks.split(',')]
            if synchronous:
                log=locale_output/'synchronous.log';report=locale_output/'synchronous.json'
                batch_environment=dict(locale_environment,RERUN_XR_UI_BATCH_CHECKS=','.join(synchronous),RERUN_XR_UI_BATCH_OUTPUT=str(report.resolve()))
                command=unity_command('-batchmode','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.UiSynchronousVerificationBatch.Run','-logFile',str(log))
                gates.check(locale+'/synchronous-batch',lambda:run_unity_batch(gates,command,names=[locale+'/'+name for name in synchronous],report=report,log=log,environment=batch_environment),log=log)
            if 'onboarding' in args.checks.split(','):
                for name,method in [('onboarding','Run'),('onboarding-small-scale','RunSmallScale'),('onboarding-skip','RunSkip')]:
                    log=locale_output/(name+'.log')
                    gates.run(locale+'/'+name,unity_command('-batchmode','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.OnboardingVerification.'+method,'-logFile',str(log)),env=locale_environment,timeout=900,log=log)
        if args.android:
            examples=selection_root/'packages'
            environment=dict(os.environ,RERUN_XR_UI_EXAMPLE_ROOT=str(examples),RERUN_XR_TEST_PACKAGE=str(examples/'openneuro-mri'),RERUN_XR_MRI_RETURN_PACKAGE=str(examples/'go2-moving'),RERUN_XR_MRI_VERIFY_OUTPUT=str(output/'mri-drag'),RERUN_XR_VOLUME_VERIFY_OUTPUT=str(output/'volume-rendering'))
            gates.run('prepared-package',['dotnet','run','--project','clients/dotnet/RerunXRClient.Tests','--artifacts-path',str(output.parent/'ui-audit-dotnet'),'--','package-prepared',str(examples/'go2-moving')],check=True)
            gates.run('example-loading',[sys.executable,'scripts/verify-example-loading.py','--selection-root',str(selection_root)],check=True)
            for name,method in [
                ('motion-replay','RerunXR.Spikes.Editor.MotionReplayVerification.Run'),
                ('hmd-layout','RerunXR.Spikes.Editor.HmdLayoutVerification.Run'),
                ('panel-grab','RerunXR.Spikes.Editor.PanelGrabVerification.Run'),
                ('pin-controls','RerunXR.Spikes.Editor.RecordedPinControlsVerification.Run'),
                ('narrative-cloud','RerunXR.Presentation.Editor.NarrativeCloudVerification.Run'),
                ('circle-rendering','RerunXR.Presentation.Editor.WorkspaceCircleRenderingVerification.Run'),
                ('pick-rendering','RerunXR.Presentation.Editor.PickRenderingVerification.VerifyAndExit'),
                ('volume-rendering','RerunXR.Presentation.Editor.VolumeRenderingVerification.Run'),
                ('mri-drag','RerunXR.Spikes.Editor.MriLocalReplayVerification.Run'),
                ('original-examples','RerunXR.Spikes.Editor.UiExamplesReplayVerification.Run'),
                ('assistant-exploration','RerunXR.Spikes.Editor.AssistantSourceExplorationVerification.Run'),
                ('high-speed-replay','RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run')]:
                log=output/(name+'.log')
                command=unity_command('-batchmode',*(['-quit'] if name in {'hmd-layout','panel-grab'} else []),'-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method,'-logFile',str(log))
                gates.run(name,command,env=environment,timeout=1200 if name=='assistant-exploration' else 900,log=log)
    if args.defer_package:
        if gates.failed or gates.compile_failed:
            gates.rows.append({'name':'android-package','phase':'apk','result':'blocked','reason':'Deferred packaging requires every software gate to pass'});gates.save()
        else:gates.check('android-package',qualify_android,phase='apk',log=output/'android.log')
    final_source=source_identity()
    changed=sorted(path for path in initial_source.keys()|final_source.keys() if initial_source.get(path)!=final_source.get(path))
    bound_apk=output/'android/audio/rerun-xr-replay.apk'
    apk_sources_verified=args.android and gates.apk_checks_passed and not changed
    (output/'source-identity.json').write_text(json.dumps({'unchanged':not changed,'changed_files':changed,'files':final_source,'selection_root':str(selection_root),'build_profile':'private-voice' if private_mode=='1' else 'public','scope':'existing-apk-qualification' if args.collect_failures else 'candidate-inspection' if args.candidate else 'android-package-only' if args.package_only else args.checks,'candidate_mode':args.candidate,'collect_failures':collect_failures,'software_checks_reused':args.package_only,'existing_apk_reused':args.existing_apk,'deferred_packaging':args.defer_package,'apk_sha256':hashlib.sha256(bound_apk.read_bytes()).hexdigest() if apk_sources_verified else None,'apk_runtime_sources_verified':apk_sources_verified},indent=2))
    def stable_sources():
        if changed:raise RuntimeError('UI sources changed during verification: '+', '.join(changed))
    gates.check('source-stability',stable_sources,phase='source')
    if collect_failures:
        gates.finish(output/'android/audio/rerun-xr-replay.apk')
        print('EXISTING APK QUALIFICATION:' if args.existing_apk else 'CANDIDATE:', 'failed checks; inspect candidate-report.json' if gates.failed else 'all requested checks passed', '; evidence:',output)
        return 1 if gates.failed else 0
    print('PASS:', 'Android package only (software checks completed separately)' if args.package_only else args.checks+(' + Android package' if args.android else ''), '; evidence:',output)
    return 0
if __name__=='__main__':
    sys.exit(main())
