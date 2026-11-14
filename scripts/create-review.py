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

REQUIRED_TUTORIAL_STEPS = ('Boot','Welcome','Introduction','Go2','Robot','Sees','LocateRobot','Move','Scale','Camera','Play','RobotPlayback','Entities','Costmap','Wrist','Finish','Explore','Assistant','Done')


def validate_tutorial_capture(capture, short):
    """Require the complete demonstrated tour, including in compact previews."""
    assert capture['result']=='passed' and capture['tutorial_completed'] and capture['normal_menu_completed'], capture
    assert capture.get('short_preview',False)==short, 'Capture staging belongs to a different review mode'
    tutorial_frames=[frame for frame in capture['frames'] if frame.get('menu_stage',-1)<0]
    observed={frame['step'] for frame in tutorial_frames}
    missing=set(REQUIRED_TUTORIAL_STEPS)-observed
    assert not missing, f'Complete tutorial steps missing: {sorted(missing)}'
    assert set(capture.get('tutorial_steps',()))>=set(REQUIRED_TUTORIAL_STEPS), 'Tutorial completion metadata is incomplete'
    if short:
        assert capture.get('short_preview') and len(capture['chapters'])>=3, 'Compact preview must include startup, the complete tutorial and normal home menu'
        assert capture.get('natural_motion') and capture.get('external_menu_hidden_for_capture'), 'Tutorial preview must use paced motion and hide the editor recovery button'
        assert all(frame.get('external_menu_visible') is False for frame in capture['frames']), 'External Menu button appeared in tutorial capture'
        assert [chapter['title'] for chapter in capture['chapters'][:3]]==['Startup / launch screen','Complete tutorial','Main menu outside tutorial'], 'Compact preview chapters are missing or out of order'
        home=[frame for frame in capture['frames'] if frame.get('menu_page')=='home' and frame.get('menu_stage')==0 and frame['step']=='Done']
        assert len(home)>=90, 'Compact preview must finish with at least three seconds of the normal home menu'


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def go2_qualification(path):
    """Bind the showcase recording to the actual qualified host, detector and fixture."""
    value=json.loads(Path(path).read_text())
    assert value.get('result')=='passed' and value.get('final_qualification') is True and value.get('host_tested') and value.get('actual_unchanged_armodule'), 'Go2 review needs a passed actual-ARModule/final-host proof'
    required={'production_tls_qr_bootstrap_pinned_identity','camera_authenticated_worker_actual_tag_raster','continuous_stationary_camera_qualification_has_no_window_flicker','live_costmap_texture_dependency_matches_installed_dimos_occupancy_producer',
              'canonical_stop_latch_rotates_identity','latched_navigation_admission_rejected','resume_waits_for_native_recovery_acknowledgement','stale_resume_epoch_and_stop_identity_rejected','competing_resume_releases_latch_without_replaying_motion','explicit_stop_resume_uses_current_canonical_identity','hidden_workspace_reacquires_before_explicit_resume','resume_never_replays_prior_motion',
              'host_confirm_exactly_once_native_effective_destination','bounded_pose_stream_skew_preserves_binding_and_terminal_outcome','fresh_post_completion_reacquisition','room_robot_pose_changes_with_native_motion','passive_xr_viewer_disconnect_does_not_stop_foreign_owned_goal',
              'passive_xr_source_intents_preserve_foreign_owned_goal','owned_seek_stops_motion_once_without_goal_replay','frozen_draft_source_view_change_retires_lease_without_motion',
              'foreign_planning_draft_heartbeat_expiry_preserves_owned_motion','foreign_planning_draft_source_view_retirement_preserves_owned_motion','foreign_planning_draft_ar_control_reconnect_preserves_owned_motion',
              'owned_adjusted_goal_ar_control_loss_stops_with_observer_retained','ordered_distinct_foreign_committed_replacement_protected',
              'foreign_committed_goal_survives_draft_source_generation_retirement','superseded_owner_ar_control_reconnect_never_stops_replacement',
              'passive_owned_retire_preserves_foreign_motion','frozen_draft_owned_retire_releases_lease_without_stopping_foreign_motion',
              'owned_workspace_sync_preserves_foreign_motion','invalid_workspace_stop_scope_rejected_without_effect','explicit_default_workspace_hide_stops_foreign_goal'}
    assert required<=set(value.get('cases',[])), 'Go2 review qualification is incomplete'
    assert value.get('cycles',0)>=20, 'Go2 review needs at least20 native/camera journeys'
    assert value.get('physical_robot_connected') is False, 'Software review must explicitly identify its synthetic native fixture'
    inputs=value.get('inputs',{})
    assert len(inputs)>=6, 'Go2 source/host/config/worker provenance is incomplete'
    for name,expected in inputs.items():
        source=Path(name)
        assert source.is_absolute() and source.is_file() and digest(source)==expected, 'Go2 qualified input changed: '+name
    return value


