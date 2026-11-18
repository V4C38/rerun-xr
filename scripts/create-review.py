#!/usr/bin/env python3
"""Create user review media: real launch, complete tutorial, and normal menu navigation.

Run with scripts/dev run -- python3 scripts/create-review.py.
The qualified APK is not rebuilt or installed. Disposable frames are removed
only after the encoded video and the source restoration have been checked.
Videos and index.html stay at the review root; screenshots, metadata and voice
auditions live in their corresponding subdirectories.
"""
import argparse
import hashlib
import html
import importlib.util
import json
import re
from datetime import datetime, timezone
import os
from pathlib import Path
import shutil
import subprocess
import sys

GOLDEN_GO2_MANIFEST = 'debac1c8f7c21c319dcf7f158b56a04bd6b126fb57b75b19a14a05a8edc76247'

INPUT_CHAPTERS = ('Controller input', 'Hand tracking input')
INPUT_ACTIONS = {
    'controller': (
        ('controller_aim', None),
        ('controller_trigger', 'main_menu'),
        ('controller_trigger', 'settings'),
    ),
    'hand_tracking': (
        ('gaze_pinch', 'home'),
        ('hand_ray', 'recording_resumed'),
        ('direct_poke', 'loop_toggled'),
        ('slider_drag', 'rail_moved'),
    ),
}
REQUIRED_TUTORIAL_STEPS = ('Boot','Welcome','Introduction','Go2','Robot','Sees','Move','Scale','Camera','Play','RobotPlayback','Entities','AccumulatedMap','Wrist','Finish','Explore','Assistant','Done')


def validate_tutorial_capture(capture, short):
    """Require the complete demonstrated tour, including in compact previews."""
    assert capture['result']=='passed' and capture['tutorial_completed'] and capture['normal_menu_completed'], capture
    assert capture.get('short_preview',False)==short, 'Capture staging belongs to a different review mode'
    tutorial_frames=[frame for frame in capture['frames'] if frame.get('menu_stage',-1)<0]
    observed={frame['step'] for frame in tutorial_frames}
    missing=set(REQUIRED_TUTORIAL_STEPS)-observed
    assert not missing, f'Complete tutorial steps missing: {sorted(missing)}'
    assert set(capture.get('tutorial_steps',()))>=set(REQUIRED_TUTORIAL_STEPS), 'Tutorial completion metadata is incomplete'
    assert capture.get('presentation_contract')==2, 'Walkthrough capture predates the current presentation contract'
    titles=['Startup / launch screen','Complete tutorial' if short else 'Tutorial flow','Main menu outside tutorial']
    assert [chapter['title'] for chapter in capture.get('chapters',[])[:3]]==titles, 'Walkthrough chapter order must be startup, tutorial, then normal menu'
    assert all(frame.get('nontext_swoosh_count')==0 for frame in capture['frames']), 'Decorative swooshes appeared outside floating narrative text'
    normals=[frame['circle_clip_normal'] for frame in capture['frames'] if frame.get('circle_clip_normal') is not None]
    assert normals and all(len(normal)==3 and all(abs(float(value)-expected)<1e-5 for value,expected in zip(normal,(0,1,0))) for normal in normals), 'Walkthrough cylinder is not world-up'
    recorded_lessons=[frame for frame in tutorial_frames if frame['step'] in {'Move','Play','RobotPlayback','AccumulatedMap'}]
    assert recorded_lessons and all(frame.get('example_id')=='go2-moving' and frame.get('manifest_sha256')==GOLDEN_GO2_MANIFEST for frame in recorded_lessons), 'Golden path did not demonstrate the source-qualified Hong Kong Go2'
    rendered=[frame for frame in tutorial_frames if frame.get('example_id')=='go2-moving' and frame.get('point_draws',0)>0 and frame.get('content_ready') is True and frame.get('opening_held') is False and frame.get('workspace_requested') is True and frame.get('menu_visibility',0)>=.999]
    assert rendered and rendered[0].get('prior_map_visible') is False, 'Prior map must be hidden before the first rendered tutorial data frame'
    lesson=next(i for i,frame in enumerate(tutorial_frames) if frame['step']=='AccumulatedMap')
    rendered_ids={id(frame) for frame in rendered}
    assert all(frame.get('prior_map_visible') is False for frame in tutorial_frames[:lesson] if id(frame) in rendered_ids), 'Prior map became visible before its enable lesson'
    after=[frame for frame in tutorial_frames[lesson:] if frame['step']=='Wrist']
    assert after and after[0].get('prior_map_visible') is True, 'Prior map lesson did not enable the original source'
    if short:
        assert capture.get('short_preview') and len(capture['chapters'])>=3, 'Compact preview must include startup, the complete tutorial and normal home menu'
        assert capture.get('natural_motion') and capture.get('external_menu_hidden_for_capture'), 'Tutorial preview must use paced motion and hide the editor recovery button'
        assert all(frame.get('external_menu_visible') is False for frame in capture['frames']), 'External Menu button appeared in tutorial capture'
        assert [chapter['title'] for chapter in capture['chapters'][:3]]==['Startup / launch screen','Complete tutorial','Main menu outside tutorial'], 'Compact preview chapters are missing or out of order'
        home=[frame for frame in capture['frames'] if frame.get('menu_page')=='home' and frame.get('menu_stage')==0 and frame['step']=='Done']
        assert len(home)>=90, 'Compact preview must finish with at least three seconds of the normal home menu'



