#!/usr/bin/env python3
"""Create user review media: real launch, complete tutorial, and normal menu navigation.

Run with scripts/dev run -- python3 scripts/create-review.py.
The qualified APK is not rebuilt or installed. Disposable frames are removed
only after the encoded video and the source restoration have been checked.
"""
import argparse
import hashlib
import html
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def runtime_identity(project):
    roots = [project / 'Assets/RerunXRUnityClient' / name for name in ('Runtime', 'Resources', 'Shaders')]
    roots.append(project / 'Packages/com.rerunxr.client/Runtime')
    return {str(p.relative_to(project)): digest(p) for root in roots for p in root.rglob('*') if p.is_file()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    development = Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    if importlib.util.find_spec('websockets') is None:
        return subprocess.call([str(development / 'Caches/python/rgbd-verification/bin/python'), __file__, *sys.argv[1:]])
    output = (args.output or development / 'Review Data').resolve()
    output.mkdir(parents=True, exist_ok=True)
    stage = builds / 'review-capture'
    if stage.exists():
        raise RuntimeError(f'Capture staging already exists; inspect its owner before reusing: {stage}')
    stage.mkdir()
    project = Path('clients/unity').resolve()
    original_runtime = runtime_identity(project)
    audit = builds / 'ui-audit'
    apk = audit / 'android/audio/rerun-xr-replay.apk'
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
    inventory = helper.snapshot(project, stage / 'source-backup')
    environment = dict(os.environ, RERUN_XR_REVIEW_CAPTURE=str(stage))
    try:
        subprocess.run([str(editor), '-batchmode', '-projectPath', str(project), '-buildTarget', 'Android',
                        '-burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run',
                        '-logFile', str(stage / 'capture.log')], env=environment, check=True, timeout=360)
    finally:
        restoration = helper.restore(project, stage / 'source-backup', inventory)
        (output / 'source-restoration.json').write_text(json.dumps(restoration, indent=2) + '\n')
        if not restoration['original_files_preserved'] or runtime_identity(project) != original_runtime:
            raise RuntimeError('Review capture changed application sources; inspect the retained staging evidence')
    capture = json.loads((stage / 'capture.json').read_text())
    assert capture['result'] == 'passed' and capture['tutorial_completed'] and capture['normal_menu_completed'], capture
    frames = capture['frames']
    assert len(frames) >= 100 and len(capture['chapters']) == 3, 'Walkthrough sections are incomplete'
    concat = stage / 'frames.ffconcat'
    lines = ['ffconcat version 1.0']
    for i, frame in enumerate(frames):
        name = str(stage / 'frames' / frame['file']).replace("'", "'\\''")
        duration = frames[i + 1]['seconds'] - frame['seconds'] if i + 1 < len(frames) else .05
        lines += [f"file '{name}'", f'duration {max(.001, duration):.6f}']
    concat.write_text('\n'.join(lines) + '\n')
    total = frames[-1]['seconds'] - frames[0]['seconds'] + .05
    chapters = []
    filters = ['fps=30', 'drawbox=x=0:y=0:w=iw:h=52:color=black@0.85:t=fill']
    font = project / 'Assets/RerunXRUnityClient/Resources/RerunXR/Fonts/Inter-Medium.otf'
    for i, chapter in enumerate(capture['chapters']):
        begin = max(0, chapter['seconds'] - frames[0]['seconds'])
        end = capture['chapters'][i + 1]['seconds'] - frames[0]['seconds'] if i + 1 < len(capture['chapters']) else total
        title = f"{i + 1}. {chapter['title']}"
        filters.append(f"drawtext=fontfile='{font}':text='{title}':x=24:y=13:fontsize=22:fontcolor=white:enable='between(t,{begin:.3f},{end:.3f})'")
        chapters.append(dict(title=chapter['title'], seconds=round(begin, 2)))
    video = output / 'walkthrough.mp4'
    startup = project / 'Assets/RerunXRUnityClient/Resources/RerunXR/Brand/Startup.wav'
    subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'warning', '-y', '-f', 'concat', '-safe', '0', '-i', str(concat),
                    '-i', str(startup), '-vf', ','.join(filters), '-af', 'volume=0.65,apad', '-t', str(total),
                    '-c:v', 'libx264', '-preset', 'fast', '-crf', '18', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-b:a', '160k',
                    '-movflags', '+faststart', str(video)], check=True)
    probe = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-show_format', '-show_streams', '-of', 'json', str(video)]))
    assert abs(float(probe['format']['duration']) - total) < .5
    assert any(stream.get('codec_name') == 'h264' for stream in probe['streams'])
    audit = builds / 'ui-audit'
    selected = [('01-launch.png', 'onboarding/boot.png', 'Startup / launch screen'),
                ('02-tutorial-welcome.png', 'onboarding/welcome.png', 'Tutorial welcome'),
                ('03-tutorial-3d.png', 'onboarding/spatial-silhouette.png', 'Guided 3D interaction'),
                ('04-main-menu.png', 'home.png', 'Main menu gallery'),
                ('05-timeline.png', 'timeline.png', 'Simplified timeline'),
                ('06-settings.png', 'settings.png', 'Settings')]
    for name, source, _ in selected:
        shutil.copy2(audit / source, output / name)
    apk = audit / 'android/audio/rerun-xr-replay.apk'
    qualification = json.loads((audit / 'bundled-apk.json').read_text())
    assert digest(apk) == qualification['apk_sha256']
    review = dict(capture='Unity production rendering with scripted interactions; not physical-headset footage',
                  commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(), apk=str(apk),
                  apk_sha256=qualification['apk_sha256'], duration_seconds=round(total, 2), frame_count=len(frames),
                  chapters=chapters, screenshots=[dict(file=name, caption=caption) for name, _, caption in selected],
                  video_sha256=digest(video), runtime_sources_unchanged=True, runtime_code_matches_qualified_apk=True, installation='Deferred until explicitly requested')
    (output / 'review.json').write_text(json.dumps(review, indent=2) + '\n')
    links = ''.join(f'<figure><a href="{name}"><img src="{name}" alt="{html.escape(caption)}"></a><figcaption>{html.escape(caption)}</figcaption></figure>' for name, _, caption in selected)
    chapter_list = ''.join(f'<li><button onclick="const v=document.querySelector(\'video\');v.currentTime={item["seconds"]};v.play()">{int(item["seconds"]) // 60:02d}:{int(item["seconds"]) % 60:02d} — {html.escape(item["title"])}</button></li>' for item in chapters)
    (output / 'index.html').write_text(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Rerun XR — Review Data</title>
<style>body{{margin:40px auto;padding:0 24px;max-width:1200px;background:#171616;color:#f1efeb;font:16px system-ui}}h1{{font-size:32px}}p{{color:#bbb}}video{{width:100%;max-height:75vh;background:black;border-radius:12px}}section{{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:20px}}figure{{margin:0}}img{{width:100%;border-radius:8px}}figcaption{{padding:10px 0}}button{{background:#292828;color:#f1efeb;border:1px solid #555;padding:10px;border-radius:6px;cursor:pointer}}ul{{display:flex;gap:12px;list-style:none;padding:0;flex-wrap:wrap}}a{{color:#b58cff}}</style>
<h1>Rerun XR — Review Data</h1><p>Unity-rendered application walkthrough. Scripted interactions; not physical-headset footage.</p>
<video controls preload="metadata" src="walkthrough.mp4"></video><ul>{chapter_list}</ul><section>{links}</section>
<p><a href="{html.escape(os.path.relpath(apk, output))}">Qualified APK — install when requested</a></p>
<p>Build: <code>{qualification['apk_sha256'][:16]}</code> · Source: <code>{review['commit'][:8]}</code> · HMD installation deferred.</p></html>''')
    shutil.copy2(stage / 'capture.log', output / 'capture.log')
    shutil.copy2(stage / 'capture.json', output / 'capture.json')
    print(json.dumps(review, indent=2), flush=True)
    # Encoded video, screenshots, metadata and capture log are the retained evidence.
    shutil.rmtree(stage)
    return 0


if __name__ == '__main__':
    sys.exit(main())
