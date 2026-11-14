"""The correction assembly must not rebuild already qualified package inputs."""
import argparse
import copy
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from assistant.semantic.package import VerifiedPackage, canonical, digest
from assistant.semantic.test_semantic import fixture

spec=importlib.util.spec_from_file_location('assemble_corrections',Path(__file__).parents[1]/'scripts/assemble-corrections.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)


class AssemblyTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name);self.output=self.root/'outputs';self.output.mkdir()
        self.binary=self.root/'recheckpoint';self.binary.write_bytes(b'qualified native tool fixture')
        self.rows=[];catalogue=[]
        for identity in m.IDS:
            source=self.root/(identity+'.rrd');source.write_bytes(('original '+identity).encode())
            relative=('packages/'+identity if identity=='openneuro-mri' else identity+'/bounded') if identity in m.REUSES else identity+'/prepared'
            package=self.output/relative;package.parent.mkdir(parents=True,exist_ok=True);fixture(package)
            manifest_path=package/'manifest.json';manifest=json.loads(manifest_path.read_bytes());manifest.update(source_sha256=digest(source),timelines=['clock'])
            report=package/'metadata/report.json';report.write_bytes(canonical(dict(reference_verified=True)))
            manifest['files'].append(dict(id=max(row['id'] for row in manifest['files'])+1,path='metadata/report.json',length=report.stat().st_size,sha256=digest(report)))
            manifest_path.write_bytes(canonical(manifest));verified=VerifiedPackage(package)
            row=dict(id=identity,expected_source_sha256=verified.source_sha,source=str(source),semantic_inputs={name:str(source) for name in m.knowledge.INPUTS[identity][1]})
            if identity in m.REUSES:
                row.update(reuse_package=relative,reuse_manifest_sha256=verified.identity)
                archive=self.output/(identity+'.rxba.zst');archive.write_bytes(('qualified archive '+identity).encode())
                row['reuse_archive']=dict(path=archive.name,bytes=archive.stat().st_size,sha256=digest(archive))
            else:row['native_package']=relative
            self.rows.append(row);catalogue.append(dict(id=identity,source_sha256=verified.source_sha,source_manifest_sha256=None,preparation_status='pending'))
        self.config=self.root/'assembly.json';self.save_config()
        self.catalogue=self.root/'catalogue.json';m.atomic_write(self.catalogue,dict(schema=1,apk_limit_bytes=599000000,recordings=catalogue))
        self.args=argparse.Namespace(output=self.output,config=self.config,catalogue=self.catalogue,recheckpoint=self.binary)
        self.calls=[]

    def save_config(self):m.atomic_write(self.config,dict(schema=1,recordings=self.rows))

    def run_native_or_clone(self,command,**kwargs):
        self.calls.append(command)
        if command[0]==str(self.binary):
            modern=len(command)>1 and command[1]=='recheckpoint'
            source=Path(command[command.index('--package')+1]) if modern else Path(command[1])
            target=Path(command[command.index('--output')+1]) if modern else Path(command[2]);shutil.copytree(source,target)
            identity=VerifiedPackage(target).identity
            return subprocess.CompletedProcess(command,0,(json.dumps(identity) if modern else identity)+'\n','')
        self.assertEqual(Path(command[0]).name,'cp');source,target=map(Path,command[-2:])
        if source.is_dir():shutil.copytree(source,target)
        else:shutil.copyfile(source,target)
        return subprocess.CompletedProcess(command,0)

    def stage(self,args=None):
        with patch.object(m.subprocess,'run',side_effect=self.run_native_or_clone),patch.object(m.shutil,'disk_usage',return_value=shutil._ntuple_diskusage(100*1024**3,20*1024**3,80*1024**3)):
            return m.prepare(args or self.args)

    def defer_source_reference(self):
        for row in self.rows[:4]:
            package=self.output/row['native_package'];report=package/'metadata/report.json';report.write_bytes(canonical(dict(reference_verified=False)))
            path=package/'manifest.json';manifest=m.read(path);manifest['profile']=dict(name='deferred-fixture',rates=dict(points=10))
            record=next(record for record in manifest['files'] if record['path']=='metadata/report.json');record.update(length=report.stat().st_size,sha256=digest(report));path.write_bytes(canonical(manifest))

    def development_args(self):
        args=copy.copy(self.args);args.development=True;args.native_tool=self.binary
        args.verification_tool=self.root/'final-verification-tool';args.verification_tool.write_bytes(b'independent final verifier')
        return args

    def external_receipts(self,args):
        for row in self.rows[:4]:
            native=VerifiedPackage(self.output/row['native_package']);final=VerifiedPackage(self.output/'packages'/row['id'])
            m.atomic_write(self.output/'receipts/source-reference'/(row['id']+'.json'),dict(schema=1,result='passed',source_sha256=native.source_sha,native_manifest_sha256=native.identity,store_id=native.store_id,profile_sha256=m.profile_sha(native),native_tool_sha256=digest(args.verification_tool),checked_source_targets=13))
            m.atomic_write(self.output/'receipts/recheckpoint'/(row['id']+'.json'),dict(schema=1,result='passed',source_sha256=native.source_sha,native_manifest_sha256=native.identity,replay_manifest_sha256=final.identity,store_id=final.store_id,recheckpoint_tool_sha256=digest(args.verification_tool),checked_boundaries=25))

    def test_prepare_recheckpoints_only_four_and_is_idempotent(self):
        self.stage()
        native=[row for row in self.calls if row[0]==str(self.binary)]
        self.assertEqual(len(native),4)
        self.assertFalse(any('openneuro-mri' in ' '.join(row) or 'mast3r-slam' in ' '.join(row) for row in native))
        self.assertEqual(VerifiedPackage(self.output/'packages/openneuro-mri').identity,self.rows[4]['reuse_manifest_sha256'])
        before=len(self.calls);self.stage();self.assertEqual(len(self.calls),before)
        m.atomic_write(self.output/'semantic-sources.json',dict(schema=1,recordings=[]))
        self.assertFalse(m.verify(self.args)['registered'])
        m.register(self.args);self.assertTrue(m.verify(self.args)['registered'])
        registered=json.loads((self.output/'packages.json').read_text())['recordings']
        self.assertTrue(all(row.get('native_recheckpoint_verified') is True for row in registered[:4]))
        self.assertTrue(all('native_recheckpoint_verified' not in row for row in registered[4:]))
        promoted=json.loads(self.catalogue.read_text())['recordings']
        self.assertTrue(all(row['source_manifest_sha256']==registered[index]['manifest_sha256'] and 'preparation_status' not in row for index,row in enumerate(promoted)))

    def test_nuscenes_anchor_step_requires_registration_and_binds_the_final_package(self):
        source_root=self.root/'nuscenes-source';source_root.mkdir();(source_root/'acquisition.json').write_text('{}')
        self.rows[2]['semantic_inputs']['source_root']=str(source_root);self.save_config()
        self.stage()
        with patch.object(m.subprocess,'run') as run,self.assertRaisesRegex(ValueError,'Register final packages'):
            m.anchors(self.args)
        run.assert_not_called();m.register(self.args)
        final=self.output/'packages/nuscenes';package=VerifiedPackage(final)
        def generator(command,**kwargs):
            self.assertEqual(Path(command[1]).name,'prepare-nuscenes-anchors.py')
            self.assertEqual(command[command.index('--package')+1],str(final))
            self.assertEqual(command[command.index('--acquisition')+1],str(source_root/'acquisition.json'))
            target=Path(command[command.index('--output')+1]);target.parent.mkdir(parents=True)
            target.write_bytes(canonical(dict(format='rerun-xr-source-pose-anchors/1',binding=dict(source_sha256=package.source_sha,replay_manifest_sha256=package.identity,store_id=package.store_id))))
            return subprocess.CompletedProcess(command,0,'{}','')
        with patch.object(m,'ROOT',self.root/'test-repository'),patch.object(m.subprocess,'run',side_effect=generator):
            result=m.anchors(self.args)
        self.assertEqual(result['replay_manifest_sha256'],package.identity)
        self.assertEqual(result['source_anchor_resource'],'RerunXR/Examples/nuscenes-anchors')
        self.assertTrue((self.output/'receipts/assembly/nuscenes-anchors.json').is_file())

    def test_pending_native_input_prevents_all_mutations(self):
        package=self.output/self.rows[3]['native_package'];(package/'manifest.json').unlink()
        before={str(path.relative_to(self.output)) for path in self.output.rglob('*')}
        with patch.object(m.subprocess,'run') as run,self.assertRaisesRegex(ValueError,'still pending'):
            m.prepare(self.args)
        run.assert_not_called();self.assertEqual({str(path.relative_to(self.output)) for path in self.output.rglob('*')},before)
        with self.assertRaisesRegex(ValueError,'still pending'):m.register(self.args)
        self.assertFalse((self.output/'packages.json').exists())

    def test_missing_or_stale_equivalence_receipt_is_not_inferred_from_final_files(self):
        self.stage();path=m.receipt_path(self.args,m.IDS[0]);proof=m.read(path);proof['source_manifest_sha256']='0'*64;m.atomic_write(path,proof)
        with self.assertRaisesRegex(ValueError,'receipt is stale'):m.register(self.args)
        path.unlink()
        with self.assertRaisesRegex(ValueError,'lacks a native equivalence receipt'):m.verify(self.args)

    def test_changed_source_or_reference_gate_fails_closed(self):
        Path(self.rows[0]['source']).write_bytes(b'changed source')
        with self.assertRaisesRegex(ValueError,'source is absent or changed'):m.prepare(self.args)
        self.assertFalse((self.output/'receipts').exists())

    def test_failed_native_reference_cannot_be_registered_as_qualified(self):
        package=self.output/self.rows[0]['native_package'];report=package/'metadata/report.json';report.write_bytes(canonical(dict(reference_verified=False)))
        path=package/'manifest.json';manifest=m.read(path)
        row=next(row for row in manifest['files'] if row['path']=='metadata/report.json');row.update(length=report.stat().st_size,sha256=digest(report));path.write_bytes(canonical(manifest))
        with patch.object(m.subprocess,'run') as run,self.assertRaisesRegex(ValueError,'source-reference qualification is absent'):
            m.prepare(self.args)
        run.assert_not_called()

    def test_existing_qualified_semantic_companion_is_cloned_without_recompilation(self):
        from assistant.semantic.bundle import prepare_semantics,SemanticStore
        row=self.rows[-1];source_package=self.output/row['reuse_package'];source_bundle=self.output/'qualified-mast3r-semantic'
        prepare_semantics(source_package,source_bundle,source_path=row['source'],profile='generic')
        with SemanticStore(source_bundle,source_package) as store:revision=store.identity
        row.update(reuse_semantic_bundle=str(source_bundle),reuse_semantic_revision=revision);self.save_config()
        self.stage()
        with SemanticStore(self.output/'semantic/mast3r-slam',self.output/'packages/mast3r-slam') as store:self.assertEqual(store.identity,revision)
        self.assertEqual(digest(source_bundle/'manifest.json'),revision)

    def test_unknown_semantic_inputs_and_tool_changes_during_run_are_rejected(self):
        original=self.rows[0]['semantic_inputs'];self.rows[0]['semantic_inputs']={};self.save_config()
        with self.assertRaisesRegex(ValueError,'semantic inputs'):m.prepare(self.args)
        self.rows[0]['semantic_inputs']=original;self.save_config()
        def changing_tool(command,**kwargs):
            result=self.run_native_or_clone(command,**kwargs)
            self.binary.write_bytes(b'new tool build while old process ran')
            return result
        with patch.object(m.subprocess,'run',side_effect=changing_tool),patch.object(m.shutil,'disk_usage',return_value=shutil._ntuple_diskusage(100*1024**3,20*1024**3,80*1024**3)):
            with self.assertRaisesRegex(ValueError,'changed while assembly'):m.prepare(self.args)
        self.assertFalse(m.receipt_path(self.args,m.IDS[0]).exists())

    def test_space_guard_preserves_required_reserve_before_any_writes(self):
        with patch.object(m.shutil,'disk_usage',return_value=shutil._ntuple_diskusage(100*1024**3,70*1024**3,30*1024**3)),patch.object(m.subprocess,'run') as run:
            with self.assertRaisesRegex(ValueError,'required free-space reserve'):m.prepare(self.args)
            run.assert_not_called()
        self.assertFalse((self.output/'receipts').exists())

    def test_register_never_runs_a_tool_and_verify_rejects_registration_tampering(self):
        self.stage()
        with patch.object(m.subprocess,'run') as run:m.register(self.args)
        run.assert_not_called()
        path=self.output/'semantic-sources.json';value=m.read(path);value['recordings'][0]['binding']['store_id']='another';m.atomic_write(path,value)
        with self.assertRaisesRegex(ValueError,'semantic source identities differ'):m.verify(self.args)

    def test_development_stages_honest_pending_metadata_without_bounded_audits(self):
        self.defer_source_reference();args=self.development_args()
        with patch.object(m.integration,'bounded',side_effect=AssertionError('Development must not run bounded verification')):
            self.stage(args);m.register(args);self.assertTrue(m.verify(args)['registered'])
        native=[command for command in self.calls if command[0]==str(self.binary)]
        self.assertEqual(len(native),4);self.assertTrue(all('--defer-verification' in command for command in native))
        rows=m.read(self.output/'packages.json')['recordings']
        for row in rows[:4]:
            self.assertFalse(row['source_reference_qualified']);self.assertFalse(row['package_equivalence_verified']);self.assertFalse(row['native_recheckpoint_verified']);self.assertFalse(row['bounded_replay']);self.assertTrue(row['development_staged'])
            proof=m.read(m.receipt_path(args,row['id']));self.assertTrue(proof['verification_deferred']);self.assertFalse(proof['native_recheckpoint_verified'])
        self.assertTrue(all(row['preparation_status']=='development_staged_source_reference_pending' for row in m.read(self.catalogue)['recordings']))
        result=m.read(self.output/'receipts/assembly/registration.json');self.assertFalse(result['runtime_qualified']);self.assertFalse(result['public_release_qualified'])

    def test_final_receipts_promote_same_package_bytes_without_regeneration(self):
        self.defer_source_reference();args=self.development_args();self.stage(args);m.register(args)
        identities={identity:VerifiedPackage(self.output/'packages'/identity).identity for identity in m.IDS}
        strict=copy.copy(args);strict.development=False
        with self.assertRaisesRegex(ValueError,'source-reference qualification is absent'):m.register(strict)
        self.external_receipts(strict)
        path=self.output/'receipts/recheckpoint/go2-moving.json';equivalence=m.read(path);path.unlink()
        with self.assertRaisesRegex(ValueError,'equivalence qualification is pending'):m.register(strict)
        m.atomic_write(path,equivalence)
        with self.assertRaisesRegex(ValueError,'Registered package identities differ'):m.verify(strict)
        with patch.object(m.subprocess,'run') as run:m.register(strict);m.verify(strict)
        run.assert_not_called()
        self.assertEqual(identities,{identity:VerifiedPackage(self.output/'packages'/identity).identity for identity in m.IDS})
        rows=m.read(self.output/'packages.json')['recordings']
        self.assertTrue(all(row['source_reference_qualified'] and row['package_equivalence_verified'] and row['bounded_replay'] and not row['development_staged'] for row in rows))
        proof=m.read(m.receipt_path(args,'go2-moving'));self.assertNotEqual(proof['generation_tool_sha256'],digest(strict.verification_tool))

    def test_external_qualification_receipts_bind_profile_tool_and_counts(self):
        self.defer_source_reference();args=self.development_args();self.stage(args);self.external_receipts(args);args.development=False
        source_path=self.output/'receipts/source-reference'/('go2-moving.json');original=m.read(source_path)
        for field,value in (('profile_sha256','0'*64),('native_tool_sha256','0'*64),('checked_source_targets',0),('checked_source_targets',True),('schema',True)):
            proof=dict(original);proof[field]=value;m.atomic_write(source_path,proof)
            with self.subTest(field=field,value=value),self.assertRaisesRegex(ValueError,'source-reference receipt is stale'):m.register(args)
        m.atomic_write(source_path,original)
        path=self.output/'receipts/recheckpoint/go2-moving.json';proof=m.read(path);proof['checked_boundaries']=0;m.atomic_write(path,proof)
        with self.assertRaisesRegex(ValueError,'recheckpoint receipt is stale'):m.register(args)

    def test_development_requires_modern_native_cli(self):
        args=copy.copy(self.args);args.development=True
        for action in (m.prepare,m.register,m.verify,m.anchors):
            with self.subTest(action=action.__name__),self.assertRaisesRegex(ValueError,'requires --native-tool'):action(args)

    def test_development_anchors_emit_bindings_without_qualification(self):
        self.defer_source_reference();args=self.development_args();self.stage(args);m.register(args)
        descriptor=dict(source_anchor_resource='RerunXR/Examples/nuscenes-anchors',source_anchor_sha256='a'*64)
        with patch.object(m.subprocess,'run',return_value=subprocess.CompletedProcess([],0,'','')),patch.object(m.integration,'anchor_descriptor',return_value=descriptor):
            receipt=m.anchors(args)
        self.assertTrue(receipt['development_staged']);self.assertFalse(receipt['runtime_qualified']);self.assertFalse(receipt['public_release_qualified'])
        self.assertEqual(receipt['source_anchor_sha256'],'a'*64)


if __name__=='__main__':unittest.main()
