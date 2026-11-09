#!/usr/bin/env python3
"""Record a separate paced tutorial + ARKit playthrough from the committed review build."""
import argparse,hashlib,importlib.util,json,os,re,subprocess,sys
from pathlib import Path

def load(name,path):
 spec=importlib.util.spec_from_file_location(name,path);module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);return module

def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--apk',action='store_true',help='Associate the qualified APK when binding');parser.add_argument('--draft',action='store_true',help='Record before qualification/commit without associating an APK');parser.add_argument('--bind-commit',action='store_true',help='Bind existing inspected footage to the unchanged committed runtime');args=parser.parse_args()
 if importlib.util.find_spec('websockets') is None:
  return subprocess.call([str(Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])/'Caches/python/rgbd-verification/bin/python'),__file__,*sys.argv[1:]])
 dev=Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT']);builds=Path(os.environ['RERUN_XR_BUILDS']);output=dev/'Review Data';stage=builds/'playthrough-capture';project=Path('clients/unity').resolve()
 media=load('playthrough_identity','scripts/create-review.py');review=json.loads(media.review_meta_path(output,'review.json').read_text());commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
 if not args.draft:assert not subprocess.check_output(['git','status','--porcelain'],text=True).strip(),'Commit changes before binding or recording'
 helper=load('playthrough_snapshot','scripts/verify-image-owners.py');identity=media.runtime_identity(project)
 if args.bind_commit:
  metadata=json.loads(media.review_meta_path(output,'playthrough.json').read_text());assert identity==json.loads(media.review_meta_path(output,'playthrough-runtime.json').read_text()),'Runtime differs from the inspected recording'
  assert metadata['video_sha256']==hashlib.sha256((output/'playthrough.mp4').read_bytes()).hexdigest(),'Inspected video changed'
  commit_time=int(subprocess.check_output(['git','show','-s','--format=%ct','HEAD'],text=True));before_commit=commit_time>=int((output/'playthrough.mp4').stat().st_mtime)
  if not metadata.get('commit_bound'):assert before_commit,'Inspect the recording before the final commit'
  metadata['capture_before_commit']=before_commit
  if args.apk:
   audit=builds/'ui-audit';qualification=json.loads((audit/'bundled-apk.json').read_text());apk=audit/'android/audio/rerun-xr-replay.apk';assert qualification['result']=='passed' and media.digest(apk)==qualification['apk_sha256'],'APK qualification changed'
   qualified={str(Path(name).resolve()):value for name,value in json.loads((audit/'source-identity.json').read_text())['files'].items()}
   for relative,value in identity.items():
    path=project/relative
    if path.suffix in {'.cs','.shader','.compute','.hlsl','.cginc'}:assert qualified.get(str(path))==value,f'APK runtime differs: {relative}'
   metadata.update(apk=str(apk),apk_sha256=qualification['apk_sha256'],runtime_code_matches_qualified_apk=True)
  metadata.update(commit=commit,commit_bound=True);media.write_review_json(output,'playthrough.json',metadata);print(json.dumps(metadata,indent=2));return 0
 if not args.draft:
  assert review.get('commit_bound') and review['commit']==commit,'Bind the main review to the final commit first'
  assert identity==json.loads(media.review_meta_path(output,'captured-runtime.json' if review.get('video_only') else 'qualified-runtime.json').read_text())
 stage.mkdir();inventory=helper.snapshot(project,stage/'source-backup')
 config=json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text());editor=dev/'Applications/Unity'/config['unity_version']/'Unity.app/Contents/MacOS/Unity'
 try:
  subprocess.run([str(editor),'-batchmode','-projectPath',str(project),'-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run','-logFile',str(stage/'capture.log')],env=dict(os.environ,RERUN_XR_REVIEW_CAPTURE=str(stage),RERUN_XR_NATURAL_PLAYTHROUGH='1'),check=True,timeout=7500)
 finally:
  restored=helper.restore(project,stage/'source-backup',inventory);assert restored['original_files_preserved'] and media.runtime_identity(project)==identity,'Recording modified runtime sources'
 capture=json.loads((stage/'capture.json').read_text());assert capture['result']=='passed' and capture['tutorial_completed'] and capture['normal_menu_completed'],capture.get('error')
 required={'Welcome','Introduction','Go2','Robot','Sees','LocateRobot','Move','Scale','Camera','Play','RobotPlayback','Entities','Costmap','Wrist','Finish','Explore','Done'}
 observed={frame['step'] for frame in capture['frames'] if frame.get('menu_stage',-1)<0};assert required<=observed, f'Tutorial steps missing: {required-observed}'
 duration=len(capture['frames'])/30;assert 85<=duration<=110, f'Unexpected playthrough duration: {duration}'
 assert any(f['menu_stage']==2 and f['step']=='Done' and 'arkit' in (f.get('example') or '').lower() for f in capture['frames']),'ARKit scene was not rendered'
 video=output/'playthrough.pending.mp4'
 subprocess.run(['ffmpeg','-v','warning','-y','-i',str(stage/'rendered.mp4'),'-f','f32le','-ar',str(capture['audio_sample_rate']),'-ac','2','-i',str(stage/'audio.f32'),'-c:v','copy','-c:a','aac','-b:a','160k','-t',str(duration),'-movflags','+faststart',str(video)],check=True)
 subprocess.run(['ffmpeg','-v','error','-i',str(video),'-f','null','-'],check=True)
 video.replace(output/'playthrough.mp4');video=output/'playthrough.mp4'
 metadata=dict(commit=None if args.draft else commit,capture_base_commit=commit,commit_bound=not args.draft,duration_seconds=duration,capture='Unity production rendering with paced scripted gestures and smooth camera motion; not physical-headset footage',video_sha256=hashlib.sha256(video.read_bytes()).hexdigest(),apk_sha256=None if args.draft else review['apk_sha256'],chapters=capture['chapters'],tutorial_completed=True,arkit_scene_rendered=True)
 media.write_review_json(output,'playthrough-runtime.json',identity)
 media.write_review_json(output,'playthrough.json',metadata)
 index=output/'index.html';index.write_text(re.split(r'<h2>Short tutorial and ARKit playthrough',index.read_text(),maxsplit=1)[0]+'<h2>Short tutorial and ARKit playthrough</h2><video controls src="playthrough.mp4" style="width:100%"></video>')
 print(json.dumps(metadata,indent=2))
if __name__=='__main__':sys.exit(main())
