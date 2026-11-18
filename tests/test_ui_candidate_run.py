"""Inspection candidates collect independent failures without disguising a failed gate."""
import contextlib
import importlib.abc
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('candidate_ui',ROOT/'scripts/verify-ui.py')
ui=importlib.util.module_from_spec(spec);spec.loader.exec_module(ui)


class SnapshotFixture(importlib.abc.Loader):
    def create_module(self,spec):return None
    def exec_module(self,module):
        module.snapshot=lambda project,backup:set()
        module.restore=lambda project,backup,inventory:{'original_files_preserved':True}


class CandidateUiTests(unittest.TestCase):
    def invoke(self,candidate=True,compile_error=False,restore_ok=True,private_guard_ok=True,build_failure=False,android=True,fail_render=True,existing_apk=False,collect_failures=False,defer_package=False,attest_input=True):
        with tempfile.TemporaryDirectory(prefix='rerunxr-candidate-harness-') as directory:
            root=Path(directory).resolve();builds=root/'Builds';builds.mkdir()
            config=root/'.config/rerun-xr/workspace.json';config.parent.mkdir(parents=True)
            config.write_text(json.dumps({'unity_version':'fixture'}))
            if build_failure:
                previous=builds/'ui-audit/android/audio/rerun-xr-replay.apk';previous.parent.mkdir(parents=True)
                previous.write_bytes(b'previous-validated-apk-fixture')
            calls=[];self.invocations=[];real_spec=importlib.util.spec_from_file_location
            def load_spec(name,path):
                if name=='ui_runtime_identity':
                    class IdentityLoader(importlib.abc.Loader):
                        def create_module(self,spec):return None
                        def exec_module(self,module):module.runtime_identity=lambda project:{'fixture':'same-runtime'}
                    return importlib.util.spec_from_loader(name,IdentityLoader())
                if name!='ui_build_snapshot':return real_spec(name,path)
                class Loader(SnapshotFixture):
                    def exec_module(self,module):
                        super().exec_module(module)
                        module.restore=lambda *args:{'original_files_preserved':restore_ok}
                return importlib.util.spec_from_loader(name,Loader())
            def run(command,**kwargs):
                command=list(map(str,command));calls.append(command);self.invocations.append((command,kwargs.get('timeout')));code=0
                if '-executeMethod' in command:
                    self.assertIn('-giCustomCacheLocation',command)
                    cache=Path(command[command.index('-giCustomCacheLocation')+1]);cache.relative_to(root)
                    method=command[command.index('-executeMethod')+1]
                    log=Path(command[command.index('-logFile')+1]);log.parent.mkdir(parents=True,exist_ok=True)
                    log.write_text('error CS0246: fixture compile error' if compile_error else 'Fixture verification passed')
                    if method.endswith('UiAuditVerification.Run') and fail_render:code=1
                    if method.endswith('UiSynchronousVerificationBatch.Run'):
                        environment=kwargs['env'];names=environment['RERUN_XR_UI_BATCH_CHECKS'].split(',')
                        rows=[{'name':name,'result':'failed' if name=='renders' and fail_render else 'passed','seconds':.1} for name in names]
                        code=1 if any(row['result']=='failed' for row in rows) else 0
                        Path(environment['RERUN_XR_UI_BATCH_OUTPUT']).write_text(json.dumps({'schema':1,'result':'failed' if code else 'passed','checks':rows}))
                    if method.endswith('WalkingSkeletonBuild.AudioAndroid'):
                        if not compile_error and attest_input:
                            with log.open('a') as handle:
                                handle.write('\nRERUN_XR_ANDROID_INPUT_CONFIG hand_joints=true hand_interaction=true eye_gaze=true\n')
                        if build_failure:return subprocess.CompletedProcess(command,9)
                        apk=builds/'ui-audit/android/audio/rerun-xr-replay.apk';apk.parent.mkdir(parents=True,exist_ok=True)
                        roots=[ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime',ROOT/'clients/unity/Packages/com.rerunxr.client/Runtime']
                        names=[p.stem.encode() for source in roots for p in source.rglob('*.cs')]
                        with zipfile.ZipFile(apk,'w') as archive:
                            archive.writestr('assets/bin/Data/Managed/Metadata/global-metadata.dat',b'\0'.join(names)+b'\0')
                if 'scripts/verify-private-review-key.py' in command and '--apk' not in command and not private_guard_ok:code=1
                if 'stdout' in kwargs:kwargs['stdout'].write('{"result":"passed"}')
                if code and kwargs.get('check'):raise subprocess.CalledProcessError(code,command)
                return subprocess.CompletedProcess(command,code)
            if existing_apk:
                apk=builds/'ui-audit/android/audio/rerun-xr-replay.apk';apk.parent.mkdir(parents=True,exist_ok=True)
                roots=[ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime',ROOT/'clients/unity/Packages/com.rerunxr.client/Runtime']
                names=[p.stem.encode() for source in roots for p in source.rglob('*.cs')]
                with zipfile.ZipFile(apk,'w') as archive:archive.writestr('assets/bin/Data/Managed/Metadata/global-metadata.dat',b'\0'.join(names)+b'\0')
                build_log=builds/'ui-audit/existing-build.log';build_log.write_text('Original qualified build\nRERUN_XR_ANDROID_INPUT_CONFIG hand_joints=true hand_interaction=true eye_gaze=true\n')
                import hashlib
                (builds/'ui-audit/pre-review-build.json').write_text(json.dumps({'apk':str(apk),'apk_sha256':hashlib.sha256(apk.read_bytes()).hexdigest(),'build_log':str(build_log),'runtime_identity':{'fixture':'same-runtime'},'source_restoration':{'original_files_preserved':True}}))
            argv=['verify-ui.py','--checks','localization,renders']
            if android:argv.append('--android')
            if candidate:argv.append('--candidate')
            if existing_apk:argv.append('--existing-apk')
            if collect_failures:argv.append('--collect-failures')
            if defer_package:argv.append('--defer-package')
            if not private_guard_ok:argv.append('--private-voice')
            env={'RERUN_XR_DEVELOPMENT_ROOT':str(root),'RERUN_XR_BUILDS':str(builds),'RERUN_XR_PRIVATE_OPENAI':'0','RERUN_XR_GI_CACHE':str(root/'Caches/UnityGI')}
            with patch.dict(os.environ,env),patch.object(Path,'home',return_value=root),patch.object(sys,'argv',argv),patch.object(ui,'source_identity',return_value={'fixture':'unchanged'}),patch.object(subprocess,'run',side_effect=run),patch.object(importlib.util,'find_spec',return_value=object()),patch.object(importlib.util,'spec_from_file_location',side_effect=load_spec),contextlib.redirect_stdout(io.StringIO()):
                try:result=ui.main()
                except subprocess.CalledProcessError:result='strict-failure'
            report=builds/'ui-audit/candidate-report.json'
            source=builds/'ui-audit/source-identity.json';self.last_source_receipt=json.loads(source.read_text()) if source.exists() else None
            return result,json.loads(report.read_text()) if report.exists() else None,calls

    def test_candidate_builds_apk_first_and_collects_later_runtime_failure(self):
        result,report,calls=self.invoke()
        self.assertEqual(result,1)
        checks={row['name']:row['result'] for row in report['checks']}
        self.assertEqual(checks['en/renders'],'failed')
        self.assertFalse(any(name.startswith('zh-Hans/') for name in checks))
        self.assertEqual(checks['high-speed-replay'],'passed')
        self.assertEqual(checks['android-package'],'passed')
        self.assertTrue(report['apk']['exists'])
        self.assertTrue(report['apk']['build_completed'])
        self.assertTrue(report['apk']['package_checks_passed'])
        self.assertFalse(report['qualified'])
        self.assertFalse(report['software_passed'])
        self.assertEqual(self.last_source_receipt['apk_sha256'],report['apk']['sha256'])
        self.assertTrue(self.last_source_receipt['apk_runtime_sources_verified'])
        self.assertEqual(sum('RerunXR.Spikes.Editor.UiSynchronousVerificationBatch.Run' in c for c in calls),1)
        build=next(i for i,c in enumerate(calls) if 'RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid' in c)
        scenario=next(i for i,c in enumerate(calls) if 'RerunXR.Spikes.Editor.UiSynchronousVerificationBatch.Run' in c)
        self.assertLess(build,scenario)
        order=[next(i for i,command in enumerate(calls) if method in command) for method in ('RerunXR.Spikes.Editor.UiExamplesReplayVerification.Run','RerunXR.Spikes.Editor.AssistantSourceExplorationVerification.Run','RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run')]
        self.assertEqual(order,sorted(order))
        command,timeout=next(item for item in self.invocations if 'RerunXR.Spikes.Editor.AssistantSourceExplorationVerification.Run' in item[0])
        self.assertEqual(timeout,1200);self.assertNotIn('-quit',command)

    def test_strict_mode_builds_first_then_stops_before_later_failed_groups(self):
        result,report,calls=self.invoke(candidate=False)
        self.assertEqual(result,'strict-failure');self.assertIsNone(report)
        self.assertFalse(any('RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run' in c for c in calls))
        self.assertTrue(any('RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid' in c for c in calls))

    def test_compilation_failure_blocks_repeated_unity_launches_and_fresh_apk(self):
        result,report,calls=self.invoke(compile_error=True)
        self.assertEqual(result,1);self.assertFalse(report['apk']['build_completed'])
        self.assertEqual(sum('-executeMethod' in c for c in calls),1)
        self.assertTrue(any(row['name']=='android-package' and row['result']=='blocked' for row in report['checks']))
        self.assertTrue(any(row['name']=='managed-loop-policy' and row['result']=='passed' for row in report['checks']))

    def test_candidate_preserves_source_restoration_failure(self):
        result,report,calls=self.invoke(restore_ok=False)
        self.assertEqual(result,1)
        apk_check=next(row for row in report['checks'] if row['name']=='android-package')
        self.assertEqual(apk_check['result'],'failed')
        self.assertIn('Unity sources changed',apk_check['error'])
        self.assertTrue(report['apk']['build_completed']);self.assertFalse(report['apk']['package_checks_passed'])

    def test_private_source_guard_failure_never_builds_or_probes_live_provider(self):
        result,report,calls=self.invoke(private_guard_ok=False)
        self.assertEqual(result,1);self.assertFalse(report['apk']['build_completed'])
        self.assertFalse(any('-executeMethod' in c for c in calls))
        self.assertFalse(any('assistant-standalone-live' in c for c in calls))
        self.assertEqual(report['checks'][0]['phase'],'credential')
        self.assertFalse(report['software_passed'])

    def test_android_build_requires_tracked_input_attestation(self):
        result,report,_=self.invoke(attest_input=False,fail_render=False)
        self.assertEqual(result,1)
        package=next(row for row in report['checks'] if row['name']=='android-package')
        self.assertEqual(package['result'],'failed')
        self.assertIn('did not attest hand tracking',package['error'])
        self.assertFalse(report['apk']['package_checks_passed'])

    def test_failed_build_does_not_label_existing_apk_as_fresh(self):
        result,report,calls=self.invoke(build_failure=True)
        self.assertEqual(result,1)
        self.assertTrue(report['apk']['exists'])
        self.assertFalse(report['apk']['build_completed'])
        self.assertFalse(report['apk']['package_checks_passed'])
        self.assertEqual(next(row for row in report['checks'] if row['phase']=='apk')['result'],'failed')
        self.assertIsNone(self.last_source_receipt['apk_sha256'])
        self.assertFalse(self.last_source_receipt['apk_runtime_sources_verified'])

    def test_software_only_source_receipt_cannot_requalify_old_apk(self):
        result,report,calls=self.invoke(candidate=False,android=False,fail_render=False)
        self.assertEqual(result,0);self.assertIsNone(report)
        self.assertIsNone(self.last_source_receipt['apk_sha256'])
        self.assertFalse(self.last_source_receipt['apk_runtime_sources_verified'])

    def test_existing_apk_collection_runs_all_gates_without_rebuilding(self):
        result,report,calls=self.invoke(candidate=False,existing_apk=True,collect_failures=True)
        self.assertEqual(result,1)
        self.assertEqual(report['mode'],'existing-apk-collect-failures')
        self.assertFalse(report['qualified']);self.assertTrue(report['existing_apk_reused'])
        self.assertFalse(report['apk']['build_completed']);self.assertFalse(report['apk']['fresh_build'])
        self.assertTrue(report['apk']['reused']);self.assertTrue(report['apk']['package_checks_passed'])
        self.assertFalse(any('RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid' in c for c in calls))
        self.assertFalse(any('RerunXR.Spikes.Editor.UiLocalizationVerification.Prepare' in c for c in calls))
        self.assertTrue(any('RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run' in c for c in calls))
        self.assertEqual(self.last_source_receipt['scope'],'existing-apk-qualification')
        self.assertTrue(self.last_source_receipt['existing_apk_reused'])
        self.assertFalse(self.last_source_receipt['candidate_mode'])
        self.assertEqual(self.last_source_receipt['apk_sha256'],report['apk']['sha256'])

    def test_existing_apk_collection_can_qualify_unchanged_passed_software(self):
        result,report,calls=self.invoke(candidate=False,existing_apk=True,collect_failures=True,fail_render=False)
        self.assertEqual(result,0);self.assertTrue(report['qualified'])
        self.assertTrue(report['software_passed']);self.assertFalse(report['apk']['fresh_build'])

    def test_fresh_candidate_guard_still_rejects_existing_apk(self):
        with self.assertRaises(SystemExit):self.invoke(candidate=True,existing_apk=True)

    def test_existing_collection_guard_rejects_missing_existing_apk(self):
        with self.assertRaises(SystemExit):self.invoke(candidate=False,collect_failures=True)

    def test_deferred_package_builds_once_after_all_software_passes(self):
        result,report,calls=self.invoke(defer_package=True,fail_render=False)
        self.assertEqual(result,0);self.assertTrue(report['qualified'])
        builds=[i for i,c in enumerate(calls) if 'RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid' in c]
        self.assertEqual(len(builds),1)
        last_software=next(i for i,c in enumerate(calls) if 'RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run' in c)
        self.assertGreater(builds[0],last_software)
        self.assertTrue(report['apk']['build_completed']);self.assertTrue(self.last_source_receipt['deferred_packaging'])

    def test_deferred_package_collects_failures_without_building(self):
        result,report,calls=self.invoke(defer_package=True)
        self.assertEqual(result,1);self.assertFalse(report['qualified'])
        self.assertFalse(any('RerunXR.Spikes.Editor.WalkingSkeletonBuild.AudioAndroid' in c for c in calls))
        self.assertTrue(any('RerunXR.Spikes.Editor.HighSpeedReplayVerification.Run' in c for c in calls))
        self.assertEqual(next(row for row in report['checks'] if row['name']=='android-package')['result'],'blocked')
        self.assertFalse(report['apk']['build_completed']);self.assertIsNone(self.last_source_receipt['apk_sha256'])


if __name__=='__main__':unittest.main()