def go2_screenshots(output, stage, frames):
    """Select actual rendered states; never substitute a pose mockup for the camera journey."""
    from PIL import Image
    selected=[]
    for name,kind,phase,caption in [
        ('13-go2-stationary-outline.png','outline',None,'Fresh stationary Go2 outline; Unity rendering with a calibrated synthetic camera fixture'),
        ('14-go2-confirm.png','confirm','Frozen','Frozen costmap destination with explicit Confirm and Cancel'),
        ('15-go2-executing.png','moving','Executing','Confirmed navigation; robot outline suppressed during motion'),
        ('16-go2-reacquired.png','reacquired',None,'Fresh visual reacquisition after confirmed stopping')]:
        candidates=[f for f in frames if f.get('go2_demo_stage')==kind and (phase is None or f.get('go2_phase')==phase)
                    and (kind not in {'outline','reacquired'} or f.get('go2_outline_eligible') is True)
                    and (stage/'frames'/f['file']).is_file()]
        assert candidates, 'Go2 review rendered state missing: '+kind
        frame=candidates[min(len(candidates)-1,int(len(candidates)*.7))]
        with Image.open(stage/'frames'/frame['file']) as source:source.save(screenshot_path(output,name))
        selected.append((name,caption))
    return selected


def runtime_identity(project):
    roots = [project / 'Assets/RerunXRUnityClient' / name for name in ('Runtime', 'Resources', 'Shaders')]
    roots.append(project / 'Packages/com.rerunxr.client/Runtime')
    roots.append(project / 'Assets/Plugins/Android/RerunXRSpeech.androidlib')
    roots.append(project / 'Assets/XR/Settings')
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
    for name in ('ReviewWalkthroughCapture','ReviewFrameEncoder','ReviewCaptureClock','ReviewNarrationAudit','PreferenceVerificationScope'):
        for suffix in ('.cs','.cs.meta'):
            relative='Assets/RerunXRUnityClient/Editor/'+name+suffix
            path=project/relative
            assert path.is_file(), 'Walkthrough recorder source input missing: '+relative
            identity[relative]=digest(path)
    for suffix in ('.cs','.cs.meta'):
        relative='Assets/RerunXRUnityClient/Runtime/PresentationTime'+suffix
        path=project/relative
        assert path.is_file(), 'Walkthrough recorder source input missing: '+relative
        identity[relative]=digest(path)
    return dict(sorted(identity.items()))


def go2_live_identity(project,entry='RerunXR.Spikes.Editor.Go2LiveVerification.Run'):
    """Exact production runtime and live driver inputs, excluding SDK caches and unrelated scripts."""
    project=Path(project)
    identity=runtime_identity(project)
    name=entry.split('.')[-2]
    assert name in {'Go2LiveVerification','ReviewWalkthroughCapture'}, 'Unsupported Go2 live proof entrypoint'
    required=[
        'Assets/RerunXRUnityClient/Replay.unity',
        'Assets/RerunXRUnityClient/Editor/'+name+'.cs',
        'Assets/RerunXRUnityClient/Editor/Go2DemoReviewSequence.cs',
        'Assets/RerunXRUnityClient/Editor/PreferenceVerificationScope.cs',
        'Assets/RerunXRUnityClient/Editor/WalkingSkeletonBuild.cs',
        'Packages/manifest.json','Packages/packages-lock.json','Packages/com.rerunxr.client/package.json',
        'ProjectSettings/ProjectSettings.asset','ProjectSettings/GraphicsSettings.asset',
        'ProjectSettings/QualitySettings.asset','ProjectSettings/TimeManager.asset',
    ]
    if name=='ReviewWalkthroughCapture':identity.update(walkthrough_recorder_identity(project))
    for relative in required:
        path=project/relative
        assert path.is_file(), 'Go2 live source input missing: '+relative
        identity[relative]=digest(path)
        if path.with_suffix(path.suffix+'.meta').is_file():identity[relative+'.meta']=digest(path.with_suffix(path.suffix+'.meta'))
    for directory in ['Assets/RerunXRUnityClient/Settings','Assets/Plugins/macOS']:
        for path in (project/directory).rglob('*'):
            if path.is_file():identity[str(path.relative_to(project))]=digest(path)
    return dict(sorted(identity.items()))