def validate_input_appendices(capture):
    """Require rendered, successful interactions in the two final chapters."""
    chapters = capture.get('chapters', [])
    assert tuple(chapter['title'] for chapter in chapters[-2:]) == INPUT_CHAPTERS, (
        'Extended walkthrough must end with controller input, then hand tracking input')
    controller_start, hand_start = (chapter['frame'] for chapter in chapters[-2:])
    assert 0 < controller_start < hand_start < len(capture['frames']), 'Input chapter timing is invalid'
    for mode, start, end in (
        ('controller', controller_start, hand_start),
        ('hand_tracking', hand_start, len(capture['frames'])),
    ):
        frames = capture['frames'][start:end]
        assert all(frame.get('input_demo') == mode and frame.get('step') == 'Done'
                   for frame in frames), 'Input demonstration escaped its chapter: ' + mode
        for action, result in INPUT_ACTIONS[mode]:
            matching = [frame for frame in frames
                        if frame.get('input_demo_action') == action
                        and (frame.get('input_demo_result') == result if result else True)]
            assert len(matching) >= 15, f'Input demonstration lacks frames for {mode} {action} {result or ""}'
        reticle_action = 'controller_aim' if mode == 'controller' else 'hand_ray'
        assert any(frame.get('input_demo_action') == reticle_action
                   and frame.get('input_demo_reticle_visible') is True
                   for frame in frames), 'Walkthrough missed the in-app reticle: ' + mode
    return {'controller': 'Unity controller samples', 'hand_tracking': 'Unity tracked-hand samples'}


def validate_replay_introductions(frames, example_index, translations=None):
    """Bind every demonstrated 3D introduction to the replacement replay manifest."""
    identities=('go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam')
    entries={entry['id']:entry for entry in example_index['recordings']}
    assert set(entries)==set(identities), 'Review catalogue differs from the six replacement recordings'
    translations=translations or {}
    for identity in identities:
        entry=entries[identity]
        title=translations.get(entry['title'],entry['title'])
        introductions=[frame for frame in frames if frame.get('menu_stage',-1)>=0 and frame.get('example_id')==identity and frame.get('step')=='Robot']
        assert introductions and all(frame.get('example')==title for frame in introductions), 'Wrong or missing example introduction: '+identity
        assert all(frame.get('manifest_sha256')==entry['manifest_sha256'] for frame in introductions), 'Introduction captured a different recording package: '+identity



def select_review_frames(frames, example_index, short=False, available=lambda frame: True):
    """Select only source-bound saved frames from this actual application capture."""
    entries={entry['id']:entry for entry in example_index['recordings']}
    selected=[]
    def choose(name,caption,predicate,fraction=.65,at_seconds=None):
        candidates=[frame for frame in frames if available(frame) and predicate(frame)]
        assert candidates, 'Bound capture screenshot missing: '+name
        frame=min(candidates,key=lambda row:abs(row['seconds']-at_seconds)) if at_seconds is not None else candidates[min(len(candidates)-1,int(len(candidates)*fraction))]
        selected.append(dict(file=('tutorial-'+name if short else name),caption=caption,frame=frame))
    tutorial=lambda frame:frame.get('menu_stage',-1)<0
    def lesson(step):
        return lambda frame:tutorial(frame) and frame['step']==step and (step not in {'Robot','Move','Scale','Play','RobotPlayback','AccumulatedMap','Explore'} or frame.get('example_id')=='go2-moving' and frame.get('manifest_sha256')==GOLDEN_GO2_MANIFEST)
    choose('01-launch.png','Unity capture: startup / launch screen',lesson('Boot'),at_seconds=1.8)
    choose('02-tutorial-welcome.png','Unity capture: tutorial invitation',lesson('Welcome'))
    choose('03-go2-sensors.png','Unity capture: rotatable Go2 model and sensor callouts',lesson('Robot'))
    choose('04-main-menu.png','Unity capture: main menu outside the tutorial',lambda f:f.get('menu_stage')==0 and f.get('menu_page')=='home' and f['step']=='Done')
    choose('05-3d-data.png','Unity capture: moving and scaling the Hong Kong recording',lesson('Scale'))
    choose('07-recorded-robot.png','Unity capture: Go2 playback with its persistent recorded-pose label',lesson('RobotPlayback'))
    choose('08-accumulated-map.png','Unity capture: accumulated LiDAR map visibility lesson',lesson('AccumulatedMap'),fraction=.35)
    choose('09-explore-freely.png','Unity capture: tutorial completion and free exploration',lesson('Explore'))
    choose('10-immersive-intro.png','Unity capture: immersive introduction',lesson('Introduction'))
    if short:return selected
    choose('06-settings.png','Unity capture: settings',lambda f:f.get('menu_stage',-1)>=0 and f.get('menu_page')=='settings')
    descriptions=(
        ('go2-moving','Hong Kong Go2','office LiDAR, recorded pose and RGB'),
        ('ur5-hanoi','UR5e RGB-D manipulation','changing registered-color 3D workbench and side/wrist RGB'),
        ('nuscenes','nuScenes','one-second LiDAR history, moving points and calibrated cameras'),
        ('hocap','HO-Cap','registered-color depth from two cameras, hand skeletons and three RGB panels'),
        ('openneuro-mri','MRI','single-camera rendering of the defaced volume and orthogonal slices'),
        ('mast3r-slam','MASt3R-SLAM','estimated scene reconstruction and RGB'))
    for number,(identity,title,description) in enumerate(descriptions):
        manifest=entries[identity]['manifest_sha256']
        bound=lambda f,identity=identity,manifest=manifest:f.get('menu_stage',-1)>=0 and f.get('example_id')==identity and f.get('manifest_sha256')==manifest
        choose(f'{11+number*2:02d}-{identity}-intro.png',f'Unity capture: {title} 3D introduction',lambda f,bound=bound:bound(f) and f['step']=='Robot')
        choose(f'{12+number*2:02d}-{identity}-replay.png',f'Unity capture: {title} — {description}',lambda f,bound=bound:bound(f) and f['step']=='Done' and f.get('content_ready') is True and f.get('opening_held') is False and f.get('menu_suspended') is False and f.get('workspace_requested') is True and f.get('menu_visibility',0)>=.999)
    if any(frame.get('input_demo') for frame in frames):
        choose('23-controller-reticle.png', 'Unity input sample: controller reticle on a visible control',
               lambda frame: frame.get('input_demo_action') == 'controller_aim'
               and frame.get('input_demo_reticle_visible') is True)
        choose('24-hand-ray.png', 'Unity input sample: tracked hand laser and reticle',
               lambda frame: frame.get('input_demo_action') == 'hand_ray'
               and frame.get('input_demo_reticle_visible') is True)
        choose('25-hand-slider.png', 'Unity input sample: fingertip drag on the playback rail',
               lambda frame: frame.get('input_demo_action') == 'slider_drag'
               and frame.get('input_demo_result') == 'rail_moved')
    return selected


