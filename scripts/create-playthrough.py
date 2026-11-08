#!/usr/bin/env python3
"""Record a separate paced tutorial + ARKit playthrough from the committed review build."""
import hashlib,importlib.util,json,os,subprocess
from pathlib import Path

def load(name,path):
 spec=importlib.util.spec_from_file_location(name,path);module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);return module

def main():
 dev=Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT']);builds=Path(os.environ['RERUN_XR_BUILDS']);output=dev/'Review Data';stage=builds/'playthrough-capture';project=Path('clients/unity').resolve()
 review=json.loads((output/'review.json').read_text());commit=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
 assert review.get('commit_bound') and review['commit']==commit,'Bind the main review to the final commit first'
 assert not subprocess.check_output(['git','status','--porcelain'],text=True).strip(),'Commit changes before the second recording'
 helper=load('playthrough_snapshot','scripts/verify-image-owners.py');media=load('playthrough_identity','scripts/create-review.py');identity=media.runtime_identity(project)
 assert identity==json.loads((output/('captured-runtime.json' if review.get('video_only') else 'qualified-runtime.json')).read_text())
 stage.mkdir();inventory=helper.snapshot(project,stage/'source-backup')
 config=json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text());editor=dev/'Applications/Unity'/config['unity_version']/'Unity.app/Contents/MacOS/Unity'
 try:
  subprocess.run([str(editor),'-batchmode','-projectPath',str(project),'-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.ReviewWalkthroughCapture.Run','-logFile',str(stage/'capture.log')],env=dict(os.environ,RERUN_XR_REVIEW_CAPTURE=str(stage),RERUN_XR_NATURAL_PLAYTHROUGH='1'),check=True,timeout=1800)
 finally:
  restored=helper.restore(project,stage/'source-backup',inventory);assert restored['original_files_preserved'] and media.runtime_identity(project)==identity,'Recording modified runtime sources'
 capture=json.loads((stage/'capture.json').read_text());assert capture['result']=='passed' and capture['tutorial_completed'] and capture['normal_menu_completed'],capture.get('error')
 required={'Welcome','Introduction','Go2','Robot','Sees','LocateRobot','Move','Scale','Camera','Play','RobotPlayback','Entities','Costmap','Wrist','Finish','Explore','Done'}
 observed={frame['step'] for frame in capture['frames'] if frame.get('menu_stage',-1)<0};assert required<=observed, f'Tutorial steps missing: {required-observed}'
 duration=len(capture['frames'])/30;assert 85<=duration<=110, f'Unexpected playthrough duration: {duration}'
 assert any(f['menu_stage']==2 and f['step']=='Done' and 'arkit' in (f.get('example') or '').lower() for f in capture['frames']),'ARKit scene was not rendered'
 video=output/'playthrough.mp4'
 subprocess.run(['ffmpeg','-v','warning','-y','-i',str(stage/'rendered.mp4'),'-f','f32le','-ar',str(capture['audio_sample_rate']),'-ac','2','-i',str(stage/'audio.f32'),'-c:v','copy','-c:a','aac','-b:a','160k','-t',str(duration),'-movflags','+faststart',str(video)],check=True)
 subprocess.run(['ffmpeg','-v','error','-i',str(video),'-f','null','-'],check=True)
 metadata=dict(commit=commit,duration_seconds=duration,capture='Unity production rendering with paced scripted gestures and smooth camera motion; not physical-headset footage',video_sha256=hashlib.sha256(video.read_bytes()).hexdigest(),apk_sha256=review['apk_sha256'],chapters=capture['chapters'],tutorial_completed=True,arkit_scene_rendered=True)
 (output/'playthrough.json').write_text(json.dumps(metadata,indent=2)+'\n')
 index=output/'index.html';index.write_text(index.read_text()+'<h2>Short tutorial and ARKit playthrough</h2><video controls src="playthrough.mp4" style="width:100%"></video>')
 print(json.dumps(metadata,indent=2))
if __name__=='__main__':main()
