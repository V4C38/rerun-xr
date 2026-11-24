"""Review media must show every replacement introduction with its exact package."""
import importlib.util
import re
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('review', Path(__file__).resolve().parents[1] / 'scripts/create-review.py')
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)


def tutorial_capture(steps=None):
    steps=steps or review.REQUIRED_TUTORIAL_STEPS
    frames=[dict(step=step,menu_stage=-1,example_id='go2-moving',manifest_sha256=review.GOLDEN_GO2_MANIFEST,
                 point_draws=int(step in {'Move','Scale','Camera','Play','RobotPlayback','Entities','AccumulatedMap','Wrist'}),content_ready=True,opening_held=False,workspace_requested=True,menu_visibility=1,
                 simulated_hand_tracked=True,simulated_hand_visible=True,prior_map_visible=step in {'Wrist','Finish','Explore','Assistant','Done'},circle_clip_normal=[0,1,0],nontext_swoosh_count=0) for step in steps]
    for step in review.REQUIRED_HAND_TARGETS:
        if step not in steps:
            continue
        base=next(frame for frame in frames if frame['step']==step)
        for phase,count in (('hover',15),('press',6),('release',3)):
            for _ in range(count):
                frames.append(dict(base,point_draws=0,interaction_target='tutorial:'+step,
                                   interaction_phase=phase,hand_laser_visible=True,
                                   router_source=3,router_held=phase=='press'))
    return dict(result='passed',presentation_contract=2,simulated_hand_tracking=True,tutorial_completed=True,normal_menu_completed=True,tutorial_steps=steps,frames=frames,
                chapters=[dict(title=title,seconds=i) for i,title in enumerate(('Startup / launch screen','Tutorial flow','Main menu outside tutorial'))])