def bind_go2_live_proof(project,before,proof_path,entry='RerunXR.Spikes.Editor.Go2LiveVerification.Run'):
    after=go2_live_identity(project,entry)
    assert before==after, 'Production Unity source changed during the Go2 live journey'
    proof_path=Path(proof_path)
    proof=json.loads(proof_path.read_text())
    assert proof.get('result')=='passed' and proof.get('go2_demo_completed') is True, 'Go2 live journey is incomplete'
    journey=proof.get('go2_demo_proof') if entry.endswith('ReviewWalkthroughCapture.Run') else proof.get('proof')
    assert isinstance(journey,dict) and journey.get('moving_camera_oracle') is True, 'Live proof omitted moved-robot camera placement verification'
    if entry.endswith('Go2LiveVerification.Run'):
        assert proof.get('actual_pinned_host_camera_worker_path') is True and proof.get('production_rendering') is True, 'Live proof did not use the production pinned camera/rendering path'
        assert proof.get('physical_headset_verified') is False, 'Unity software evidence must identify its runtime'
    return {'entry':entry,'runtime_source_files':before,
            'runtime_source_identity_sha256':hashlib.sha256(json.dumps(before,sort_keys=True,separators=(',',':')).encode()).hexdigest(),
            'proof':str(proof_path.resolve()),'proof_sha256':digest(proof_path),'physical_headset_verified':False}


EDITOR_CAPTURE_PATH='Assets/RerunXRUnityClient/Runtime/PresentationTime.cs'


def android_capture_source(raw):
    """Remove exactly one literal Editor-only branch; reject every other directive."""
    markers=(b'#if UNITY_EDITOR\n',b'#else\n',b'#endif\n')
    lines=raw.splitlines(keepends=True)
    directives=[line for line in lines if line.lstrip().startswith(b'#')]
    assert directives==list(markers), 'Editor capture equivalence requires exactly one literal balanced UNITY_EDITOR block'
    first=lines.index(markers[0]); otherwise=lines.index(markers[1]); last=lines.index(markers[2])
    assert first<otherwise<last, 'Editor capture directives are out of order'
    assert otherwise>first+1 and last>otherwise+1, 'Editor capture branches must be nonempty'
    return b''.join(lines[:first]+lines[otherwise+1:last]+lines[last+1:])


def validate_editor_capture_equivalence(project,proof,qualified=None):
    """A one-file Android-equivalence receipt never relaxes another source check."""
    project=Path(project)
    assert proof.get('schema')==1 and proof.get('path')==EDITOR_CAPTURE_PATH, 'Invalid Editor capture equivalence scope'
    baseline=proof['qualified_source_utf8'].encode('utf-8'); current=proof['editor_source_utf8'].encode('utf-8')
    assert hashlib.sha256(baseline).hexdigest()==proof['qualified_raw_sha256'], 'Editor capture baseline hash differs'
    assert hashlib.sha256(current).hexdigest()==proof['editor_raw_sha256'], 'Editor capture current hash differs'
    assert (project/EDITOR_CAPTURE_PATH).read_bytes()==current, 'Editor capture runtime source changed'
    source_map=Path(proof['qualified_source_identity'])
    assert source_map.is_file() and digest(source_map)==proof['qualified_source_identity_sha256'], 'Qualified source identity changed'
    actual={str(Path(name).resolve()):value for name,value in json.loads(source_map.read_text())['files'].items()}
    if qualified is not None:assert actual==qualified, 'Editor capture qualification map differs'
    assert actual.get(str(project/EDITOR_CAPTURE_PATH))==proof['qualified_raw_sha256'], 'Editor capture baseline was not APK-qualified'
    processed=android_capture_source(current)
    assert processed==baseline, 'Android capture source differs from the APK-qualified bytes'
    assert hashlib.sha256(processed).hexdigest()==proof['android_source_sha256'], 'Android capture equivalence hash differs'
    assert proof.get('android_byte_identical') is True, 'Android source equivalence was not established'
    return proof