def export_review_frames(stage,output,frames,example_index,short):
    from PIL import Image
    selected=select_review_frames(frames,example_index,short,available=lambda frame:(stage/'frames'/frame['file']).is_file())
    for row in selected:
        with Image.open(stage/'frames'/row['frame']['file']) as im:im.save(screenshot_path(output,row['file']))
    return [(row['file'],row['caption']) for row in selected]


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def runtime_identity(project):
    roots = [project / 'Assets/RerunXRUnityClient' / name for name in ('Runtime', 'Resources', 'Shaders')]
    roots.append(project / 'Packages/com.rerunxr.client/Runtime')
    roots.append(project / 'Assets/Plugins/Android/RerunXRSpeech.androidlib')
    files = [p for root in roots for p in root.rglob('*') if p.is_file()]
    for name in ('rerunxr-sherpa.aar', 'rerunxr-onnxruntime.aar'):
        speech_runtime = project / 'Assets/Plugins/Android' / name
        if speech_runtime.is_file():
            files.append(speech_runtime)
    return {str(p.relative_to(project)): digest(p) for p in sorted(set(files))}


def walkthrough_recorder_identity(project):
    """Bind capture behavior separately from the runtime shipped in the APK."""
    project=Path(project)
    identity={}
    for name in ('ReviewWalkthroughCapture','ReviewFrameEncoder','ReviewCaptureClock','ReviewNarrationAudit','PreferenceVerificationScope',
                 'ReviewTrackedPointerDemonstration','ReviewTrackedHandPose'):
        for suffix in ('.cs','.cs.meta'):
            relative='Assets/RerunXRUnityClient/Editor/'+name+suffix
            path=project/relative
            assert path.is_file(), 'Walkthrough recorder source input missing: '+relative
            identity[relative]=digest(path)
    return dict(sorted(identity.items()))



def assert_qualified_runtime(project, identity, qualified):
    for relative,value in identity.items():
        path=project/relative
        if path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc'} or 'Resources' in path.parts or relative.startswith('Assets/Plugins/Android/'):
            assert qualified.get(str(path))==value, f'APK runtime differs: {relative}'


def qualified_apk(audit,project,identity,expected_sha=None):
    """Fail before recording if the APK is stale, unqualified or built from another runtime."""
    apk=audit/'android/audio/rerun-xr-replay.apk'
    qualification=json.loads((audit/'bundled-apk.json').read_text())
    assert qualification['result']=='passed' and digest(apk)==qualification['apk_sha256'], 'APK qualification changed'
    assert expected_sha is None or qualification['apk_sha256']==expected_sha, 'Qualified APK changed during capture'
    sources=json.loads((audit/'source-identity.json').read_text())
    assert sources.get('unchanged') is True, 'APK verification did not preserve its source inputs'
    assert sources.get('apk_sha256')==qualification['apk_sha256'] and sources.get('apk_runtime_sources_verified') is True, 'Source identity receipt is not bound to this APK'
    if sources.get('candidate_mode') or sources.get('collect_failures'):
        candidate=json.loads((audit/'candidate-report.json').read_text())
        assert candidate.get('qualified') is True and candidate.get('result')=='passed' and candidate.get('software_passed') is True and candidate.get('apk',{}).get('sha256')==qualification['apk_sha256'], 'Candidate or existing APK has unresolved qualification failures'
    if sources.get('software_checks_reused'):
        # A package-only build proves packaging, not resolution of prior software failures.
        completed=json.loads((audit/'final-qualification.json').read_text())
        assert completed.get('result')=='passed' and completed.get('qualified') is True and completed.get('software_passed') is True, 'Reused software checks lack final qualification'
        assert completed.get('apk',{}).get('sha256')==qualification['apk_sha256'] and completed.get('runtime_identity')==identity, 'Final software qualification belongs to another APK or runtime'
        for evidence in ('first_pass','targeted','package_source_receipt','full_unit_log'):
            proof=completed[evidence]
            assert digest(Path(proof['path']))==proof['sha256'], 'Final qualification evidence changed: '+evidence
        for name,value in completed['source_inputs'].items():
            assert digest(Path(name))==value, 'Final software qualification source changed: '+name
    qualified={str(Path(name).resolve()):value for name,value in sources['files'].items()}
    assert_qualified_runtime(project,identity,qualified)
    return apk,qualification


def attach_qualified_apk(output,project,members,apk,qualification):
    """Attach one unchanged APK to provenance-checked videos without touching their media."""
    identity=runtime_identity(project)
    assert qualification.get('result')=='passed' and digest(apk)==qualification['apk_sha256'], 'Qualified APK changed during review'
    updates=[]
    for short,review in members:
        names=review_names(short)
        runtime=names['runtime'] if short or review.get('video_only') else 'qualified-runtime.json'
        assert json.loads(review_meta_path(output,runtime).read_text())==identity, 'Runtime differs from the recorded video'
        assert digest(output/names['video'])==review['video_sha256'], 'Walkthrough changed during APK association'
        updated=dict(review,video_only=False,apk=str(apk),apk_sha256=qualification['apk_sha256'],runtime_code_matches_qualified_apk=True,runtime_metadata=names['runtime'] if short else 'qualified-runtime.json')
        updates.append((short,updated))
    for short,updated in updates:
        if not short:write_review_json(output,'qualified-runtime.json',identity)
        write_review_json(output,review_names(short)['review'],updated)
    return updates


