"""Review binding must reject partial proofs and changed host/worker inputs."""
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest


class Go2ReviewProvenanceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path=Path(__file__).resolve().parents[1]/'scripts/create-review.py'
        spec=importlib.util.spec_from_file_location('go2_review',path)
        cls.review=importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.review)

    def setUp(self):
        self.scratch=tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        self.root=Path(self.scratch.name)
        inputs={}
        for name in ['host','config','worker','runtime','camera','verifier']:
            path=self.root/name;path.write_text(name)
            inputs[str(path)]=hashlib.sha256(path.read_bytes()).hexdigest()
        self.value={'result':'passed','final_qualification':True,'host_tested':True,'cycles':20,'actual_unchanged_armodule':True,
                    'physical_robot_connected':False,'inputs':inputs,'cases':[
                        'production_tls_qr_bootstrap_pinned_identity','live_costmap_texture_dependency_matches_installed_dimos_occupancy_producer',
                        'camera_authenticated_worker_actual_tag_raster','continuous_stationary_camera_qualification_has_no_window_flicker',
                        'canonical_stop_latch_rotates_identity','latched_navigation_admission_rejected','resume_waits_for_native_recovery_acknowledgement','stale_resume_epoch_and_stop_identity_rejected','competing_resume_releases_latch_without_replaying_motion','explicit_stop_resume_uses_current_canonical_identity','hidden_workspace_reacquires_before_explicit_resume','resume_never_replays_prior_motion',
                        'host_confirm_exactly_once_native_effective_destination','bounded_pose_stream_skew_preserves_binding_and_terminal_outcome',
                        'fresh_post_completion_reacquisition','room_robot_pose_changes_with_native_motion','passive_xr_viewer_disconnect_does_not_stop_foreign_owned_goal',
                        'passive_xr_source_intents_preserve_foreign_owned_goal','owned_seek_stops_motion_once_without_goal_replay','frozen_draft_source_view_change_retires_lease_without_motion',
                        'foreign_planning_draft_heartbeat_expiry_preserves_owned_motion','foreign_planning_draft_source_view_retirement_preserves_owned_motion','foreign_planning_draft_ar_control_reconnect_preserves_owned_motion',
                        'owned_adjusted_goal_ar_control_loss_stops_with_observer_retained','ordered_distinct_foreign_committed_replacement_protected',
                        'foreign_committed_goal_survives_draft_source_generation_retirement','superseded_owner_ar_control_reconnect_never_stops_replacement',
                        'passive_owned_retire_preserves_foreign_motion','frozen_draft_owned_retire_releases_lease_without_stopping_foreign_motion',
                        'owned_workspace_sync_preserves_foreign_motion','invalid_workspace_stop_scope_rejected_without_effect','explicit_default_workspace_hide_stops_foreign_goal']}
        self.receipt=self.root/'proof.json'

    def save(self):
        self.receipt.write_text(json.dumps(self.value))

    def test_complete_proof_pins_actual_input_bytes(self):
        self.save()
        self.assertEqual(self.review.go2_qualification(self.receipt),self.value)
        (self.root/'worker').write_text('changed detector')
        with self.assertRaisesRegex(AssertionError,'qualified input changed'):
            self.review.go2_qualification(self.receipt)

    def test_fixture_only_proof_cannot_qualify_review(self):
        self.value['host_tested']=False;self.save()
        with self.assertRaisesRegex(AssertionError,'final-host proof'):
            self.review.go2_qualification(self.receipt)

    def test_missing_camera_roundtrip_cannot_qualify_review(self):
        self.value['cases'].remove('camera_authenticated_worker_actual_tag_raster');self.save()
        with self.assertRaisesRegex(AssertionError,'incomplete'):
            self.review.go2_qualification(self.receipt)

    def test_missing_textured_costmap_roundtrip_cannot_qualify_review(self):
        self.value['cases'].remove('live_costmap_texture_dependency_matches_installed_dimos_occupancy_producer');self.save()
        with self.assertRaisesRegex(AssertionError,'incomplete'):
            self.review.go2_qualification(self.receipt)

    def test_missing_continuous_stationary_camera_qualification_cannot_qualify_review(self):
        self.value['cases'].remove('continuous_stationary_camera_qualification_has_no_window_flicker');self.save()
        with self.assertRaisesRegex(AssertionError,'incomplete'):
            self.review.go2_qualification(self.receipt)

    def test_missing_bounded_pose_stream_skew_cannot_qualify_review(self):
        self.value['cases'].remove('bounded_pose_stream_skew_preserves_binding_and_terminal_outcome');self.save()
        with self.assertRaisesRegex(AssertionError,'incomplete'):
            self.review.go2_qualification(self.receipt)

    def test_missing_explicit_stop_resume_policy_cannot_qualify_review(self):
        guards=['canonical_stop_latch_rotates_identity', 'latched_navigation_admission_rejected', 'resume_waits_for_native_recovery_acknowledgement', 'stale_resume_epoch_and_stop_identity_rejected', 'competing_resume_releases_latch_without_replaying_motion', 'explicit_stop_resume_uses_current_canonical_identity', 'hidden_workspace_reacquires_before_explicit_resume', 'resume_never_replays_prior_motion']
        for case in guards:
            with self.subTest(case=case):
                self.value['cases'].remove(case);self.save()
                with self.assertRaisesRegex(AssertionError,'incomplete'):
                    self.review.go2_qualification(self.receipt)
                self.value['cases'].append(case)

    def test_missing_source_intent_ownership_guards_cannot_qualify_review(self):
        guards=['passive_xr_source_intents_preserve_foreign_owned_goal',
                'owned_seek_stops_motion_once_without_goal_replay',
                'frozen_draft_source_view_change_retires_lease_without_motion',
                'foreign_planning_draft_heartbeat_expiry_preserves_owned_motion','foreign_planning_draft_source_view_retirement_preserves_owned_motion','foreign_planning_draft_ar_control_reconnect_preserves_owned_motion',
                'owned_adjusted_goal_ar_control_loss_stops_with_observer_retained','ordered_distinct_foreign_committed_replacement_protected',
                'foreign_committed_goal_survives_draft_source_generation_retirement','superseded_owner_ar_control_reconnect_never_stops_replacement',
                'passive_owned_retire_preserves_foreign_motion','frozen_draft_owned_retire_releases_lease_without_stopping_foreign_motion',
                'owned_workspace_sync_preserves_foreign_motion','invalid_workspace_stop_scope_rejected_without_effect','explicit_default_workspace_hide_stops_foreign_goal']
        for case in guards:
            with self.subTest(case=case):
                self.value['cases'].remove(case);self.save()
                with self.assertRaisesRegex(AssertionError,'incomplete'):
                    self.review.go2_qualification(self.receipt)
                self.value['cases'].append(case)


    def live_project(self):
        project=self.root/'unity'
        required=[
            'Assets/RerunXRUnityClient/Runtime/Controls.cs',
            'Assets/RerunXRUnityClient/Shaders/Outline.shader',
            'Assets/RerunXRUnityClient/Resources/Robot.bytes',
            'Assets/RerunXRUnityClient/Settings/Renderer.asset',
            'Assets/RerunXRUnityClient/Replay.unity',
            'Assets/XR/Settings/OpenXRPackageSettings.asset',
            'Assets/XR/Settings/OpenXRPackageSettings.asset.meta',
            'Assets/RerunXRUnityClient/Editor/Go2LiveVerification.cs',
            'Assets/RerunXRUnityClient/Editor/Go2DemoReviewSequence.cs',
            'Assets/RerunXRUnityClient/Editor/PreferenceVerificationScope.cs',
            'Assets/RerunXRUnityClient/Editor/WalkingSkeletonBuild.cs',
            'Packages/manifest.json','Packages/packages-lock.json','Packages/com.rerunxr.client/package.json',
            'Packages/com.rerunxr.client/Runtime/Client.cs',
            'ProjectSettings/ProjectSettings.asset','ProjectSettings/GraphicsSettings.asset',
            'ProjectSettings/QualitySettings.asset','ProjectSettings/TimeManager.asset',
        ]
        for name in required:
            path=project/name;path.parent.mkdir(parents=True,exist_ok=True);path.write_text('original:'+name)
        proof=self.root/'live-proof.json'
        proof.write_text(json.dumps({'result':'passed','go2_demo_completed':True,
            'proof':{'moving_camera_oracle':True},'actual_pinned_host_camera_worker_path':True,
            'production_rendering':True,'physical_headset_verified':False}))
        return project,proof

    def test_live_proof_rejects_changed_production_and_driver_sources(self):
        project,proof=self.live_project();before=self.review.go2_live_identity(project)
        for relative in ['Assets/RerunXRUnityClient/Runtime/Controls.cs',
                         'Assets/RerunXRUnityClient/Shaders/Outline.shader',
                         'Assets/RerunXRUnityClient/Editor/Go2DemoReviewSequence.cs',
                         'Packages/com.rerunxr.client/Runtime/Client.cs',
                         'Assets/RerunXRUnityClient/Replay.unity',
                         'Assets/XR/Settings/OpenXRPackageSettings.asset',
                         'Assets/XR/Settings/OpenXRPackageSettings.asset.meta']:
            with self.subTest(source=relative):
                source=project/relative;original=source.read_bytes();source.write_text('changed')
                with self.assertRaisesRegex(AssertionError,'source changed during'):
                    self.review.bind_go2_live_proof(project,before,proof)
                source.write_bytes(original)

    def test_walkthrough_live_proof_binds_encoder_code_and_asset_identity(self):
        project,proof=self.live_project()
        editor=project/'Assets/RerunXRUnityClient/Editor'
        for name in ('ReviewWalkthroughCapture','ReviewFrameEncoder','ReviewCaptureClock','ReviewNarrationAudit','PreferenceVerificationScope'):
            for suffix in ('.cs','.cs.meta'):
                (editor/(name+suffix)).write_text('original recorder input:'+name+suffix)
        for suffix in ('.cs','.cs.meta'):
            (project/('Assets/RerunXRUnityClient/Runtime/PresentationTime'+suffix)).write_text('original presentation input:'+suffix)
        proof.write_text(json.dumps({'result':'passed','go2_demo_completed':True,
            'go2_demo_proof':{'moving_camera_oracle':True}}))
        entry='RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run'
        before=self.review.go2_live_identity(project,entry)
        for relative in [folder+name+suffix for folder,name in [('Assets/RerunXRUnityClient/Editor/','ReviewFrameEncoder'),('Assets/RerunXRUnityClient/Editor/','ReviewCaptureClock'),('Assets/RerunXRUnityClient/Runtime/','PresentationTime')] for suffix in ('.cs','.cs.meta')]:
            self.assertIn(relative,before)
            source=project/relative;original=source.read_bytes();source.write_text('changed encoder implementation or GUID')
            with self.assertRaisesRegex(AssertionError,'source changed during'):
                self.review.bind_go2_live_proof(project,before,proof,entry)
            source.write_bytes(original)
        self.review.bind_go2_live_proof(project,before,proof,entry)

    def test_apk_identity_binds_openxr_camera_configuration_and_asset_identity(self):
        project,_=self.live_project()
        original=self.review.runtime_identity(project)
        qualified={str(project/name):value for name,value in original.items()}
        self.review.assert_qualified_runtime(project,original,qualified)
        for relative in ['Assets/XR/Settings/OpenXRPackageSettings.asset','Assets/XR/Settings/OpenXRPackageSettings.asset.meta']:
            with self.subTest(source=relative):
                self.assertIn(relative,original)
                source=project/relative;prior=source.read_bytes();source.write_text('changed camera enable/version or asset GUID')
                with self.assertRaisesRegex(AssertionError,'APK runtime differs'):
                    self.review.assert_qualified_runtime(project,self.review.runtime_identity(project),qualified)
                source.write_bytes(prior)

    def test_live_proof_ignores_unrelated_churn_but_pins_exact_output(self):
        project,proof=self.live_project();before=self.review.go2_live_identity(project)
        (project/'Library').mkdir();(project/'Library/cache').write_bytes(b'compiled cache')
        (self.root/'README.md').write_text('unrelated documentation edit')
        result=self.review.bind_go2_live_proof(project,before,proof)
        self.assertEqual(result['proof_sha256'],hashlib.sha256(proof.read_bytes()).hexdigest())
        self.assertEqual(result['runtime_source_files'],before)
        self.assertFalse(any('Library/' in name for name in before))

    def test_completed_flag_cannot_replace_moving_camera_oracle(self):
        project,proof=self.live_project();before=self.review.go2_live_identity(project)
        value=json.loads(proof.read_text());value['proof']['moving_camera_oracle']=False
        proof.write_text(json.dumps(value))
        with self.assertRaisesRegex(AssertionError,'moved-robot camera placement'):
            self.review.bind_go2_live_proof(project,before,proof)


if __name__=='__main__':
    unittest.main()