def create_editor_capture_equivalence(project,source_map):
    """Recover only the Git HEAD source whose bytes match the saved APK qualification."""
    project=Path(project).resolve(); source_map=Path(source_map).resolve()
    repo=Path(subprocess.check_output(['git','rev-parse','--show-toplevel'],text=True).strip()).resolve()
    relative=str((project/EDITOR_CAPTURE_PATH).relative_to(repo))
    baseline=subprocess.check_output(['git','show','HEAD:'+relative])
    current=(project/EDITOR_CAPTURE_PATH).read_bytes()
    proof=dict(schema=1,path=EDITOR_CAPTURE_PATH,qualified_source_utf8=baseline.decode('utf-8'),
        editor_source_utf8=current.decode('utf-8'),qualified_raw_sha256=hashlib.sha256(baseline).hexdigest(),
        editor_raw_sha256=hashlib.sha256(current).hexdigest(),android_source_sha256=hashlib.sha256(android_capture_source(current)).hexdigest(),
        android_byte_identical=True,qualified_source_identity=str(source_map),qualified_source_identity_sha256=digest(source_map),
        baseline_origin='git HEAD, admitted only by the existing APK-qualified source hash',
        baseline_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip())
    return validate_editor_capture_equivalence(project,proof)


def assert_qualified_runtime(project, identity, qualified, editor_equivalence=None):
    accepted=False
    for relative,value in identity.items():
        path=project/relative
        if path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc'} or 'Resources' in path.parts or relative.startswith(('Assets/Plugins/Android/','Assets/XR/Settings/')):
            if qualified.get(str(path))!=value and relative==EDITOR_CAPTURE_PATH and editor_equivalence is not None:
                validate_editor_capture_equivalence(project,editor_equivalence,qualified)
                assert editor_equivalence['editor_raw_sha256']==value, 'Editor capture identity differs'
                accepted=True
            else:assert qualified.get(str(path))==value, f'APK runtime differs: {relative}'
    return editor_equivalence if accepted else None