class ReplacementReview(unittest.TestCase):
    def fixture(self):
        ids = ('go2-moving', 'ur5-hanoi', 'nuscenes', 'hocap', 'openneuro-mri', 'mast3r-slam')
        index = {'recordings': [dict(id=ident, title=ident+' title', manifest_sha256=str(i)*64) for i,ident in enumerate(ids)]}
        frames = [dict(menu_stage=9+i*2, step='Robot', example_id=row['id'], example=row['title'], manifest_sha256=row['manifest_sha256']) for i,row in enumerate(index['recordings'])]
        return frames,index

    def test_capture_requires_a_visible_simulated_hand(self):
        capture = tutorial_capture()
        capture['simulated_hand_tracking'] = False
        with self.assertRaisesRegex(AssertionError, 'lacks simulated XR hand tracking'):
            review.validate_tutorial_capture(capture, False)
        capture = tutorial_capture()
        for frame in capture['frames']:
            frame['simulated_hand_visible'] = False
        with self.assertRaisesRegex(AssertionError, 'never appeared'):
            review.validate_tutorial_capture(capture, False)

    def test_tutorial_requires_visible_laser_and_routed_press_for_each_target(self):
        for target in review.REQUIRED_HAND_TARGETS:
            for corruption,reason in (
                (lambda frame: frame.update(hand_laser_visible=False), 'laser'),
                (lambda frame: frame.update(router_source=4), 'routed simulated-hand press'),
                (lambda frame: frame.update(router_held=True), 'routed simulated-hand release'),
            ):
                capture=tutorial_capture()
                phase='hover' if 'laser' in reason else 'press' if 'press' in reason else 'release'
                for frame in capture['frames']:
                    if frame.get('interaction_target')=='tutorial:'+target and frame.get('interaction_phase')==phase:
                        corruption(frame)
                with self.subTest(target=target, phase=phase), self.assertRaisesRegex(AssertionError,reason):
                    review.validate_tutorial_capture(capture,False)

    def test_golden_tutorial_rejects_old_go2_binding(self):
        capture=tutorial_capture()
        review.validate_tutorial_capture(capture,False)
        capture['frames'][review.REQUIRED_TUTORIAL_STEPS.index('RobotPlayback')]['manifest_sha256']='a'*64
        with self.assertRaisesRegex(AssertionError,'Hong Kong Go2'):
            review.validate_tutorial_capture(capture,False)

    def test_review_gate_matches_current_recorded_tour_and_source_proof(self):
        root=Path(__file__).resolve().parents[1]
        recorder=(root/'clients/unity/Assets/RerunXRUnityClient/Editor/ReviewWalkthroughCapture.cs').read_text()
        declared=re.search(r'requiredTutorialSteps=\{([^}]+)\}',recorder).group(1)
        self.assertEqual(tuple(re.findall(r'TutorialStep\.(\w+)',declared)),review.REQUIRED_TUTORIAL_STEPS)
        proof=(root/'clients/unity/Assets/RerunXRUnityClient/Editor/SixRecordingProof.cs').read_text()
        manifest=re.search(r'"go2-moving","([0-9a-f]{64})"',proof.split('ManifestPins=',1)[1]).group(1)
        self.assertEqual(manifest,review.GOLDEN_GO2_MANIFEST)

    def test_recorder_source_switches_cannot_bypass_production_menu_owner(self):
        root=Path(__file__).resolve().parents[1]
        recorder=(root/'clients/unity/Assets/RerunXRUnityClient/Editor/ReviewWalkthroughCapture.cs').read_text()
        self.assertNotIn('.OpenBundledRecordingAsync(',recorder)
        route=recorder.split('static bool OpenExampleThroughMenu(',1)[1].split('static bool Back(',1)[0]
        self.assertIn('p.NavigationMenu.RaycastDistance(ray,out _)',route)
        self.assertIn('Control(p,"local-library")',route)
        self.assertIn('Control(p,"local-next")',route)
        self.assertIn('Control(p,"example-open-"+identity)&&p.ConnectionWizard.OpeningRecording',route)
        control=recorder.split('static bool Control(',1)[1].split('static bool OpenExampleThroughMenu(',1)[0]
        self.assertIn('return Click(p,p.ConnectionWizard.transform,bounds,key)',control)
        scheduled=recorder.split('static void AdvanceClick(',1)[1].split('static bool Target(',1)[0]
        self.assertIn('ButtonActivationGuard.Blocks(',scheduled)
        self.assertIn('HandSample(p,ray,held,click.LastPoint)',scheduled)

    def test_missing_current_playback_lesson_still_fails(self):
        steps=[step for step in review.REQUIRED_TUTORIAL_STEPS if step!='RobotPlayback']
        capture=tutorial_capture(steps)
        with self.assertRaisesRegex(AssertionError,'RobotPlayback'):
            review.validate_tutorial_capture(capture,False)

    def test_current_capture_requires_prior_enable_world_up_and_only_text_swooshes(self):
        capture=tutorial_capture();review.validate_tutorial_capture(capture,False)
        for key,value,reason in [('prior_map_visible',True,'before the first'),('circle_clip_normal',[1,0,0],'world-up'),('nontext_swoosh_count',1,'swooshes')]:
            invalid=tutorial_capture();invalid['frames'][review.REQUIRED_TUTORIAL_STEPS.index('Move')][key]=value
            with self.assertRaisesRegex(AssertionError,reason):review.validate_tutorial_capture(invalid,False)
        invalid=tutorial_capture();invalid['frames'][review.REQUIRED_TUTORIAL_STEPS.index('Wrist')]['prior_map_visible']=False
        with self.assertRaisesRegex(AssertionError,'did not enable'):review.validate_tutorial_capture(invalid,False)

    def test_extended_chapter_order_and_capture_contract_are_required(self):
        capture=tutorial_capture();capture['chapters'][0],capture['chapters'][1]=capture['chapters'][1],capture['chapters'][0]
        with self.assertRaisesRegex(AssertionError,'chapter order'):review.validate_tutorial_capture(capture,False)
        capture=tutorial_capture();capture.pop('presentation_contract')
        with self.assertRaisesRegex(AssertionError,'presentation contract'):review.validate_tutorial_capture(capture,False)

    def test_all_six_and_translated_titles(self):
        frames,index = self.fixture()
        review.validate_replay_introductions(frames,index)
        translated = {row['title']:'translated '+row['id'] for row in index['recordings']}
        for frame in frames: frame['example'] = translated[frame['example']]
        review.validate_replay_introductions(frames,index,translated)

    def test_reused_go2_name_cannot_hide_an_old_package(self):
        frames,index = self.fixture()
        frames[0]['manifest_sha256'] = 'a'*64
        with self.assertRaisesRegex(AssertionError,'different recording package'):
            review.validate_replay_introductions(frames,index)

    def test_missing_intro_and_old_catalogue_fail(self):
        frames,index = self.fixture()
        with self.assertRaisesRegex(AssertionError,'missing example introduction'):
            review.validate_replay_introductions(frames[:-1],index)
        index['recordings'][-1]['id'] = 'arkit-scenes'
        with self.assertRaisesRegex(AssertionError,'six replacement'):
            review.validate_replay_introductions(frames,index)

    def test_previous_camera_only_and_street_selection_cannot_qualify(self):
        frames,index = self.fixture()
        index['recordings'][1]['id']='aist'
        index['recordings'][2]['id']='pandaset'
        with self.assertRaisesRegex(AssertionError,'six replacement'):
            review.validate_replay_introductions(frames,index)

    def test_tutorial_does_not_count_as_normal_menu_introduction(self):
        frames,index = self.fixture()
        frames[0]['menu_stage'] = -1
        with self.assertRaisesRegex(AssertionError,'missing example introduction'):
            review.validate_replay_introductions(frames,index)


