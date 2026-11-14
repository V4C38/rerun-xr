#!/usr/bin/env python3
"""Run production Unity UI renders and window interactions through scripts/dev run."""
import os
from pathlib import Path
import subprocess
import sys
import hashlib
import re


def unity_log_errors(text):
    """Compiler failures can be logged even when a Unity batch process exits zero."""
    pattern=re.compile(r'\b(?:shader|compute shader)(?: compiler)? error in\b|\berror\s+CS\d{4}\b|\binternal error communicating with the shader compiler\b',re.IGNORECASE)
    return [line for line in text.splitlines() if pattern.search(line)]


def require_clean_unity_log(path):
    failures=unity_log_errors(path.read_text(errors='replace'))
    if failures:raise RuntimeError('Unity compilation failed in '+str(path)+':\n'+'\n'.join(failures[:8]))

def source_identity():
    roots=[Path('clients/unity/Assets/RerunXRUnityClient'),Path('clients/unity/Packages/com.rerunxr.client/Runtime'),Path('clients/dotnet/RerunXRClient.Tests')]
    paths=[path for root in roots for path in root.rglob('*') if path.is_file() and not any(part in {'bin','obj'} for part in path.parts) and ('Resources' in path.parts or 'Settings' in path.parts or path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc','.asmdef'} or path.name.endswith(('.cs.meta','.shader.meta','.compute.meta','.java.txt')))]
    speech = Path('clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib')
    paths += [path for path in speech.rglob('*') if path.is_file()]
    for name in ('rerunxr-sherpa.aar', 'rerunxr-onnxruntime.aar'):
        speech_runtime = Path('clients/unity/Assets/Plugins/Android') / name
        if speech_runtime.is_file(): paths.append(speech_runtime)
    paths += [Path(__file__),Path('tests/test_playback_loop_ui.py'),Path('tests/test_onboarding_assets.py'),Path('tests/test_ui_localization.py'),Path('tests/test_data_credits.py'),Path('scripts/prepare-onboarding-assets.py'),Path('scripts/prepare-go2-model.py'),Path('scripts/prepare-local-speech.py'),Path('scripts/verify-speech-package.py'),Path('scripts/verify-private-review-key.py'),Path('scripts/verify-private-voice-device.py'),Path('tests/test_private_voice_build.py'),Path('tests/test_ui_unity_log_failures.py'),Path('scripts/prepare-authored-narration.py'),Path('scripts/prepare-assistant-knowledge.py'),Path('scripts/verify-local-assistant-knowledge.py'),Path('assistant/semantic/mobile.py'),Path('assistant/semantic/bundled-local-inputs.json')]
    return {str(path):hashlib.sha256(path.read_bytes()).hexdigest() for path in sorted(set(paths))}


def main():
    import argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--android',action='store_true')
    parser.add_argument('--existing-apk',action='store_true',help='Inspect the unchanged APK from pre-review-build.json after running software checks')
    parser.add_argument('--package-only',action='store_true',help='Build and inspect the Android APK only; reuse separately completed software checks')
    parser.add_argument('--private-voice',action='store_true',help='Require the authorized private OpenAI configuration in the Android APK')
    parser.add_argument('--selection-root',type=Path,help='Materialized selection output containing packages, archives and their receipts (or RERUN_XR_SELECTION_ROOT)')
    parser.add_argument('--locales',default='en,zh-Hans',help='Comma-separated UI locales to verify')
    parser.add_argument('--checks',default='localization,renders,windows,menu-depth,usability,onboarding,review-encoder',help='Comma-separated check groups')
    args=parser.parse_args()
    private_mode='1' if args.private_voice else os.environ.get('RERUN_XR_PRIVATE_OPENAI','0')
    if private_mode not in {'0','1'}:parser.error('RERUN_XR_PRIVATE_OPENAI must be 0 or 1')
    if args.private_voice and not (args.android or args.package_only):parser.error('--private-voice requires Android packaging')
    os.environ['RERUN_XR_PRIVATE_OPENAI']=private_mode
    if not set(args.locales.split(',')) <= {'en','zh-Hans'}:parser.error('Supported UI locales: en,zh-Hans')
    args.android=args.android or args.package_only
    if args.existing_apk and not args.android:parser.error("--existing-apk requires --android")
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
    if args.android and private_mode=='1':
        subprocess.run([sys.executable,'scripts/verify-private-review-key.py','--output',str(output/'private-voice-source.json')],check=True)
    if not args.package_only:
        subprocess.run([str(editor),'-batchmode','-quit','-projectPath','clients/unity','-buildTarget','Android','-executeMethod','RerunXR.Spikes.Editor.UiLocalizationVerification.Prepare','-logFile',str(output/'localization-prepare.log')],check=True,timeout=180)
        require_clean_unity_log(output/'localization-prepare.log')
    initial_source=source_identity()
    if not args.package_only:
        unit_environment=dict(os.environ,RERUN_XR_PACKAGE_TEST_ROOT=str(output/'package-tests'),RERUN_XR_AUDIO_WORKER_SOURCE=str(Path('server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs').resolve()))
        subprocess.run([sys.executable,'-m','unittest','discover','-s','tests'],env=unit_environment,check=True)
        subprocess.run(['dotnet','run','--project','clients/dotnet/RerunXRClient.Tests','--artifacts-path',str(output.parent/'ui-audit-dotnet'),'--','loop-only'],check=True)
        if 'review-encoder' in args.checks.split(','):
            log=output/'review-encoder.log'
            subprocess.run([str(editor),'-batchmode','-quit','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.ReviewFrameEncoderVerification.Run','-logFile',str(log)],check=True,timeout=180)
            require_clean_unity_log(log)
            assert 'RERUN_XR_REVIEW_ENCODER_VERIFICATION passed' in log.read_text(), 'Review encoder verification did not finish'
            encoder_inputs=[Path('clients/unity/Assets/RerunXRUnityClient/Editor')/(name+suffix)
                for name in ('ReviewFrameEncoder','ReviewFrameEncoderVerification','ReviewCaptureClock') for suffix in ('.cs','.cs.meta')]
            (output/'review-encoder.json').write_text(json.dumps({'result':'passed','log':str(log),
                'source_files':{str(path):hashlib.sha256(path.read_bytes()).hexdigest() for path in encoder_inputs},
                'bounded_queue_including_active_write':True,'producer_not_blocked_by_pipe':True,
                'ordered_drain_and_eof':True,'encoder_failure_rejected':True,'presentation_clock_admitted_before_update':True,'physical_headset_verified':False},indent=2)+'\n')
        for locale in args.locales.split(','):
            locale_output=output/locale;locale_output.mkdir(parents=True,exist_ok=True)
            locale_environment=dict(os.environ,RERUN_XR_UI_LANGUAGE=locale,RERUN_XR_BUILDS=str(output/locale))
            for name,entry in [('localization','UiLocalizationVerification'),('renders','UiAuditVerification'),('windows','PanelWindowVerification'),('menu-depth','MenuDepthVerification'),('usability','UsabilityLayoutVerification')]:
                if name not in args.checks.split(','):continue
                command=[str(editor),'-batchmode','-quit','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.'+entry+'.Run','-logFile',str(locale_output/(name+'.log'))]
                result=subprocess.run(command,env=locale_environment,timeout=900)
                if result.returncode:
                    print((locale_output/(name+'.log')).read_text()[-12000:])
                    return result.returncode
                require_clean_unity_log(locale_output/(name+'.log'))
            if 'onboarding' in args.checks.split(','):
                for name,method in [('onboarding','Run'),('onboarding-small-scale','RunSmallScale'),('onboarding-skip','RunSkip')]:
                    log=locale_output/(name+'.log')
                    result=subprocess.run([str(editor),'-batchmode','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.OnboardingVerification.'+method,'-logFile',str(log)],env=locale_environment,timeout=900)
                    if result.returncode:
                        print(log.read_text()[-12000:]);return result.returncode
                    require_clean_unity_log(log)
        if args.android:
            examples=selection_root/'packages'
            environment=dict(os.environ,RERUN_XR_UI_EXAMPLE_ROOT=str(examples),RERUN_XR_TEST_PACKAGE=str(examples/'openneuro-mri'),RERUN_XR_MRI_RETURN_PACKAGE=str(examples/'go2-moving'),RERUN_XR_MRI_VERIFY_OUTPUT=str(output/'mri-drag'),RERUN_XR_VOLUME_VERIFY_OUTPUT=str(output/'volume-rendering'))
            subprocess.run(['dotnet','run','--project','clients/dotnet/RerunXRClient.Tests','--artifacts-path',str(output.parent/'ui-audit-dotnet'),'--','package-prepared',str(examples/'go2-moving')],check=True)
            for name,method in [
                ('hmd-layout','RerunXR.Spikes.Editor.HmdLayoutVerification.Run'),
                ('panel-grab','RerunXR.Spikes.Editor.PanelGrabVerification.Run'),
                ('narrative-cloud','RerunXR.Presentation.Editor.NarrativeCloudVerification.Run'),
                ('circle-rendering','RerunXR.Presentation.Editor.WorkspaceCircleRenderingVerification.Run'),
                ('pick-rendering','RerunXR.Presentation.Editor.PickRenderingVerification.VerifyAndExit'),
                ('volume-rendering','RerunXR.Presentation.Editor.VolumeRenderingVerification.Run'),
                ('mri-drag','RerunXR.Spikes.Editor.MriLocalReplayVerification.Run'),
                ('original-examples','RerunXR.Spikes.Editor.UiExamplesReplayVerification.Run'),
                ('high-speed-replay','RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run')]:
                log=output/(name+'.log')
                command=[str(editor),'-batchmode','-projectPath','clients/unity','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method,'-logFile',str(log)]
                if name in {'hmd-layout','panel-grab'}:command.insert(2,'-quit')
                result=subprocess.run(command,env=environment,timeout=900)
                if result.returncode:
                    print(log.read_text()[-12000:]);return result.returncode
                require_clean_unity_log(log)
    if args.android:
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
                result=subprocess.run([str(editor),'-batchmode','-quit','-projectPath',str(project),'-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid','-logFile',str(log)],env=environment,timeout=1800)
                if result.returncode:return result.returncode
            require_clean_unity_log(log)
            apk=output/'android/audio/rerun-xr-replay.apk'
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
            restoration=(prebuild_receipt or {}).get("source_restoration",{"original_files_preserved":True,"existing_apk_receipt_unavailable":True}) if args.existing_apk else helpers.restore(project,backup,inventory)
            (output/"source-restoration.json").write_text(json.dumps(restoration,indent=2))
            if not restoration["original_files_preserved"]:raise RuntimeError("Unity sources changed during the build; rerun verification on the final source")
    final_source=source_identity()
    changed=sorted(path for path in initial_source.keys()|final_source.keys() if initial_source.get(path)!=final_source.get(path))
    (output/'source-identity.json').write_text(json.dumps({'unchanged':not changed,'changed_files':changed,'files':final_source,'selection_root':str(selection_root),'build_profile':'private-voice' if private_mode=='1' else 'public','scope':'android-package-only' if args.package_only else args.checks,'software_checks_reused':args.package_only,'existing_apk_reused':args.existing_apk},indent=2))
    if changed:raise RuntimeError('UI sources changed during verification: '+', '.join(changed))
    print('PASS:', 'Android package only (software checks completed separately)' if args.package_only else args.checks+(' + Android package' if args.android else ''), '; evidence:',output)
    return 0
if __name__=='__main__':
    sys.exit(main())