def review_meta_path(output, name, *, write=False):
    """Prefer organized metadata; read older flat reviews without moving evidence."""
    assert Path(name).name==name, 'Review metadata names must be leaf filenames'
    current=output/'metadata'/name
    if write:
        current.parent.mkdir(parents=True,exist_ok=True)
        return current
    legacy=output/name
    return current if current.exists() or not legacy.exists() else legacy


def write_review_json(output, name, value):
    review_meta_path(output,name,write=True).write_text(json.dumps(value,indent=2)+'\n')


def review_names(short=False):
    prefix='tutorial-walkthrough-' if short else ''
    return dict(video='tutorial-walkthrough.mp4' if short else 'walkthrough.mp4',
                review='tutorial-walkthrough.json' if short else 'review.json',
                runtime='tutorial-walkthrough-runtime.json' if short else 'captured-runtime.json',
                **{name:prefix+name for name in ('capture.json','capture.log','source-restoration.json','narration.json','narration-stem.f32','narration-verification.json')})


def write_review_index(output):
    cards=[];images=[];seen=set()
    current=review_meta_path(output,'review.json')
    long_only=current.is_file() and json.loads(current.read_text()).get('long_only') is True
    entries=((False,'Current full walkthrough'),(True,'Previous tutorial recording — not part of this review')) if long_only else ((True,'Complete tutorial'),(False,'Extended walkthrough'))
    for short,title in entries:
        names=review_names(short);metadata=review_meta_path(output,names['review'])
        if not metadata.is_file() or not (output/names['video']).is_file():continue
        item=normalize_review_screenshots(output,json.loads(metadata.read_text()))
        chapters=''.join(f'<li>{chapter["seconds"]:.1f}s — {html.escape(chapter["title"])}</li>' for chapter in item.get('chapters',[]))
        identity=html.escape(item.get('commit') or item.get('capture_base_commit') or 'unbound')
        package=f'<p><a href="{html.escape(os.path.relpath(item["apk"],output),quote=True)}">Qualified APK</a>: <code>{html.escape(item["apk"])}</code> · SHA256: <code>{html.escape(item["apk_sha256"])}</code></p>' if item.get('apk') else '<p>Video-only review; no APK associated.</p>'
        if long_only and short:package='<p>PREVIOUS media; its source and APK metadata are historical and are not bound to the current walkthrough.</p>'
        cards.append(f'<article><h2>{title}</h2><video controls preload="metadata" src="{names["video"]}"></video><ul>{chapters}</ul><p>Source: <code>{identity}</code> · Video SHA256: <code>{item["video_sha256"]}</code></p>{package}<p>Language: {html.escape(item.get("language","en"))}</p></article>')
        if long_only and short:continue
        for image in item.get('screenshots',[]):
            if image['file'] in seen:continue
            seen.add(image['file']);path=html.escape(image['file'],quote=True)
            images.append(f'<figure><a href="{path}"><img src="{path}"></a><figcaption>{html.escape(image["caption"])}</figcaption></figure>')
    (output/'index.html').write_text('<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Rerun XR — Review Data</title><style>body{max-width:1200px;margin:30px auto;padding:0 24px;background:#171717;color:#eee;font:16px system-ui}video,img{width:100%;border-radius:8px}video{max-height:75vh;background:black}code{overflow-wrap:anywhere}section{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:20px}figure{margin:0}a{color:#b58cff}</style><h1>Rerun XR — Review Data</h1><p>Real Unity application rendering with scripted interactions and captured application audio; not physical-headset footage. Each recording retains its own source and narration proof.</p>'+''.join(cards)+voice_auditions_html(output)+'<section>'+''.join(images)+'</section></html>')


def screenshot_path(output, name):
    assert Path(name).name==name, 'Review screenshot names must be leaf filenames'
    path=output/'screenshots'/name
    path.parent.mkdir(parents=True,exist_ok=True)
    return path


def screenshot_reference(name):
    return 'screenshots/'+name


def normalize_review_screenshots(output, review):
    """Only mutable review metadata changes; capture/narration proof stays byte-identical."""
    for image in review.get('screenshots',[]):
        path=Path(image['file'])
        if len(path.parts)==1 and (output/'screenshots'/path.name).is_file():
            image['file']=screenshot_reference(path.name)
    return review


def voice_auditions(output):
    result=[]
    candidates=(('Supertonic 3 F1','supertonic3-F1-preview.wav'),
                ('Supertonic 3 F3','supertonic3-F3-preview.wav'),
                ('Kitten Bella','kitten80m-Bella-preview.wav'),
                ('Kitten Luna','kitten80m-Luna-preview.wav'))
    for label,name in candidates:
        path=output/'voice'/name
        if not path.is_file():
            path=output/name
        if path.is_file():
            result.append(dict(label=label,file=path.relative_to(output).as_posix()))
    return result


def voice_auditions_html(output):
    auditions=voice_auditions(output)
    if not auditions:
        return ''
    rows=''.join(f'<figure><figcaption>{html.escape(row["label"])}</figcaption><audio controls preload="none" src="{html.escape(row["file"],quote=True)}"></audio></figure>' for row in auditions)
    metadata=review_meta_path(output,'voice-auditions.json')
    proof=f'<p><a href="{html.escape(metadata.relative_to(output).as_posix(),quote=True)}">Voice audition metadata</a></p>' if metadata.is_file() else ''
    return '<section aria-label="Voice auditions">'+rows+'</section>'+proof


