#!/usr/bin/env python3
"""Exercise installed host executables with no global install or external service."""
import argparse,asyncio,hashlib,json,os,socket,struct,subprocess,tempfile,time,urllib.request,wave
from pathlib import Path
import websockets
async def check(binary:Path,output:Path,go2_python=None,build_receipt=None):
 output.parent.mkdir(parents=True,exist_ok=True)
 worker=binary.with_name('rerun-xr-audio-worker');assert worker.is_file(), 'Audio decoder sibling missing'
 worker_version=subprocess.check_output([str(worker),'--version'],text=True,timeout=5).strip();assert worker_version.startswith('rerun-xr-audio-worker ')and worker_version.endswith(' SDK da3164fcb09437b5b32375460a8626cd3f960ddd')
 # Helper protocol must remain bounded even on malformed input, without a system FFmpeg.
 rejected=json.loads(subprocess.check_output([str(worker)],input=b'{}',timeout=5));assert rejected['ready']is None and rejected['error']
 # Real installed bounded decoder must decode known samples, not merely reject JSON.
 fixture=Path(__file__).resolve().parents[1]/'tests/fixtures/host-distribution/audio-worker.wav';reference=json.loads(fixture.with_suffix('.json').read_text());assert hashlib.sha256(fixture.read_bytes()).hexdigest()==reference['sha256']
 with tempfile.TemporaryDirectory(prefix='worker-decode-',dir=output.parent)as scratch:
  decoded=Path(scratch)/'decoded';request=dict(encoded=str(fixture.resolve()),output=str(decoded.resolve()),media_type='audio/wav',source_hash=reference['source_blake3'],max_disk_bytes=1024*1024)
  reply=json.loads(subprocess.check_output([str(worker)],input=json.dumps(request).encode(),timeout=10));assert reply['error']is None,reply
  ready=reply['ready'];assert (ready['source_rate'],ready['source_channels'],ready['source_frames'],ready['output_rate'],ready['output_channels'],ready['output_frames'])==(16000,1,16000,48000,2,48000)
  with wave.open(str(fixture))as wav:original=struct.unpack('<16000h',wav.readframes(16000))
  pcm=(decoded/'pcm.i16').read_bytes();assert len(pcm)==48000*4
  # Integer source positions coincide exactly with every third stereo output frame.
  for i,value in enumerate(original):assert struct.unpack_from('<hh',pcm,i*3*4)==(value,value)
  worker_decode_sha256=hashlib.sha256(pcm).hexdigest()
 version=subprocess.check_output([str(binary),'--version'],text=True,timeout=120).strip();assert '0.39.'in version,version;assert worker_version.split()[1]==version.split()[1],'Installed host/worker versions differ'
 audio_doctor=json.loads(subprocess.check_output([str(binary),'--doctor'],text=True,timeout=10));assert audio_doctor['audio']['available']and audio_doctor['audio']['max_rust_heap_bytes']==33554432,audio_doctor['audio']
 missing_env=dict(os.environ,PATH='/nonexistent-rerun-xr-path');missing_env.pop('RERUN_XR_FFMPEG',None)
 missing=json.loads(subprocess.check_output([str(binary),'--doctor'],text=True,env=missing_env,timeout=15));assert missing['ffmpeg']['available']is False and missing['ffmpeg']['required']is False and missing['ffmpeg']['reason'];assert missing['protocol']=='rerun-xr/1'
 invalid=dict(os.environ,RERUN_XR_FFMPEG='/nonexistent-rerun-xr-ffmpeg');bad=json.loads(subprocess.check_output([str(binary),'--doctor'],text=True,env=invalid,timeout=15));assert not bad['ffmpeg']['available']and bad['ffmpeg']['source']=='RERUN_XR_FFMPEG'
 output.parent.mkdir(parents=True,exist_ok=True)
 with tempfile.TemporaryDirectory(prefix='decoder-probe-',dir=output.parent)as scratch:
  fake=Path(scratch)/'ffmpeg';fake.write_text('#!/bin/sh\nprintf \"ffmpeg version packaging-probe\\n\"\n');fake.chmod(0o755)
  assert subprocess.check_output([str(fake)],text=True,timeout=30).strip()=='ffmpeg version packaging-probe'
  unset=dict(os.environ);unset.pop('PATH',None);unset.pop('RERUN_XR_FFMPEG',None);no_path=json.loads(subprocess.check_output([str(binary),'--doctor'],env=unset,cwd=scratch,text=True,timeout=15));assert not no_path['ffmpeg']['available'],'Unset PATH must not execute a same-directory program'
  probe_env=dict(os.environ,RERUN_XR_FFMPEG=str(fake));valid=json.loads(subprocess.check_output([str(binary),'--doctor'],env=probe_env,text=True,timeout=5));assert valid['ffmpeg']['available']and valid['ffmpeg']['version']=='ffmpeg version packaging-probe',valid
  fake.write_text('#!/bin/sh\nexec /bin/sleep 20\n');started=time.monotonic();bounded=json.loads(subprocess.check_output([str(binary),'--doctor'],env=probe_env,text=True,timeout=5));assert not bounded['ffmpeg']['available']and'timed out'in bounded['ffmpeg']['reason']and time.monotonic()-started<4
 with tempfile.TemporaryDirectory(prefix='audio-probe-',dir=output.parent)as scratch:
  fake=Path(scratch)/'worker';fake.write_text("#!/bin/sh\necho 'rerun-xr-audio-worker wrong SDK wrong'\n");fake.chmod(0o755)
  audio_env=dict(os.environ,RERUN_XR_AUDIO_WORKER=str(fake),RERUN_XR_FFMPEG='/no-optional-ffmpeg')
  mismatch=json.loads(subprocess.check_output([str(binary),'--doctor'],env=audio_env,text=True,timeout=5));assert not mismatch['audio']['available']and 'version/SDK'in mismatch['audio']['reason']
  fake.write_text('#!/bin/sh\nexec /bin/sleep 20\n');started=time.monotonic();stalled=json.loads(subprocess.check_output([str(binary),'--doctor'],env=audio_env,text=True,timeout=5));assert not stalled['audio']['available']and 'timed out'in stalled['audio']['reason']and time.monotonic()-started<4
  audio_env['RERUN_XR_AUDIO_WORKER']='relative-worker'
  relative=json.loads(subprocess.check_output([str(binary),'--doctor'],env=audio_env,text=True,timeout=5));assert not relative['audio']['available'],'Relative override must not discover an installed/PATH worker'
 with socket.socket()as reserved:reserved.bind(('127.0.0.1',0));port=reserved.getsockname()[1]
 env=dict(missing_env);env.pop('RERUN_XR_TOKEN',None);log=output.with_suffix('.server.log');output.parent.mkdir(parents=True,exist_ok=True)
 with log.open('w')as stream:
  process=subprocess.Popen([str(binary),'--fixture','--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery','--no-pin-relay'],env=env,stdout=stream,stderr=subprocess.STDOUT)
  try:
   deadline=time.monotonic()+120
   while True:
    assert process.poll()is None,'Installed server stopped; see '+str(log)
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1)as response:assert response.status==200;break
    except OSError:pass
    assert time.monotonic()<deadline,'Installed server startup timeout';await asyncio.sleep(.1)
   uri=f'ws://127.0.0.1:{port}/ws'
   async with websockets.connect(uri,max_size=2*1024*1024)as client:
    await client.send(json.dumps(dict(type='hello_request',protocol='rerun-xr/1',token='wrong',ts_client=0))+'\n')
    admitted=json.loads(await asyncio.wait_for(client.recv(),15));assert admitted['type']=='hello',admitted
   async with websockets.connect(uri,max_size=2*1024*1024)as client:
    await client.send(json.dumps(dict(type='hello_request',protocol='rerun-xr/1',ts_client=0,max_minor=1,extensions=[]))+'\n')
    scene=None;hello=None
    for _ in range(32):
     message=json.loads(await asyncio.wait_for(client.recv(),20));assert message['type']!='error',message
     if message['type']=='hello':hello=message;assert hello['server']['version'].startswith('0.39.')and hello['server']['rerun_version']=='0.39.0'
     if message['type']=='scene':scene=message;break
    assert scene and hello,'Installed server omitted initial protocol/scene';assert scene['entities'],'No actual fixture source was extracted';ids=[value for e in scene['entities']for value in e.get('blob_ids',[])]
    assert ids,'Installed server omitted binary resources';await client.send(json.dumps(dict(type='blob_request',blob_ids=ids[:1]))+'\n')
    while True:
     frame=await asyncio.wait_for(client.recv(),20)
     if isinstance(frame,bytes):break
     message=json.loads(frame);assert message['type']!='error',message
    assert len(frame)>24,'Installed binary payload was truncated'
   result=dict(result='passed',audio_worker_decode_frames=48000,audio_worker_pcm_sha256=worker_decode_sha256,audio_worker_fixture_synthetic=True,audio_worker_version_identity=True,audio_worker_probe_deadline=True,binary=str(binary),version=version,protocol='rerun-xr/1',ffmpeg_optional_missing=True,invalid_ffmpeg_override_explicit=True,ffmpeg_probe_deadline=True,unset_path_ignores_working_directory=True,health=True,obsolete_auth_fields_ignored=True,unauthenticated_connection_accepted=True,scene_entities=len(scene['entities']),binary_resource_bytes=len(frame),hardware_verified=False)
   if go2_python is not None:
    # The ordinary fixture has finished; do not keep a second host resident during the optional showcase proof.
    process.terminate();await asyncio.to_thread(process.wait,10)
    assert go2_python.is_absolute() and go2_python.is_file(),'Go2 interpreter must be an existing absolute path; ordinary installs require no Python detector environment'
    with tempfile.TemporaryDirectory(prefix='go2-doctor-',dir=output.parent) as scratch:
     config=Path(scratch)/'showcase.json'
     config.write_text(json.dumps(dict(schema=1,ar_endpoint='ws://127.0.0.1:9',rerun_proxy='rerun+http://127.0.0.1:9/proxy',python=str(go2_python),same_stack=True)))
     # Doctor imports the actual worker embedded in the INSTALLED executable, without AR/network.
     doctor=json.loads(subprocess.check_output([str(binary),'--doctor','--go2-showcase',str(config)],text=True,timeout=45))
     showcase=doctor['go2_showcase'];assert showcase['available'] is True and showcase['detector']['type']=='ready',showcase
     assert showcase['detector']['version']==1 and showcase['detector']['dictionary']=='DICT_APRILTAG_36h11' and showcase['detector']['marker_id']==0 and showcase['detector']['size_m']==.056
    # Exercise the installed host's plain camera lane and embedded subprocess, never a source-only Python detector.
    golden=output.with_name(output.stem+'-go2')
    subprocess.run([str(go2_python),str(Path(__file__).with_name('verify-go2-demo.py')),'--dimos-python',str(go2_python),'--server',str(binary),'--cycles','1','--output',str(golden)]+(['--build-receipt',str(build_receipt)] if build_receipt else []),check=True,timeout=240)
    proof=json.loads((golden/'verification.json').read_text());assert proof['result']=='passed' and proof['host_tested'] and proof['cycles']==1,proof
    required={'camera_session_worker_actual_tag_raster','host_confirm_exactly_once_native_effective_destination','fresh_post_completion_reacquisition'}
    assert required<=set(proof['cases']),'Installed Go2 worker journey incomplete'
    result['go2_showcase']=dict(result='passed',python=str(go2_python),python_bundled=False,detector_protocol=1,profile_hash=showcase['detector']['profile_hash'],doctor_without_robot=True,installed_embedded_worker_actual_frame_roundtrip=True,golden_evidence=str(golden/'verification.json'),golden_evidence_sha256=hashlib.sha256((golden/'verification.json').read_bytes()).hexdigest())
   output.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2));return result
  finally:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
if __name__=='__main__':
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--binary',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--build-receipt',type=Path,help='Exact-source successful build receipt or packaged BUILD.json for optional Go2 golden');parser.add_argument('--go2-python',type=Path,help='Optional installed DimOS Python: qualify embedded Go2 detector using a real frame through the installed host');args=parser.parse_args();asyncio.run(check(args.binary,args.output,args.go2_python,args.build_receipt))
