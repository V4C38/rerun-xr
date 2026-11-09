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

REQUIRED_TUTORIAL_STEPS = ('Boot','Welcome','Introduction','Go2','Robot','Sees','LocateRobot','Move','Scale','Camera','Play','RobotPlayback','Entities','Costmap','Wrist','Finish','Explore','Done')


def validate_tutorial_capture(capture, short):
    """Require the complete demonstrated tour, including in compact previews."""
    assert capture['result']=='passed' and capture['tutorial_completed'] and capture['normal_menu_completed'], capture
    tutorial_frames=[frame for frame in capture['frames'] if frame.get('menu_stage',-1)<0]
    observed={frame['step'] for frame in tutorial_frames}
    missing=set(REQUIRED_TUTORIAL_STEPS)-observed
    assert not missing, f'Complete tutorial steps missing: {sorted(missing)}'
    assert set(capture.get('tutorial_steps',()))>=set(REQUIRED_TUTORIAL_STEPS), 'Tutorial completion metadata is incomplete'
    if short:
        assert capture.get('short_preview') and len(capture['chapters'])>=3, 'Compact preview must include startup, the complete tutorial and normal home menu'
        assert [chapter['title'] for chapter in capture['chapters'][:3]]==['Startup / launch screen','Complete tutorial','Main menu outside tutorial'], 'Compact preview chapters are missing or out of order'
        home=[frame for frame in capture['frames'] if frame.get('menu_page')=='home' and frame.get('menu_stage')==0 and frame['step']=='Done']
        assert len(home)>=90, 'Compact preview must finish with at least three seconds of the normal home menu'


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def runtime_identity(project):
    roots = [project / 'Assets/RerunXRUnityClient' / name for name in ('Runtime', 'Resources', 'Shaders')]
    roots.append(project / 'Packages/com.rerunxr.client/Runtime')
    roots.append(project / 'Assets/Plugins/Android/RerunXRSpeech.androidlib')
    files = [p for root in roots for p in root.rglob('*') if p.is_file()]
    speech_runtime = project / 'Assets/Plugins/Android/rerunxr-sherpa.aar'
    if speech_runtime.is_file():
        files.append(speech_runtime)
    return {str(p.relative_to(project)): digest(p) for p in sorted(set(files))}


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


def load_review_for_binding(output, project):
    """Read-only provenance gate, shared by binding and fixture qualification."""
    review=json.loads(review_meta_path(output,'review.json').read_text())
    assert review.get('video_only') or review.get('runtime_code_matches_qualified_apk') is True, 'APK qualification is required for APK review builds'
    name='captured-runtime.json' if review.get('video_only') else 'qualified-runtime.json'
    expected=json.loads(review_meta_path(output,name).read_text())
    assert runtime_identity(project)==expected, 'Runtime differs from the inspected walkthrough'
    if not review.get('video_only'):
        assert digest(Path(review['apk']))==review['apk_sha256'], 'Qualified APK changed after capture'
    assert digest(output/'walkthrough.mp4')==review['video_sha256'], 'Walkthrough changed after capture'
    narration=json.loads(review_meta_path(output,'narration-verification.json').read_text())
    assert narration['result']=='passed' and narration['video_sha256']==review['video_sha256'], 'Narration qualification differs from the inspected video'
    assert digest(review_meta_path(output,'narration-stem.f32'))==narration['speech_stem_sha256'], 'Narration PCM evidence changed'
    for key,name in (('capture_sha256','capture.json'),('narration_sha256','narration.json')):
        if key in narration:
            assert digest(review_meta_path(output,name))==narration[key], 'Narration proof differs: '+name
    return normalize_review_screenshots(output,review)