def review_layout(output):
    return dict(format='rerun-xr-review/2',media_paths_relative_to='review_root',
                layout=dict(videos='.',screenshots='screenshots/',metadata='metadata/',voice='voice/',soundscape='soundscape/'),
                voice_auditions=voice_auditions(output))


def load_review_for_binding(output, project, short=False):
    """Read-only provenance gate, shared by binding and fixture qualification."""
    names=review_names(short)
    review=json.loads(review_meta_path(output,names['review']).read_text())
    if short:assert review.get('capture_profile')=='paced-complete-tutorial/1', 'Tutorial must use the current paced complete capture profile'
    assert review.get('video_only') or review.get('runtime_code_matches_qualified_apk') is True, 'APK qualification is required for APK review builds'
    name=names['runtime'] if short or review.get('video_only') else 'qualified-runtime.json'
    expected=json.loads(review_meta_path(output,name).read_text())
    assert runtime_identity(project)==expected, 'Runtime differs from the inspected walkthrough'
    assert review.get('recorder_sources')==walkthrough_recorder_identity(project), 'Recorder sources differ from the inspected walkthrough; record the walkthrough again'
    if not review.get('video_only'):
        assert digest(Path(review['apk']))==review['apk_sha256'], 'Qualified APK changed after capture'
    assert digest(output/names['video'])==review['video_sha256'], 'Walkthrough changed after capture'
    narration=json.loads(review_meta_path(output,names['narration-verification.json']).read_text())
    assert narration.get('verifier_sha256')==digest(Path(__file__).with_name('verify-walkthrough-narration.py')), 'Narration verifier changed; re-verify retained capture before binding or reuse'
    assert narration['result']=='passed' and narration['video_sha256']==review['video_sha256'], 'Narration qualification differs from the inspected video'
    assert digest(review_meta_path(output,names['narration-stem.f32']))==narration['speech_stem_sha256'], 'Narration PCM evidence changed'
    for key,name in (('capture_sha256','capture.json'),('narration_sha256','narration.json')):
        if key in narration:
            assert digest(review_meta_path(output,names[name]))==narration[key], 'Narration proof differs: '+name
    if not short and not review.get('long_only') and review.get('tutorial_video_sha256'):
        tutorial=load_review_for_binding(output,project,True)
        assert tutorial['video_sha256']==review['tutorial_video_sha256'], 'Paired tutorial differs from the extended review'
    return normalize_review_screenshots(output,review)


def ensure_tutorial_review(output, project, language='en'):
    try:
        review=load_review_for_binding(output,project,True)
        assert review.get('language','en')==language, 'Tutorial language differs from requested review'
        return review
    except (AssertionError,FileNotFoundError,KeyError,json.JSONDecodeError):
        subprocess.run([sys.executable,__file__,'--output',str(output),'--video-only','--short','--keep-staging','--language',language],check=True)
        return load_review_for_binding(output,project,True)


def review_cleanup_candidates(output, screenshots, video_only):
    """Keep organized evidence/audio directories; prune obsolete generated review images."""
    keep={"walkthrough.mp4","tutorial-walkthrough.mp4","index.html","review.json","capture.json","capture.log", "source-restoration.json","cleanup.json","installation.json","narration.json","narration-stem.f32","narration-verification.json"}
    # Retain the explicitly shared before-fix draft as comparison evidence for this review.
    keep.update({"tutorial-preview-draft.mp4","tutorial-preview-draft.json","tutorial-preview-draft-runtime.json"})
    keep.update({"voice-auditions.json","supertonic3-F1-preview.wav","supertonic3-F3-preview.wav"})
    keep.add("captured-runtime.json" if video_only else "qualified-runtime.json")
    short_runtime=review_meta_path(output,'playthrough-runtime.json')
    if short_runtime.exists() and json.loads(short_runtime.read_text())==runtime_identity(Path('clients/unity').resolve()):
        keep.update({'playthrough.mp4','playthrough.json','playthrough-runtime.json','playthrough-capture.json','playthrough-capture.log'})
    preview_runtime=review_meta_path(output,'narrator-preview-runtime.json')
    if preview_runtime.exists() and json.loads(preview_runtime.read_text())==runtime_identity(Path('clients/unity').resolve()):keep.update({'narrator-preview.mp4','narrator-preview.json','narrator-preview-runtime.json'})
    keep.update({'metadata','screenshots','voice','soundscape'})
    selected={Path(name).name for name in screenshots}
    for name in ('review.json','tutorial-walkthrough.json'):
        metadata=review_meta_path(output,name)
        if metadata.is_file():selected.update(Path(image['file']).name for image in json.loads(metadata.read_text()).get('screenshots',[]))
    keep.update(selected)
    stale=[p for p in output.iterdir() if p.name not in keep and (
        p.is_file() and p.suffix in {".png",".jpg",".mp4",".json",".html",".log"}
        or p.is_dir() and (p/"review.json").is_file())]
    image_folder=output/'screenshots'
    if image_folder.is_dir():
        stale.extend(path for path in image_folder.iterdir() if path.is_file() and
                     re.fullmatch(r'\d{2}-.+\.(?:png|jpg)',path.name,re.IGNORECASE) and path.name not in selected)
    return stale


