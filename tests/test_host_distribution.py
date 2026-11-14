"""Independent archive/license regressions; no host compilation or publishing."""
import asyncio, hashlib, importlib.util, json, os, subprocess, sys, tarfile, struct, tempfile, unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

ROOT=Path(__file__).resolve().parents[1]
def module(name, filename):
 spec=importlib.util.spec_from_file_location(name, ROOT/'scripts'/filename)
 result=importlib.util.module_from_spec(spec);spec.loader.exec_module(result);return result
build=module('host_archive','build-host-distribution.py')
licenses=module('host_licenses','build-host-notices.py')
public_source=module('host_public_source','verify-host-public-source.py')

class Packaging(unittest.TestCase):
 def setUp(self):
  parent=Path(os.environ['RERUN_XR_PACKAGE_TEST_ROOT']);parent.mkdir(parents=True,exist_ok=True)
  self.temp=tempfile.TemporaryDirectory(dir=parent);self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
 def write(self, name, data=b'x'):
  p=self.root/name;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(data);return p
 def test_actual_audio_worker_source_survives_archive(self):
  original=Path(os.environ['RERUN_XR_AUDIO_WORKER_SOURCE']);raw=original.read_bytes()
  rel='server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs';self.write(rel,raw)
  self.write('server/target/debug/old',b'build output');self.write('server/src/obj/data.rs',b'legitimate source')
  archive=self.root/'source.tar.gz';entries=[(str(p.relative_to(self.root)),p)for p in build.files(self.root/'server')]
  build.archive(archive,entries,1700000000)
  with tarfile.open(archive)as tar:
   self.assertEqual(tar.extractfile(rel).read(),raw)
   self.assertIn('server/src/obj/data.rs',tar.getnames());self.assertFalse(any('/target/'in p for p in tar.getnames()))
  self.assertIn('fn main',raw.decode());self.assertIn('run_stdio',raw.decode())
 def test_source_walk_does_not_follow_symlinks(self):
  source=self.write('source.rs');(self.root/'alias.rs').symlink_to(source)
  self.assertEqual(list(build.files(self.root)),[source])
 def test_archive_deterministic_order_mtimes_permissions(self):
  a=self.write('a.rs',b'first');b=self.write('b.sh',b'second');b.chmod(0o755)
  one=self.root/'one.tgz';two=self.root/'two.tgz';build.archive(one,[('b.sh',b),('a.rs',a)],1700000000)
  os.utime(a,(1800000000,1800000000));build.archive(two,[('a.rs',a),('b.sh',b)],1700000000)
  self.assertEqual(one.read_bytes(),two.read_bytes())
  with tarfile.open(one)as tar:
   self.assertEqual([(p.name,p.uid,p.gid,p.mtime,p.mode)for p in tar], [('a.rs',0,0,1700000000,0o644),('b.sh',0,0,1700000000,0o755)])
 def test_registry_cannot_inherit_unrelated_parent_license(self):
  root=self.root/'cache/crate';root.mkdir(parents=True);self.write('cache/LICENSE',b'unrelated')
  self.assertEqual(licenses.license_roots({'source':'registry+https://registry'},root),[root])
 def test_workspace_inheritance_stops_at_boundary(self):
  self.write('workspace/Cargo.toml',b'[workspace]\nmembers=[]\n');root=self.root/'workspace/crates/child';root.mkdir(parents=True)
  roots=licenses.license_roots({'source':None},root)
  self.assertEqual(roots[-1],self.root/'workspace');self.assertNotIn(self.root,roots)
 def test_project_mit_scope_excludes_vendored_and_external_path_dependencies(self):
  pkg={'id':'own','source':None,'manifest_path':str(ROOT/'server/crates/example/Cargo.toml')};metadata={'workspace_members':['own']}
  self.assertTrue(licenses.project_owned(pkg,metadata,ROOT))
  self.assertFalse(licenses.project_owned(dict(pkg,manifest_path=str(ROOT/'server/vendor/example/Cargo.toml')),metadata,ROOT))
  self.assertFalse(licenses.project_owned(dict(pkg,manifest_path=str(self.root/'external/Cargo.toml')),metadata,ROOT))
  self.assertFalse(licenses.project_owned(pkg,{'workspace_members':[]},ROOT))
 def test_notice_bundle_keeps_project_mit_separate_from_path_dependency_terms(self):
  own=dict(name='project-owned',version='1.0.0',id='own',source=None,manifest_path=str(ROOT/'server/crates/rerun-xr-server/Cargo.toml'),license=None)
  third_manifest=self.write('third-party/Cargo.toml',b'[package]\nname="third-party"\nversion="1.0.0"\n')
  self.write('third-party/LICENSE',b'original third-party terms')
  third=dict(name='third-party',version='1.0.0',id='third',source=None,manifest_path=str(third_manifest),license=None)
  meta=self.write('metadata.json',json.dumps({'packages':[own,third],'workspace_members':['own']}).encode());lock=self.write('Cargo.lock',b'package=[]\n')
  out=self.root/'notices';result=subprocess.run([sys.executable,str(ROOT/'scripts/build-host-notices.py'),'--metadata',str(meta),'--lock',str(lock),'--output',str(out)],capture_output=True,text=True)
  self.assertEqual(result.returncode,0,result.stderr)
  rows={p['name']:p for p in json.loads((out/'host-dependencies.json').read_text())['packages']}
  self.assertEqual(rows['project-owned']['license_declared'],'MIT');self.assertEqual(rows['third-party']['license_declared'],'NOASSERTION')
  self.assertIn(hashlib.sha256((ROOT/'LICENSE').read_bytes()).hexdigest(),[p['sha256']for p in rows['project-owned']['license_texts']])
  self.assertEqual([p['sha256']for p in rows['third-party']['license_texts']],[hashlib.sha256(b'original third-party terms').hexdigest()])
  self.assertIn('MIT-licensed',(out/'PROJECT_STATUS.txt').read_text())
 def test_registry_missing_terms_fails_even_with_parent_terms(self):
  crate=self.write('cache/crate/Cargo.toml',b'[package]\nname="example"\nversion="1.0.0"\n')
  self.write('cache/LICENSE',b'not the crate terms')
  meta=self.write('metadata.json',json.dumps({'packages':[dict(name='example',version='1.0.0',id='registry-example',source='registry+example',manifest_path=str(crate),license='MIT')]}).encode())
  lock=self.write('Cargo.lock',b'[[package]]\nname="example"\nversion="1.0.0"\nsource="registry+example"\n')
  command=[sys.executable,str(ROOT/'scripts/build-host-notices.py'),'--metadata',str(meta),'--lock',str(lock),'--output',str(self.root/'notices')]
  result=subprocess.run(command,capture_output=True,text=True);self.assertNotEqual(result.returncode,0)
  report=json.loads((self.root/'notices/host-dependencies.json').read_text());self.assertEqual(report['missing_license_texts'],['registry-example'])
  self.write('cache/crate/LICENSE',b'actual published crate terms')
  good=subprocess.run(command,capture_output=True,text=True);self.assertEqual(good.returncode,0,good.stderr)
  report=json.loads((self.root/'notices/host-dependencies.json').read_text());self.assertEqual(report['missing_license_texts'],[])
  self.assertEqual(report['packages'][0]['license_texts'][0]['sha256'],hashlib.sha256(b'actual published crate terms').hexdigest())
 def test_standalone_source_archive_preserves_every_qualification_input(self):
  required=list(build.QUALIFICATION_INPUTS)
  self.assertIn('packaging/host-install-tools.json',required)
  self.assertIn('LICENSE',required)
  self.assertIn('tests/test_host_distribution.py',required)
  self.assertIn('.github/workflows/host-distribution.yml',required)
  for name in required:self.write(name,('original:'+name).encode())
  self.write('private-recordings/go2.rrd',b'private source is not a distribution input')
  archive=self.root/'qualified-source.tgz';entries=[(str(p.relative_to(self.root)),p)for p in build.source_inputs(self.root)]
  build.archive(archive,entries,1700000000)
  with tarfile.open(archive)as tar:
   self.assertEqual(set(tar.getnames()),set(required))
   for name in required:self.assertEqual(tar.extractfile(name).read(),('original:'+name).encode())
 def test_missing_qualification_fixture_fails_before_packaging(self):
  for name in build.QUALIFICATION_INPUTS:self.write(name)
  build.validate_source_inputs(self.root)
  (self.root/'tests/fixtures/host-distribution/audio-worker.wav').unlink()
  with self.assertRaisesRegex(AssertionError,'audio-worker.wav'):
   build.validate_source_inputs(self.root)
 def test_public_source_pin_rejects_substitutions_and_truncation(self):
  source=self.write('public.rrd',b'original bytes')
  reference={'bytes':14,'sha256':hashlib.sha256(b'original bytes').hexdigest()}
  public_source.verify_source(source,reference)
  source.write_bytes(b'replaced bytes')
  with self.assertRaises(AssertionError):public_source.verify_source(source,reference)
  source.write_bytes(b'short')
  with self.assertRaises(AssertionError):public_source.verify_source(source,reference)
  source.write_bytes(b'original bytes')
  reference['sha256']='0'*64
  with self.assertRaises(AssertionError):public_source.verify_source(source,reference)
 def test_public_gate_uses_real_source_bytes_and_explicit_route_admission(self):
  source=public_source.provenance()
  self.assertEqual(source['sha256'],'07e10770c5b6838de015cae2d7d10f586c9253eee42802fff796ea053f7af9e5')
  self.assertEqual(source['bytes'],647365);self.assertTrue(source['official_rerun_synthetic_example'])
  self.assertFalse(source['authentic_robot_recording']);self.assertFalse(source['redistributed_recording'])
  workflow=(ROOT/'.github/workflows/host-distribution.yml').read_text()
  self.assertIn('scripts/verify-host-public-source.py',workflow);self.assertIn('--expect-routes',workflow)
  self.assertIn('routes=(native pip cargo binstall)',workflow);self.assertIn('routes+=(brew)',workflow)
  self.assertIn('public-source-proof/*.json',workflow)
  self.assertNotIn('go2-ar-nyboesgade',workflow);self.assertNotIn('public-source-cache/*',workflow)
 def test_public_gate_rejects_missing_route_before_source_download(self):
  args=SimpleNamespace(output=self.root/'proof',binary=['native=/missing/binary'],expect_routes=['native','pip'],cache=self.root/'cache',source=None)
  with patch.object(public_source,'acquire_source',side_effect=RuntimeError('source acquisition happened')):
   with self.assertRaisesRegex(AssertionError,'Missing/extra installation route'):
    asyncio.run(public_source.qualify(args))
 def test_independent_public_point_reader_uses_original_values(self):
  body=struct.pack('<9fIIf',1.25,-2.5,3.,1.25,-2.5,3.,0.,0.,0.,1,5,.08)+struct.pack('<3f4B',1.25,-2.5,3.,20,30,40,255)
  frame=struct.pack('<4sHHQII',b'PNTS',1,0,0xfedcba9876543210,73,len(body))+body
  self.assertEqual(public_source.source_points(frame),[(1.25,-2.5,3.)])
  with self.assertRaises(AssertionError):public_source.source_points(frame[:-1])
  malformed=bytearray(frame);struct.pack_into('<H',malformed,6,1)
  with self.assertRaises(AssertionError):public_source.source_points(malformed)
if __name__=='__main__':unittest.main()