def audit_editor_capture_equivalence(project,audit):
    path=Path(audit)/'editor-capture-equivalence.json'
    return validate_editor_capture_equivalence(project,json.loads(path.read_text())) if path.is_file() else None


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
    for short,title in ((True,'Complete tutorial'),(False,'Extended walkthrough')):
        names=review_names(short);metadata=review_meta_path(output,names['review'])
        if not metadata.is_file() or not (output/names['video']).is_file():continue
        item=normalize_review_screenshots(output,json.loads(metadata.read_text()))
        chapters=''.join(f'<li>{chapter["seconds"]:.1f}s — {html.escape(chapter["title"])}</li>' for chapter in item.get('chapters',[]))
        identity=html.escape(item.get('commit') or item.get('capture_base_commit') or 'unbound')
        package=f'<p>Qualified APK: <code>{html.escape(item["apk"])}</code></p>' if item.get('apk') else '<p>Video-only review; no APK built.</p>'
        cards.append(f'<article><h2>{title}</h2><video controls preload="metadata" src="{names["video"]}"></video><ul>{chapters}</ul><p>Source: <code>{identity}</code> · Video SHA256: <code>{item["video_sha256"]}</code></p>{package}<p>Language: {html.escape(item.get("language","en"))}</p></article>')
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
    if review.get('go2_qualification'):go2_qualification(review_meta_path(output,review['go2_qualification']))
    assert review.get('video_only') or review.get('runtime_code_matches_qualified_apk') is True, 'APK qualification is required for APK review builds'
    name=names['runtime'] if short or review.get('video_only') else 'qualified-runtime.json'
    expected=json.loads(review_meta_path(output,name).read_text())
    assert runtime_identity(project)==expected, 'Runtime differs from the inspected walkthrough'
    assert review.get('recorder_sources')==walkthrough_recorder_identity(project), 'Recorder sources differ from the inspected walkthrough; record the walkthrough again'
    if review.get('editor_capture_equivalence'):
        validate_editor_capture_equivalence(project,review['editor_capture_equivalence'])
    if not review.get('video_only'):
        if EDITOR_CAPTURE_PATH in expected:
            qualified_source=Path(review['apk_source_identity'])
            assert digest(qualified_source)==review['apk_source_identity_sha256'], 'APK source qualification changed after capture'
            qualified={str(Path(name).resolve()):value for name,value in json.loads(qualified_source.read_text())['files'].items()}
            assert_qualified_runtime(project,expected,qualified,review.get('editor_capture_equivalence'))
        assert digest(Path(review['apk']))==review['apk_sha256'], 'Qualified APK changed after capture'
    assert digest(output/names['video'])==review['video_sha256'], 'Walkthrough changed after capture'
    narration=json.loads(review_meta_path(output,names['narration-verification.json']).read_text())
    assert narration.get('verifier_sha256')==digest(Path(__file__).with_name('verify-walkthrough-narration.py')), 'Narration verifier changed; re-verify retained capture before binding or reuse'
    assert narration['result']=='passed' and narration['video_sha256']==review['video_sha256'], 'Narration qualification differs from the inspected video'
    assert digest(review_meta_path(output,names['narration-stem.f32']))==narration['speech_stem_sha256'], 'Narration PCM evidence changed'
    for key,name in (('capture_sha256','capture.json'),('narration_sha256','narration.json')):
        if key in narration:
            assert digest(review_meta_path(output,names[name]))==narration[key], 'Narration proof differs: '+name
    if not short and review.get('tutorial_video_sha256'):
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
    parser.add_argument('--go2-evidence',type=Path,help='Passed final-host showcase proof; append its live production Unity journey')
    parser.add_argument('--language',choices=['en','zh-Hans'],default='en',help='Language for UI, authored narration and assistant replies')
    parser.add_argument('--associate-apk',action='store_true',help='Attach the qualified APK to existing unchanged video-only media without re-recording')
    parser.add_argument('--bind-commit',action='store_true',help='Bind inspected pre-commit media to the final unchanged source commit')
    parser.add_argument('--short',action='store_true',help='Create tutorial-walkthrough.mp4: paced complete tutorial and normal home menu, without the external Menu button; preserves extended walkthrough; requires --video-only')
    parser.add_argument('--video-only',action='store_true',help='Create both tutorial-walkthrough.mp4 and extended walkthrough.mp4 without associating an APK; --short creates only the tutorial member first')
    parser.add_argument('--reuse-capture',action='store_true',help='Finalize the unchanged, already captured runtime after a media packaging retry')
    parser.add_argument('--keep-staging',action='store_true',help='Keep raw frames until the encoded video is visually inspected')
    args = parser.parse_args()
    go2_evidence=go2_qualification(args.go2_evidence) if args.go2_evidence else None
    if go2_evidence and not os.environ.get('RERUN_XR_GO2_REVIEW_CODE'):parser.error('Run --go2-evidence through verify-go2-demo.py --review with its owned live host')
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
        captured=json.loads(review_meta_path(output,names['runtime']).read_text());assert runtime_identity(project)==captured,'Runtime differs from the recorded video'
        audit=builds/'ui-audit';apk=audit/'android/audio/rerun-xr-replay.apk';qualification=json.loads((audit/'bundled-apk.json').read_text())
        assert qualification['result']=='passed' and digest(apk)==qualification['apk_sha256'],'APK qualification changed'
        qualified={str(Path(name).resolve()):value for name,value in json.loads((audit/'source-identity.json').read_text())['files'].items()}
        editor_equivalence=assert_qualified_runtime(project,captured,qualified,audit_editor_capture_equivalence(project,audit))
        if editor_equivalence:review['editor_capture_equivalence']=editor_equivalence
        review.update(video_only=False,apk=str(apk),apk_sha256=qualification['apk_sha256'],runtime_code_matches_qualified_apk=True,apk_source_identity=str(audit/'source-identity.json'),apk_source_identity_sha256=digest(audit/'source-identity.json'))
        if not args.short:write_review_json(output,'qualified-runtime.json',captured)
        write_review_json(output,names['review'],review);write_review_index(output)
        print(json.dumps({'apk':str(apk),'existing_video_preserved':True,'runtime_matches':True},indent=2));return 0
    if args.bind_commit:
        project=Path('clients/unity').resolve()
        review=load_review_for_binding(output,project,args.short)
        paths=['clients/unity/Assets/RerunXRUnityClient/'+name for name in ('Runtime','Resources','Shaders')]+['clients/unity/Packages/com.rerunxr.client/Runtime']+['clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib','clients/unity/Assets/Plugins/Android/rerunxr-sherpa.aar.meta','clients/unity/Assets/XR/Settings']
        assert not subprocess.check_output(['git','status','--porcelain','--',*paths],text=True).strip(), 'Commit runtime changes before binding review media'
        review['commit']=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
        commit_time=int(subprocess.check_output(['git','show','-s','--format=%ct','HEAD'],text=True))
        members=[(args.short,review)]
        if not args.short and review.get('tutorial_video_sha256'):members.append((True,load_review_for_binding(output,project,True)))
        for short,member in members:
            member_names=review_names(short)
            assert commit_time>=int((output/member_names['video']).stat().st_mtime), 'Walkthrough must be created before the final commit'
            member.update(commit=review['commit'],capture_before_commit=True,commit_bound=True,bound_at=datetime.now(timezone.utc).isoformat())
        for short,member in members:write_review_json(output,review_names(short)['review'],member)
        write_review_index(output)
        print(json.dumps({'commit':review['commit'],'existing_videos_preserved':[review_names(short)['video'] for short,_ in members],'captured_runtime_unchanged':True},indent=2))
        return 0
    project=Path('clients/unity').resolve()
    tutorial=None
    if not args.short:
        tutorial=ensure_tutorial_review(output,project,args.language)
    stage = builds / ('tutorial-review-capture' if args.short else 'review-capture')
    if stage.exists() and not args.reuse_capture:
        raise RuntimeError(f'Capture staging already exists; inspect its owner before reusing: {stage}')
    stage.mkdir(exist_ok=args.reuse_capture)
    project = Path('clients/unity').resolve()
    original_runtime = runtime_identity(project)
    original_recorder = walkthrough_recorder_identity(project)
    audit = builds / 'ui-audit'
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    editor_equivalence=audit_editor_capture_equivalence(project,audit)
    if not args.video_only:
        qualification = json.loads((audit / 'bundled-apk.json').read_text())
        assert qualification['result'] == 'passed' and digest(apk) == qualification['apk_sha256']
        qualified = {str(Path(name).resolve()): value for name, value in json.loads((audit / 'source-identity.json').read_text())['files'].items()}
        editor_equivalence=assert_qualified_runtime(project,original_runtime,qualified,editor_equivalence)
    configuration = json.loads((Path.home() / '.config/rerun-xr/workspace.json').read_text())
    editor = development / 'Applications/Unity' / configuration['unity_version'] / 'Unity.app/Contents/MacOS/Unity'
    spec = importlib.util.spec_from_file_location('review_source_snapshot', 'scripts/verify-image-owners.py')
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    if not args.reuse_capture:
        (stage/'runtime-identity.json').write_text(json.dumps(original_runtime,indent=2)+'\n')
        (stage/'recorder-identity.json').write_text(json.dumps(original_recorder,indent=2)+'\n')
        inventory = helper.snapshot(project, stage / 'source-backup')
        environment = dict(os.environ, RERUN_XR_REVIEW_CAPTURE=str(stage), RERUN_XR_UI_LANGUAGE=args.language)
        if go2_evidence and not args.short:environment['RERUN_XR_GO2_REVIEW']='1'
        else:environment.pop('RERUN_XR_GO2_REVIEW',None)
        environment.pop('RERUN_XR_NATURAL_PLAYTHROUGH',None)
        if args.short:environment['RERUN_XR_SHORT_REVIEW']='1'
        else:environment.pop('RERUN_XR_SHORT_REVIEW',None)
        try:
            subprocess.run([str(editor), '-batchmode', '-projectPath', str(project), '-buildTarget', 'Android',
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
    if go2_evidence and not args.short:
        assert capture.get('go2_demo_completed') is True, 'Go2 review must complete actual production input and calibrated camera journey'
        assert any(chapter.get('title')=='Go2 live showcase' for chapter in capture['chapters']), 'Go2 review chapter missing'
        assert go2_qualification(args.go2_evidence)==go2_evidence, 'Go2 inputs changed during review capture'
        write_review_json(output,'go2-qualification.json',go2_evidence)
    frames = capture['frames']
    assert sum(f['step']=='Boot' for f in frames)>=100, 'Startup animation frames missing'
    assert all(abs(f['seconds']-i/30)<1e-6 for i,f in enumerate(frames)), 'Capture skipped a simulation frame'
    if not args.short:
        assert any(f.get('point_draws',0)>0 and f.get('menu_stage')==10 for f in frames), 'Normal replay has no LiDAR draw submission'
        menu_pages={frame.get('menu_page') for frame in frames if frame.get('menu_stage',-1)>=0}
        assert {'home','local-library','connect','settings'}<=menu_pages, f'Menu walkthrough pages missing: {menu_pages}'
        assert len(frames) >= 100 and len(capture['chapters']) >= 7, 'Walkthrough sections are incomplete'
        example_index=json.loads((project/'Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json').read_text())
        translations=json.loads((project/'Assets/RerunXRUnityClient/Resources/RerunXR/Localization/zh-Hans.json').read_text()) if args.language=='zh-Hans' else {}
        titles={entry['id']:translations.get(entry['title'],entry['title']) for entry in example_index['recordings']}
        for intro_stage,identity in [(9,'go2-moving'),(12,'arkit-scenes'),(14,'urdf'),(16,'dicom-mri')]:
            introductions=[frame for frame in frames if frame.get('menu_stage')==intro_stage and frame.get('step')=='Robot']
            assert introductions and all(frame.get('example')==titles[identity] for frame in introductions), 'Wrong or missing example introduction: '+identity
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
        review['recorder_sources']=original_recorder
        if editor_equivalence:review['editor_capture_equivalence']=editor_equivalence
        if go2_evidence and not args.short:review['go2_qualification']='go2-qualification.json'
        review.update(video_file=names['video'],runtime_metadata=names['runtime'],capture_profile='paced-complete-tutorial/1' if args.short else 'extended-review/1')
        if tutorial is not None:review['tutorial_video_sha256']=tutorial['video_sha256']
        write_review_json(output,names['runtime'],original_runtime);write_review_json(output,names['review'],review)
        from PIL import Image
        selected=[]
        for name,step in [('01-launch.png','Boot'),('02-invitation.png','Welcome'),('03-go2-sensors.png','Robot'),('04-3d-data.png','Scale')]:
            if args.short:name='tutorial-'+name
            candidates=[frame for frame in frames if frame['step']==step and frame.get('menu_stage',-1)<0 and (stage/'frames'/frame['file']).exists()]
            if candidates:
                frame=candidates[min(len(candidates)-1,int(len(candidates)*.7))]
                with Image.open(stage/'frames'/frame['file']) as im:im.save(screenshot_path(output,name))
                selected.append((name,step))
        data_frames=[f for f in frames if f.get('menu_stage')==10 and f['step']=='Done' and (stage/'frames'/f['file']).exists()]
        if data_frames:
            with Image.open(stage/'frames'/data_frames[-1]['file']) as im:im.save(screenshot_path(output,'08-replay-data.png'))
            selected.append(('08-replay-data.png','Replay data without tutorial highlighting'))
        if not args.short:
            for name,source in [('05-readme.png','go2-readme.png'),('06-graph.png','go2-graph.png'),('07-entities.png','recorded-entities.png')]:
                shutil.copy2(audit/'onboarding'/source,screenshot_path(output,name));selected.append((name,name[3:-4]))
        if go2_evidence and not args.short:selected.extend(go2_screenshots(output,stage,frames))
        review['screenshots']=[dict(file=screenshot_reference(name),caption=caption) for name,caption in selected]
        write_review_json(output,names['review'],review)
        for name in ['capture.log','capture.json']:shutil.copy2(stage/name,review_meta_path(output,names[name],write=True))
        write_review_index(output)
        print(json.dumps(review,indent=2),flush=True)
        remove_old_review(output,[name for name,_ in selected],True)
        if args.keep_staging:return 0
        raise RuntimeError('Raw frames retained for visual inspection; use --keep-staging')
    audit = builds / 'ui-audit'
    selected = [('01-launch.png', 'onboarding/boot.png', 'Startup / launch screen'),
                ('02-tutorial-welcome.png', 'onboarding/welcome.png', 'Reusable tour invitation'),
                ('03-go2-sensors.png', 'onboarding/robot-sensors.png', 'Go2 model and persistent sensor callouts'),
                ('04-main-menu.png', 'home.png', 'Main menu gallery'),
                ('05-3d-data.png', 'onboarding/scale-highlight.png', 'Guided 3D data interaction'),
                ('06-settings.png', 'settings.png', 'Settings'),
                ('07-go2-readme.png', 'onboarding/go2-readme.png', 'Illustrated Go2 document'),
                ('08-entities.png', 'onboarding/recorded-entities.png', 'Recorded entities and Windows subsection'),
                ('09-graph.png', 'onboarding/go2-graph.png', 'Track time and All graph controls'),
                ('10-robot-gaze.png', 'onboarding/robot-gaze.png', 'Look at the recorded robot before grabbing'),
                ('11-explore-freely.png', 'onboarding/explore-freely.png', 'Tour completion screen'),
                ('12-immersive-intro.png', 'onboarding/intro.png', 'Narration with black brush backdrops')]
    for name, source, _ in selected:
        shutil.copy2(audit / source, screenshot_path(output,name))
    from PIL import Image
    for name,step in [('01-launch.png','Boot'),('02-tutorial-welcome.png','Welcome'),('03-go2-sensors.png','Robot'),('05-3d-data.png','Scale'),('10-robot-gaze.png','LocateRobot'),('11-explore-freely.png','Explore'),('12-immersive-intro.png','Introduction')]:
        candidates=[f for f in frames if f['step']==step and f.get('menu_stage',-1)<0 and (stage/'frames'/f['file']).exists()]
        assert candidates, 'Review step missing: '+step
        frame=min(candidates,key=lambda f:abs(f['seconds']-1.8)) if step=='Boot' else candidates[min(len(candidates)-1,int(len(candidates)*.65))]
        with Image.open(stage/'frames'/frame['file']) as im:im.save(screenshot_path(output,name))
    menu_frames=[f for f in frames if f.get('menu_stage')==0 and f.get('menu_page')=='home' and (stage/'frames'/f['file']).exists()]
    settings_frames=[f for f in frames if f.get('menu_stage',-1)>=0 and f.get('menu_page')=='settings' and (stage/'frames'/f['file']).exists()]
    assert menu_frames and settings_frames, 'Real menu review frames missing'
    for name,frame in [('04-main-menu.png',menu_frames[-1]),('06-settings.png',settings_frames[len(settings_frames)//2])]:
        with Image.open(stage/'frames'/frame['file']) as im:im.save(screenshot_path(output,name))
    if go2_evidence:selected.extend((name,None,caption) for name,caption in go2_screenshots(output,stage,frames))
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    qualification = json.loads((audit / 'bundled-apk.json').read_text())
    assert digest(apk) == qualification['apk_sha256']
    write_review_json(output,'qualified-runtime.json',original_runtime)
    review = dict(language=args.language,created_at=datetime.now(timezone.utc).isoformat(),commit_bound=False,capture_base_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),capture='Unity production rendering with scripted interactions; not physical-headset footage',
                  commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(), apk=str(apk),
                  apk_sha256=qualification['apk_sha256'], duration_seconds=round(total, 2), frame_count=len(frames),
                  chapters=chapters, screenshots=[dict(file=screenshot_reference(name), caption=caption) for name, _, caption in selected],
                  video_sha256=digest(video), runtime_sources_unchanged=True, runtime_code_matches_qualified_apk=True, installation='Deferred until explicitly requested')
    review.update(review_layout(output))
    review['recorder_sources']=original_recorder
    review.update(apk_source_identity=str(audit/'source-identity.json'),apk_source_identity_sha256=digest(audit/'source-identity.json'))
    if editor_equivalence:review['editor_capture_equivalence']=editor_equivalence
    if go2_evidence:review['go2_qualification']='go2-qualification.json'
    review.update(video_file=names['video'],runtime_metadata='qualified-runtime.json',tutorial_video_sha256=tutorial['video_sha256'])
    write_review_json(output,'review.json',review)
    links = ''.join(f'<figure><a href="{screenshot_reference(name)}"><img src="{screenshot_reference(name)}" alt="{html.escape(caption)}"></a><figcaption>{html.escape(caption)}</figcaption></figure>' for name, _, caption in selected)
    chapter_list = ''.join(f'<li><button onclick="const v=document.querySelector(\'video\');v.currentTime={item["seconds"]};v.play()">{int(item["seconds"]) // 60:02d}:{int(item["seconds"]) % 60:02d} — {html.escape(item["title"])}</button></li>' for item in chapters)
    (output / 'index.html').write_text(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Rerun XR — Review Data</title>
<style>body{{margin:40px auto;padding:0 24px;max-width:1200px;background:#171616;color:#f1efeb;font:16px system-ui}}h1{{font-size:32px}}p{{color:#bbb}}video{{width:100%;max-height:75vh;background:black;border-radius:12px}}section{{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:20px}}figure{{margin:0}}img{{width:100%;border-radius:8px}}figcaption{{padding:10px 0}}button{{background:#292828;color:#f1efeb;border:1px solid #555;padding:10px;border-radius:6px;cursor:pointer}}ul{{display:flex;gap:12px;list-style:none;padding:0;flex-wrap:wrap}}a{{color:#b58cff}}</style>
<h1>Rerun XR — Review Data</h1><p>Unity-rendered application walkthrough. Scripted interactions; not physical-headset footage.</p>
<video controls preload="metadata" src="walkthrough.mp4"></video><ul>{chapter_list}</ul>{voice_auditions_html(output)}<section>{links}</section>
<p><a href="{html.escape(os.path.relpath(apk, output))}">Qualified APK — install when requested</a></p>
<p>Build: <code>{qualification['apk_sha256'][:16]}</code> · Source: <code>{review['commit'][:8]}</code> · HMD installation deferred.</p></html>''')
    write_review_index(output)
    remove_old_review(output,[name for name,_,_ in selected],False)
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