class BoundScreenshotSelection(unittest.TestCase):
    def fixture(self):
        ids=('go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam')
        index={'recordings':[dict(id=ident,title=ident,manifest_sha256=review.GOLDEN_GO2_MANIFEST if ident=='go2-moving' else str(i)*64) for i,ident in enumerate(ids)]}
        frames=[]
        def frame(step,stage,ident='go2-moving',page='home'):
            row=dict(file=str(len(frames))+'.jpg',seconds=len(frames),step=step,menu_stage=stage,example_id=ident,example=ident,manifest_sha256=next(e['manifest_sha256'] for e in index['recordings'] if e['id']==ident),menu_page=page,content_ready=True,opening_held=False,menu_suspended=False,workspace_requested=True,menu_visibility=1,loading=False)
            frames.append(row)
        for step in review.REQUIRED_TUTORIAL_STEPS:frame(step,-1)
        frame('Done',0);frame('Done',6,page='settings')
        for i,identity in enumerate(ids):frame('Robot',9+i*2,identity);frame('Done',10+i*2,identity)
        return frames,index

    def test_all_six_intros_and_replays_selected_from_bound_capture(self):
        frames,index=self.fixture();selected=review.select_review_frames(frames,index)
        self.assertEqual(len(selected),22)
        for suffix in ('-intro.png','-replay.png'):
            actual={r['frame']['example_id'] for r in selected if r['file'].endswith(suffix) and r['frame']['menu_stage']>=0}
            self.assertEqual(actual,{e['id'] for e in index['recordings']})
        self.assertTrue(all('Unity capture:' in r['caption'] for r in selected))
        self.assertFalse(any('graph' in r['file'] for r in selected))

    def test_missing_saved_replay_does_not_use_old_audit_image(self):
        frames,index=self.fixture()
        with self.assertRaisesRegex(AssertionError,'hocap-replay'):
            review.select_review_frames(frames,index,available=lambda f:not(f['example_id']=='hocap' and f['step']=='Done'))

    def test_stale_replay_manifest_rejected(self):
        frames,index=self.fixture()
        next(f for f in frames if f['example_id']=='nuscenes' and f['step']=='Done')['manifest_sha256']='f'*64
        with self.assertRaisesRegex(AssertionError,'nuscenes-replay'):
            review.select_review_frames(frames,index)

    def test_buffering_does_not_disqualify_still_presented_scene(self):
        frames,index=self.fixture()
        for f in frames:f['loading']=True
        self.assertEqual(len(review.select_review_frames(frames,index)),22)

    def test_compact_review_preserves_tutorial_and_normal_home(self):
        frames,index=self.fixture();selected=review.select_review_frames(frames,index,True)
        self.assertEqual(len(selected),9)
        self.assertTrue(all(r['file'].startswith('tutorial-') for r in selected))
        self.assertTrue(any(r['frame']['menu_stage']==0 and r['frame']['step']=='Done' for r in selected))


if __name__ == '__main__':
    unittest.main()