def remove_old_review(output, screenshots, video_only):
    """Replace generated review media after checking process/open-file ownership."""
    stale=review_cleanup_candidates(output,screenshots,video_only)
    processes=subprocess.check_output(["ps","-axo","pid,command"],text=True).splitlines()[1:]
    for path in stale:
        assert not any(str(path) in line and int(line.split(None,1)[0]) not in {os.getpid(),os.getppid()} for line in processes), f"Old review still in use: {path}"
        command=["lsof","+D",str(path)] if path.is_dir() else ["lsof",str(path)]
        assert subprocess.run(command,capture_output=True).returncode==1, f"Old review has open files: {path}"
    before=shutil.disk_usage(output).free
    for path in stale:
        if path.is_dir():shutil.rmtree(path)
        else:path.unlink()
    after=shutil.disk_usage(output).free
    write_review_json(output,'cleanup.json',dict(removed=[str(p) for p in stale],recovered_bytes=after-before,free_bytes=after))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--language',choices=['en','zh-Hans'],default='en',help='Language for UI, authored narration and assistant replies')
    parser.add_argument('--associate-apk',action='store_true',help='Attach the qualified APK to existing unchanged video-only media without re-recording')
    parser.add_argument('--bind-commit',action='store_true',help='Bind inspected pre-commit media to the final unchanged source commit')
    parser.add_argument('--short',action='store_true',help='Create tutorial-walkthrough.mp4: paced complete tutorial and normal home menu, without the external Menu button; preserves extended walkthrough; requires --video-only')
    parser.add_argument('--video-only',action='store_true',help='Create both tutorial-walkthrough.mp4 and extended walkthrough.mp4 without associating an APK; --short creates only the tutorial member first')
    parser.add_argument('--long-only',action='store_true',help='Record only the full startup, tutorial, menu and six-recording walkthrough; retain older tutorial media as previous, without pairing or binding it')
    parser.add_argument('--reuse-capture',action='store_true',help='Finalize the unchanged, already captured runtime after a media packaging retry')
    parser.add_argument('--keep-staging',action='store_true',help='Keep raw frames until the encoded video is visually inspected')
    args = parser.parse_args()
    if args.short and args.long_only:parser.error('--long-only and --short are mutually exclusive')
    if args.short and not args.video_only:parser.error("--short requires --video-only; it does not build an APK")
    subprocess.run([sys.executable,'scripts/prepare-authored-narration.py','--verify'],check=True)
    development = Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    if importlib.util.find_spec('websockets') is None:
        return subprocess.call([str(development / 'Caches/python/rgbd-verification/bin/python'), __file__, *sys.argv[1:]])
    output = (args.output or development / 'Review Data').resolve()
    output.mkdir(parents=True, exist_ok=True)
    names=review_names(args.short)
    if args.associate_apk:
        project=Path('clients/unity').resolve();review=load_review_for_binding(output,project,args.short)
        apk,qualification=qualified_apk(builds/'ui-audit',project,runtime_identity(project))
        members=[(args.short,review)]
        if not args.short and not review.get('long_only') and review.get('tutorial_video_sha256'):members.append((True,load_review_for_binding(output,project,True)))
        attach_qualified_apk(output,project,members,apk,qualification);write_review_index(output)
        print(json.dumps({'apk':str(apk),'existing_videos_preserved':[review_names(short)['video'] for short,_ in members],'runtime_matches':True},indent=2));return 0
    if args.bind_commit:
        project=Path('clients/unity').resolve()
        review=load_review_for_binding(output,project,args.short)
        if not review.get('video_only'):
            qualified_apk(builds/'ui-audit',project,runtime_identity(project),review['apk_sha256'])
        paths=['clients/unity/Assets/RerunXRUnityClient/'+name for name in ('Runtime','Resources','Shaders')]+['clients/unity/Packages/com.rerunxr.client/Runtime']+['clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib','clients/unity/Assets/Plugins/Android/rerunxr-sherpa.aar.meta']
        paths += [str(project/relative) for relative in walkthrough_recorder_identity(project)]
        paths += ['scripts/create-review.py','scripts/verify-walkthrough-narration.py']
        assert not subprocess.check_output(['git','status','--porcelain','--',*paths],text=True).strip(), 'Commit runtime changes before binding review media'
        review['commit']=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
        commit_time=int(subprocess.check_output(['git','show','-s','--format=%ct','HEAD'],text=True))
        members=[(args.short,review)]
        if not args.short and not review.get('long_only') and review.get('tutorial_video_sha256'):members.append((True,load_review_for_binding(output,project,True)))
        for short,member in members:
            member_names=review_names(short)
            assert commit_time>=int((output/member_names['video']).stat().st_mtime), 'Walkthrough must be created before the final commit'
            member.update(commit=review['commit'],capture_before_commit=True,commit_bound=True,bound_at=datetime.now(timezone.utc).isoformat())
        for short,member in members:write_review_json(output,review_names(short)['review'],member)
        write_review_index(output)
        print(json.dumps({'commit':review['commit'],'existing_videos_preserved':[review_names(short)['video'] for short,_ in members],'captured_runtime_unchanged':True},indent=2))
        return 0
    project=Path('clients/unity').resolve()
    # Qualification precedes BOTH captures. The child tutorial is recorded as
    # video-only, then attached to the very same qualified APK as its paired review.
    frozen_apk_sha=None
    if not args.video_only:
        apk,qualification=qualified_apk(builds/'ui-audit',project,runtime_identity(project));frozen_apk_sha=qualification['apk_sha256']
    tutorial=None
    if not args.short and not args.long_only:
        tutorial=ensure_tutorial_review(output,project,args.language)
        if not args.video_only:tutorial=attach_qualified_apk(output,project,[(True,tutorial)],apk,qualification)[0][1]
    stage = builds / ('tutorial-review-capture' if args.short else 'review-capture')
    if stage.exists() and not args.reuse_capture:
        raise RuntimeError(f'Capture staging already exists; inspect its owner before reusing: {stage}')
    stage.mkdir(exist_ok=args.reuse_capture)
    project = Path('clients/unity').resolve()
    original_runtime = runtime_identity(project)
    original_recorder = walkthrough_recorder_identity(project)
    audit = builds / 'ui-audit'
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    if not args.video_only:
        apk,qualification=qualified_apk(audit,project,original_runtime,frozen_apk_sha)
    configuration = json.loads((Path.home() / '.config/rerun-xr/workspace.json').read_text())
    editor = development / 'Applications/Unity' / configuration['unity_version'] / 'Unity.app/Contents/MacOS/Unity'
    gi_cache=Path(os.environ.get('RERUN_XR_GI_CACHE',development/'Caches/UnityGI')).resolve()
    gi_cache.relative_to(development.resolve());gi_cache.mkdir(parents=True,exist_ok=True)
    spec = importlib.util.spec_from_file_location('review_source_snapshot', 'scripts/verify-image-owners.py')
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    if not args.reuse_capture:
        (stage/'runtime-identity.json').write_text(json.dumps(original_runtime,indent=2)+'\n')
        (stage/'recorder-identity.json').write_text(json.dumps(original_recorder,indent=2)+'\n')
        inventory = helper.snapshot(project, stage / 'source-backup')
        environment = dict(os.environ, RERUN_XR_REVIEW_CAPTURE=str(stage), RERUN_XR_UI_LANGUAGE=args.language)
        environment.pop('RERUN_XR_NATURAL_PLAYTHROUGH',None)
        if args.short:environment['RERUN_XR_SHORT_REVIEW']='1'
        else:environment.pop('RERUN_XR_SHORT_REVIEW',None)
        try:
            subprocess.run([str(editor), '-giCustomCacheLocation',str(gi_cache),'-batchmode', '-projectPath', str(project), '-buildTarget', 'Android',
                            '-burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run',
                            '-logFile', str(stage / 'capture.log')], env=environment, check=True, timeout=7500)
        finally:
            restoration = helper.restore(project, stage / 'source-backup', inventory)
            write_review_json(output,names['source-restoration.json'],restoration)
            if not restoration['original_files_preserved'] or runtime_identity(project) != original_runtime or walkthrough_recorder_identity(project) != original_recorder:
                raise RuntimeError('Review capture changed application sources; inspect the retained staging evidence')
    else:
        assert json.loads((stage/'runtime-identity.json').read_text())==original_runtime, 'Runtime differs from the retained capture staging'
        assert json.loads((stage/'recorder-identity.json').read_text())==original_recorder, 'Recorder differs from the retained capture staging'
        assert json.loads(review_meta_path(output,names['source-restoration.json']).read_text())['original_files_preserved'], 'Previous capture source restoration failed'
    capture = json.loads((stage / 'capture.json').read_text())
    validate_tutorial_capture(capture,args.short)
    input_demonstrations = {} if args.short else validate_input_appendices(capture)
    frames = capture['frames']
    example_index=json.loads((project/'Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json').read_text())
    assert sum(f['step']=='Boot' for f in frames)>=100, 'Startup animation frames missing'
    assert all(abs(f['seconds']-i/30)<1e-6 for i,f in enumerate(frames)), 'Capture skipped a simulation frame'
    if not args.short:
        assert any(f.get('point_draws',0)>0 and f.get('menu_stage')==10 for f in frames), 'Normal replay has no LiDAR draw submission'
        menu_pages={frame.get('menu_page') for frame in frames if frame.get('menu_stage',-1)>=0}
        assert {'home','local-library','connect','settings'}<=menu_pages, f'Menu walkthrough pages missing: {menu_pages}'
        assert len(frames) >= 100 and len(capture['chapters']) >= 7, 'Walkthrough sections are incomplete'
        translations=json.loads((project/'Assets/RerunXRUnityClient/Resources/RerunXR/Localization/zh-Hans.json').read_text()) if args.language=='zh-Hans' else {}
        validate_replay_introductions(frames,example_index,translations)
    total=len(frames)/30.0
    chapters=[dict(title=c['title'],seconds=round(c['seconds'],2)) for c in capture['chapters']]
    video=output/Path(names['video']).with_suffix('.pending.mp4')
    subprocess.run(['ffmpeg','-hide_banner','-loglevel','warning','-y','-i',str(stage/'rendered.mp4'),'-f','f32le','-ar',str(capture.get('audio_sample_rate',48000)),'-ac','2','-i',str(stage/'audio.f32'),'-c:v','copy','-c:a','aac','-b:a','160k','-t',str(total),'-movflags','+faststart',str(video)],check=True)
    probe = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-show_format', '-show_streams', '-of', 'json', str(video)]))
    assert abs(float(probe['format']['duration']) - total) < .5
    assert any(stream.get('codec_name') == 'h264' for stream in probe['streams'])
    stream=next(s for s in probe['streams'] if s.get('codec_type')=='video')
    assert int(stream['nb_frames'])==len(frames), 'Encoded frame count differs from rendered frames'
    narration_python=development/'Caches/python/rgbd-verification/bin/python'
    if not narration_python.is_file():raise RuntimeError('Pinned local speech verification Python is required for walkthrough narration qualification')
    subprocess.run([str(narration_python),'scripts/verify-walkthrough-narration.py','--capture',str(stage),'--video',str(video),'--output',str(stage/'narration-verification.json')],check=True)
    video.replace(output/names['video']);video=output/names['video']
    for name in ('narration.json','narration-stem.f32','narration-verification.json'):shutil.copy2(stage/name,review_meta_path(output,names[name],write=True))
    if args.video_only:
        review=dict(language=args.language,video_only=True,short_preview=args.short,tutorial_completed=capture['tutorial_completed'],tutorial_steps=capture['tutorial_steps'],normal_menu_completed=capture['normal_menu_completed'],created_at=datetime.now(timezone.utc).isoformat(),commit_bound=False,capture_base_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),apk=None,apk_sha256=None,capture='Unity production rendering; scripted interactions; not headset footage',duration_seconds=round(total,2),frame_count=len(frames),chapters=chapters,video_sha256=digest(video),runtime_sources_unchanged=True,runtime_code_matches_qualified_apk=False)
        review.update(review_layout(output))
        if input_demonstrations: review['input_demonstrations'] = input_demonstrations
        review['recorder_sources']=original_recorder
        review.update(video_file=names['video'],runtime_metadata=names['runtime'],capture_profile='paced-complete-tutorial/1' if args.short else 'long-only-review/1' if args.long_only else 'extended-review/1',long_only=args.long_only)
        if tutorial is not None:review['tutorial_video_sha256']=tutorial['video_sha256']
        write_review_json(output,names['runtime'],original_runtime);write_review_json(output,names['review'],review)
        selected=export_review_frames(stage,output,frames,example_index,args.short)
        review['screenshots']=[dict(file=screenshot_reference(name),caption=caption) for name,caption in selected]
        write_review_json(output,names['review'],review)
        for name in ['capture.log','capture.json']:shutil.copy2(stage/name,review_meta_path(output,names[name],write=True))
        write_review_index(output)
        print(json.dumps(review,indent=2),flush=True)
        remove_old_review(output,[name for name,_ in selected],True)
        if args.keep_staging:return 0
        raise RuntimeError('Raw frames retained for visual inspection; use --keep-staging')
    audit = builds / 'ui-audit'
    selected=export_review_frames(stage,output,frames,example_index,False)
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    apk,qualification=qualified_apk(audit,project,original_runtime,frozen_apk_sha)
    write_review_json(output,'qualified-runtime.json',original_runtime)
    review = dict(language=args.language,created_at=datetime.now(timezone.utc).isoformat(),commit_bound=False,capture_base_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),capture='Unity production rendering with scripted interactions; not physical-headset footage',
                  commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(), apk=str(apk),
                  apk_sha256=qualification['apk_sha256'], duration_seconds=round(total, 2), frame_count=len(frames),
                  chapters=chapters, screenshots=[dict(file=screenshot_reference(name), caption=caption) for name, caption in selected],
                  video_sha256=digest(video), runtime_sources_unchanged=True, runtime_code_matches_qualified_apk=True, installation='Tracked separately from Unity capture; this media command does not install the APK')
    review.update(review_layout(output))
    review['input_demonstrations'] = input_demonstrations
    review['recorder_sources']=original_recorder
    review.update(video_file=names['video'],runtime_metadata='qualified-runtime.json',capture_profile='long-only-review/1' if args.long_only else 'extended-review/1',long_only=args.long_only)
    members=[(False,review)]
    if tutorial is not None:
        review['tutorial_video_sha256']=tutorial['video_sha256']
        members.insert(0,(True,tutorial))
    review=attach_qualified_apk(output,project,members,apk,qualification)[-1][1]
    links = ''.join(f'<figure><a href="{screenshot_reference(name)}"><img src="{screenshot_reference(name)}" alt="{html.escape(caption)}"></a><figcaption>{html.escape(caption)}</figcaption></figure>' for name, caption in selected)
    chapter_list = ''.join(f'<li><button onclick="const v=document.querySelector(\'video\');v.currentTime={item["seconds"]};v.play()">{int(item["seconds"]) // 60:02d}:{int(item["seconds"]) % 60:02d} — {html.escape(item["title"])}</button></li>' for item in chapters)
    (output / 'index.html').write_text(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Rerun XR — Review Data</title>
<style>body{{margin:40px auto;padding:0 24px;max-width:1200px;background:#171616;color:#f1efeb;font:16px system-ui}}h1{{font-size:32px}}p{{color:#bbb}}video{{width:100%;max-height:75vh;background:black;border-radius:12px}}section{{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:20px}}figure{{margin:0}}img{{width:100%;border-radius:8px}}figcaption{{padding:10px 0}}button{{background:#292828;color:#f1efeb;border:1px solid #555;padding:10px;border-radius:6px;cursor:pointer}}ul{{display:flex;gap:12px;list-style:none;padding:0;flex-wrap:wrap}}a{{color:#b58cff}}</style>
<h1>Rerun XR — Review Data</h1><p>Unity-rendered application walkthrough. Scripted interactions; not physical-headset footage.</p>
<video controls preload="metadata" src="walkthrough.mp4"></video><ul>{chapter_list}</ul>{voice_auditions_html(output)}<section>{links}</section>
<p><a href="{html.escape(os.path.relpath(apk, output))}">Qualified APK — install when requested</a></p>
<p>Build: <code>{qualification['apk_sha256'][:16]}</code> · Source: <code>{review['commit'][:8]}</code> · HMD installation deferred.</p></html>''')
    write_review_index(output)
    remove_old_review(output,[name for name,_ in selected],False)
    shutil.copy2(stage / 'capture.log', review_meta_path(output,'capture.log',write=True))
    shutil.copy2(stage / 'capture.json', review_meta_path(output,'capture.json',write=True))
    print(json.dumps(review, indent=2), flush=True)
    if args.keep_staging:return 0
    # Encoded video, screenshots, metadata and capture log are the retained evidence.
    active=[line for line in subprocess.check_output(['ps','-axo','pid,command'],text=True).splitlines() if str(stage) in line]
    opened=subprocess.run(['lsof','-t','+D',str(stage)],capture_output=True,text=True)
    if active or opened.returncode!=1:
        raise RuntimeError('Capture staging is still in use or open-file inspection failed; retained for inspection')
    free_before=shutil.disk_usage(stage).free
    shutil.rmtree(stage)
    free_after=shutil.disk_usage(output).free
    write_review_json(output,'capture-cleanup.json',{"removed":[str(stage)],"free_before":free_before,"free_after":free_after,"recovered_bytes":free_after-free_before})
    return 0


if __name__ == '__main__':
    sys.exit(main())