def review_cleanup_candidates(output, screenshots, video_only):
    """Keep organized evidence/audio directories; prune obsolete generated review images."""
    keep={"walkthrough.mp4","index.html","review.json","capture.json","capture.log", "source-restoration.json","cleanup.json","installation.json","narration.json","narration-stem.f32","narration-verification.json"}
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
    parser.add_argument('--associate-apk',action='store_true',help='Attach the qualified APK to existing unchanged video-only media without re-recording')
    parser.add_argument('--bind-commit',action='store_true',help='Bind inspected pre-commit media to the final unchanged source commit')
    parser.add_argument('--short',action='store_true',help='Capture startup, the complete narrated tutorial and a brief normal home menu, omitting extended post-tour browsing; requires --video-only')
    parser.add_argument('--video-only',action='store_true',help='Create the normal Unity walkthrough without building or associating an APK')
    parser.add_argument('--reuse-capture',action='store_true',help='Finalize the unchanged, already captured runtime after a media packaging retry')
    parser.add_argument('--keep-staging',action='store_true',help='Keep raw frames until the encoded video is visually inspected')
    args = parser.parse_args()
    if args.short and not args.video_only:parser.error("--short requires --video-only; it does not build an APK")
    subprocess.run([sys.executable,'scripts/prepare-authored-narration.py','--verify'],check=True)
    development = Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    if importlib.util.find_spec('websockets') is None:
        return subprocess.call([str(development / 'Caches/python/rgbd-verification/bin/python'), __file__, *sys.argv[1:]])
    output = (args.output or development / 'Review Data').resolve()
    output.mkdir(parents=True, exist_ok=True)
    if args.associate_apk:
        review=normalize_review_screenshots(output,json.loads(review_meta_path(output,'review.json').read_text()));project=Path('clients/unity').resolve()
        captured=json.loads(review_meta_path(output,'captured-runtime.json').read_text());assert runtime_identity(project)==captured,'Runtime differs from the recorded video'
        assert digest(output/'walkthrough.mp4')==review['video_sha256'],'Recorded video changed'
        audit=builds/'ui-audit';apk=audit/'android/audio/rerun-xr-replay.apk';qualification=json.loads((audit/'bundled-apk.json').read_text())
        assert qualification['result']=='passed' and digest(apk)==qualification['apk_sha256'],'APK qualification changed'
        qualified={str(Path(name).resolve()):value for name,value in json.loads((audit/'source-identity.json').read_text())['files'].items()}
        for relative,value in captured.items():
            path=project/relative
            if path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc'}:assert qualified.get(str(path))==value,f'APK runtime differs: {relative}'
        review.update(video_only=False,apk=str(apk),apk_sha256=qualification['apk_sha256'],runtime_code_matches_qualified_apk=True)
        write_review_json(output,'qualified-runtime.json',captured);write_review_json(output,'review.json',review)
        index=(output/'index.html').read_text().replace('Video-only review; no APK built.',f'Qualified APK: <code>{html.escape(str(apk))}</code>')
        (output/'index.html').write_text(index);print(json.dumps({'apk':str(apk),'existing_video_preserved':True,'runtime_matches':True},indent=2));return 0
    if args.bind_commit:
        project=Path('clients/unity').resolve()
        review=load_review_for_binding(output,project)
        paths=['clients/unity/Assets/RerunXRUnityClient/'+name for name in ('Runtime','Resources','Shaders')]+['clients/unity/Packages/com.rerunxr.client/Runtime']+['clients/unity/Assets/Plugins/Android/RerunXRSpeech.androidlib','clients/unity/Assets/Plugins/Android/rerunxr-sherpa.aar.meta']
        assert not subprocess.check_output(['git','status','--porcelain','--',*paths],text=True).strip(), 'Commit runtime changes before binding review media'
        review['commit']=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
        commit_time=int(subprocess.check_output(['git','show','-s','--format=%ct','HEAD'],text=True))
        assert commit_time>=int((output/'walkthrough.mp4').stat().st_mtime), 'Walkthrough must be created before the final commit'
        review['capture_before_commit']=True
        review['commit_bound']=True
        review['bound_at']=datetime.now(timezone.utc).isoformat()
        write_review_json(output,'review.json',review)
        index=(output/'index.html').read_text()
        index=re.sub(r'Source: <code[^>]*>[^<]*</code>',f"Source: <code>{review['commit'][:8]}</code>",index,count=1)
        (output/'index.html').write_text(index)
        print(json.dumps({'commit':review['commit'],'existing_video_preserved':True,'captured_runtime_unchanged':True},indent=2))
        return 0
    stage = builds / 'review-capture'
    if stage.exists() and not args.reuse_capture:
        raise RuntimeError(f'Capture staging already exists; inspect its owner before reusing: {stage}')
    stage.mkdir(exist_ok=args.reuse_capture)
    project = Path('clients/unity').resolve()
    original_runtime = runtime_identity(project)
    audit = builds / 'ui-audit'
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    if not args.video_only:
        qualification = json.loads((audit / 'bundled-apk.json').read_text())
        assert qualification['result'] == 'passed' and digest(apk) == qualification['apk_sha256']
        qualified = {str(Path(name).resolve()): value for name, value in json.loads((audit / 'source-identity.json').read_text())['files'].items()}
        for relative, value in original_runtime.items():
            path = project / relative
            if path.suffix in {'.cs', '.shader', '.compute', '.hlsl', '.cginc'}:
                assert qualified.get(str(path)) == value, f'Runtime code differs from the qualified APK: {relative}'
    configuration = json.loads((Path.home() / '.config/rerun-xr/workspace.json').read_text())
    editor = development / 'Applications/Unity' / configuration['unity_version'] / 'Unity.app/Contents/MacOS/Unity'
    spec = importlib.util.spec_from_file_location('review_source_snapshot', 'scripts/verify-image-owners.py')
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    if not args.reuse_capture:
        inventory = helper.snapshot(project, stage / 'source-backup')
        environment = dict(os.environ, RERUN_XR_REVIEW_CAPTURE=str(stage))
        if args.short:environment['RERUN_XR_SHORT_REVIEW']='1'
        else:environment.pop('RERUN_XR_SHORT_REVIEW',None)
        try:
            subprocess.run([str(editor), '-batchmode', '-projectPath', str(project), '-buildTarget', 'Android',
                            '-burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run',
                            '-logFile', str(stage / 'capture.log')], env=environment, check=True, timeout=7500)
        finally:
            restoration = helper.restore(project, stage / 'source-backup', inventory)
            write_review_json(output,'source-restoration.json',restoration)
            if not restoration['original_files_preserved'] or runtime_identity(project) != original_runtime:
                raise RuntimeError('Review capture changed application sources; inspect the retained staging evidence')
    else:
        assert json.loads(review_meta_path(output,'source-restoration.json').read_text())['original_files_preserved'], 'Previous capture source restoration failed'
    capture = json.loads((stage / 'capture.json').read_text())
    validate_tutorial_capture(capture,args.short)
    frames = capture['frames']
    assert sum(f['step']=='Boot' for f in frames)>=100, 'Startup animation frames missing'
    assert all(abs(f['seconds']-i/30)<1e-6 for i,f in enumerate(frames)), 'Capture skipped a simulation frame'
    if not args.short:
        assert any(f.get('point_draws',0)>0 and f.get('menu_stage')==10 for f in frames), 'Normal replay has no LiDAR draw submission'
        menu_pages={frame.get('menu_page') for frame in frames if frame.get('menu_stage',-1)>=0}
        assert {'home','local-library','connect','settings'}<=menu_pages, f'Menu walkthrough pages missing: {menu_pages}'
        assert len(frames) >= 100 and len(capture['chapters']) >= 7, 'Walkthrough sections are incomplete'
        example_index=json.loads((project/'Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json').read_text())
        titles={entry['id']:entry['title'] for entry in example_index['recordings']}
        for intro_stage,identity in [(9,'go2-moving'),(12,'arkit-scenes'),(14,'urdf'),(16,'dicom-mri')]:
            introductions=[frame for frame in frames if frame.get('menu_stage')==intro_stage and frame.get('step')=='Robot']
            assert introductions and all(frame.get('example')==titles[identity] for frame in introductions), 'Wrong or missing example introduction: '+identity
    total=len(frames)/30.0
    chapters=[dict(title=c['title'],seconds=round(c['seconds'],2)) for c in capture['chapters']]
    video=output/'walkthrough.pending.mp4'
    subprocess.run(['ffmpeg','-hide_banner','-loglevel','warning','-y','-i',str(stage/'rendered.mp4'),'-f','f32le','-ar',str(capture.get('audio_sample_rate',48000)),'-ac','2','-i',str(stage/'audio.f32'),'-c:v','copy','-c:a','aac','-b:a','160k','-t',str(total),'-movflags','+faststart',str(video)],check=True)
    probe = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-show_format', '-show_streams', '-of', 'json', str(video)]))
    assert abs(float(probe['format']['duration']) - total) < .5
    assert any(stream.get('codec_name') == 'h264' for stream in probe['streams'])
    stream=next(s for s in probe['streams'] if s.get('codec_type')=='video')
    assert int(stream['nb_frames'])==len(frames), 'Encoded frame count differs from rendered frames'
    narration_python=development/'Caches/python/local-speech-g2p-verification/bin/python'
    if not narration_python.is_file():raise RuntimeError('Pinned local speech verification Python is required for walkthrough narration qualification')
    subprocess.run([str(narration_python),'scripts/verify-walkthrough-narration.py','--capture',str(stage),'--video',str(video),'--output',str(stage/'narration-verification.json')],check=True)
    video.replace(output/'walkthrough.mp4');video=output/'walkthrough.mp4'
    for name in ('narration.json','narration-stem.f32','narration-verification.json'):shutil.copy2(stage/name,review_meta_path(output,name,write=True))
    if args.video_only:
        review=dict(video_only=True,short_preview=args.short,tutorial_completed=capture['tutorial_completed'],tutorial_steps=capture['tutorial_steps'],normal_menu_completed=capture['normal_menu_completed'],created_at=datetime.now(timezone.utc).isoformat(),commit_bound=False,capture_base_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),apk=None,apk_sha256=None,capture='Unity production rendering; scripted interactions; not headset footage',duration_seconds=round(total,2),frame_count=len(frames),chapters=chapters,video_sha256=digest(video),runtime_sources_unchanged=True,runtime_code_matches_qualified_apk=False)
        review.update(review_layout(output))
        write_review_json(output,'captured-runtime.json',original_runtime);write_review_json(output,'review.json',review)
        from PIL import Image
        selected=[]
        for name,step in [('01-launch.png','Boot'),('02-invitation.png','Welcome'),('03-go2-sensors.png','Robot'),('04-3d-data.png','Scale')]:
            candidates=[frame for frame in frames if frame['step']==step and frame.get('menu_stage',-1)<0 and (stage/'frames'/frame['file']).exists()]
            if candidates:
                frame=candidates[min(len(candidates)-1,int(len(candidates)*.7))]
                with Image.open(stage/'frames'/frame['file']) as im:im.save(screenshot_path(output,name))
                selected.append((name,step))
        data_frames=[f for f in frames if f.get('menu_stage')==10 and f['step']=='Done' and (stage/'frames'/f['file']).exists()]
        if data_frames:
            with Image.open(stage/'frames'/data_frames[-1]['file']) as im:im.save(screenshot_path(output,'08-replay-data.png'))
            selected.append(('08-replay-data.png','Replay data without tutorial highlighting'))
        for name,source in [('05-readme.png','go2-readme.png'),('06-graph.png','go2-graph.png'),('07-entities.png','recorded-entities.png')]:
            shutil.copy2(audit/'onboarding'/source,screenshot_path(output,name));selected.append((name,name[3:-4]))
        review['screenshots']=[dict(file=screenshot_reference(name),caption=caption) for name,caption in selected]
        write_review_json(output,'review.json',review)
        for name in ['capture.log','capture.json']:shutil.copy2(stage/name,review_meta_path(output,name,write=True))
        chapters_html=''.join(f'<li>{item["seconds"]:.1f}s — {html.escape(item["title"])}</li>' for item in chapters)
        images=''.join(f'<figure><a href="{screenshot_reference(name)}"><img src="{screenshot_reference(name)}" style="width:100%"></a><figcaption>{html.escape(caption)}</figcaption></figure>' for name,caption in selected)
        review_title='Rerun XR complete tutorial preview' if args.short else 'Rerun XR walkthrough'
        review_scope='Startup, the complete narrated tutorial, and the normal home menu.' if args.short else 'Startup, the complete tutorial, normal menu navigation, and bundled examples.'
        (output/'index.html').write_text(f'<!doctype html><meta charset="utf-8"><title>{review_title}</title><body style="max-width:1200px;margin:30px auto;background:#171717;color:#eee;font:16px system-ui"><h1>{review_title}</h1><p>{review_scope} Real application rendering with scripted interactions; not physical-headset footage.</p><video controls src="walkthrough.mp4" style="width:100%"></video><ul>{chapters_html}</ul><p>Video-only review; no APK built.</p><p>Source: <code>{review['commit'][:8]}</code></p>{voice_auditions_html(output)}<section style="display:grid;grid-template-columns:1fr 1fr">{images}</section></body>')
        print(json.dumps(review,indent=2),flush=True)
        remove_old_review(output,[name for name,_ in selected],True)
        if args.short:
            shutil.copy2(video,output/'narrator-preview.mp4');shutil.copy2(review_meta_path(output,'review.json'),review_meta_path(output,'narrator-preview.json',write=True));shutil.copy2(review_meta_path(output,'captured-runtime.json'),review_meta_path(output,'narrator-preview-runtime.json',write=True))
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
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    qualification = json.loads((audit / 'bundled-apk.json').read_text())
    assert digest(apk) == qualification['apk_sha256']
    write_review_json(output,'qualified-runtime.json',original_runtime)
    review = dict(created_at=datetime.now(timezone.utc).isoformat(),commit_bound=False,capture_base_commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip(),capture='Unity production rendering with scripted interactions; not physical-headset footage',
                  commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(), apk=str(apk),
                  apk_sha256=qualification['apk_sha256'], duration_seconds=round(total, 2), frame_count=len(frames),
                  chapters=chapters, screenshots=[dict(file=screenshot_reference(name), caption=caption) for name, _, caption in selected],
                  video_sha256=digest(video), runtime_sources_unchanged=True, runtime_code_matches_qualified_apk=True, installation='Deferred until explicitly requested')
    review.update(review_layout(output))
    write_review_json(output,'review.json',review)
    links = ''.join(f'<figure><a href="{screenshot_reference(name)}"><img src="{screenshot_reference(name)}" alt="{html.escape(caption)}"></a><figcaption>{html.escape(caption)}</figcaption></figure>' for name, _, caption in selected)
    chapter_list = ''.join(f'<li><button onclick="const v=document.querySelector(\'video\');v.currentTime={item["seconds"]};v.play()">{int(item["seconds"]) // 60:02d}:{int(item["seconds"]) % 60:02d} — {html.escape(item["title"])}</button></li>' for item in chapters)
    (output / 'index.html').write_text(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Rerun XR — Review Data</title>
<style>body{{margin:40px auto;padding:0 24px;max-width:1200px;background:#171616;color:#f1efeb;font:16px system-ui}}h1{{font-size:32px}}p{{color:#bbb}}video{{width:100%;max-height:75vh;background:black;border-radius:12px}}section{{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:20px}}figure{{margin:0}}img{{width:100%;border-radius:8px}}figcaption{{padding:10px 0}}button{{background:#292828;color:#f1efeb;border:1px solid #555;padding:10px;border-radius:6px;cursor:pointer}}ul{{display:flex;gap:12px;list-style:none;padding:0;flex-wrap:wrap}}a{{color:#b58cff}}</style>
<h1>Rerun XR — Review Data</h1><p>Unity-rendered application walkthrough. Scripted interactions; not physical-headset footage.</p>
<video controls preload="metadata" src="walkthrough.mp4"></video><ul>{chapter_list}</ul>{voice_auditions_html(output)}<section>{links}</section>
<p><a href="{html.escape(os.path.relpath(apk, output))}">Qualified APK — install when requested</a></p>
<p>Build: <code>{qualification['apk_sha256'][:16]}</code> · Source: <code>{review['commit'][:8]}</code> · HMD installation deferred.</p></html>''')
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
