"""Both real-capture artifacts must bind to the same unchanged qualified APK/runtime."""
import importlib.util
import json
import subprocess
from pathlib import Path
import tempfile
import unittest

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('paired_review',ROOT/'scripts/create-review.py')
review=importlib.util.module_from_spec(spec);spec.loader.exec_module(review)


class PairedReviewBinding(unittest.TestCase):
    def fixture(self,root):
        # Production resolves the Unity project before writing absolute source keys.
        # macOS may expose its temporary directory through /var -> /private/var.
        project=root.resolve()/'project';source=project/'Assets/RerunXRUnityClient/Runtime/Marker.cs';source.parent.mkdir(parents=True);source.write_text('// runtime fixture')
        identity=review.runtime_identity(project);audit=root/'audit';apk=audit/'android/audio/rerun-xr-replay.apk';apk.parent.mkdir(parents=True);apk.write_bytes(b'qualified APK fixture')
        qualification={'result':'passed','apk_sha256':review.digest(apk)}
        (audit/'bundled-apk.json').write_text(json.dumps(qualification))
        (audit/'source-identity.json').write_text(json.dumps({'unchanged':True,'apk_sha256':qualification['apk_sha256'],'apk_runtime_sources_verified':True,'files':{str(project/name):value for name,value in identity.items()}}))
        return project,identity,audit,apk,qualification

    def test_package_only_needs_current_aggregate_and_unchanged_evidence(self):
        with tempfile.TemporaryDirectory(prefix='review-reused-software-') as directory:
            project,identity,audit,apk,qualification=self.fixture(Path(directory))
            source=json.loads((audit/'source-identity.json').read_text());source['software_checks_reused']=True
            (audit/'source-identity.json').write_text(json.dumps(source))
            with self.assertRaises(FileNotFoundError):review.qualified_apk(audit,project,identity)
            proof=audit/'proof.json';proof.write_text('original passing evidence')
            evidence={'path':str(proof),'sha256':review.digest(proof)}
            aggregate={'result':'passed','qualified':True,'software_passed':True,'apk':{'sha256':qualification['apk_sha256']},'runtime_identity':identity,'source_inputs':source['files'],**{key:evidence for key in ('first_pass','targeted','package_source_receipt','full_unit_log')}}
            receipt=audit/'final-qualification.json';receipt.write_text(json.dumps(aggregate))
            self.assertEqual(review.qualified_apk(audit,project,identity),(apk,qualification))
            aggregate['apk']['sha256']='stale';receipt.write_text(json.dumps(aggregate))
            with self.assertRaisesRegex(AssertionError,'another APK'):review.qualified_apk(audit,project,identity)
            aggregate['apk']['sha256']=qualification['apk_sha256'];receipt.write_text(json.dumps(aggregate));proof.write_text('changed')
            with self.assertRaisesRegex(AssertionError,'evidence changed'):review.qualified_apk(audit,project,identity)

    def test_apk_gate_rejects_stale_sources_and_unqualified_candidate(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-') as directory:
            project,identity,audit,apk,qualification=self.fixture(Path(directory))
            self.assertEqual(review.qualified_apk(audit,project,identity),(apk,qualification))
            source=json.loads((audit/'source-identity.json').read_text());source['candidate_mode']=True
            (audit/'source-identity.json').write_text(json.dumps(source));(audit/'candidate-report.json').write_text(json.dumps({'result':'failed','qualified':False}))
            with self.assertRaisesRegex(AssertionError,'unresolved qualification'):review.qualified_apk(audit,project,identity)
            source.pop('candidate_mode');source['unchanged']=False;(audit/'source-identity.json').write_text(json.dumps(source))
            with self.assertRaisesRegex(AssertionError,'preserve'):review.qualified_apk(audit,project,identity)

    def test_existing_apk_collection_requires_passed_software_report_for_same_apk(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-existing-') as directory:
            project,identity,audit,apk,qualification=self.fixture(Path(directory))
            source=json.loads((audit/'source-identity.json').read_text())
            source.update(candidate_mode=False,collect_failures=True,existing_apk_reused=True)
            (audit/'source-identity.json').write_text(json.dumps(source))
            report=audit/'candidate-report.json'
            with self.assertRaises(FileNotFoundError):review.qualified_apk(audit,project,identity)
            collected={'mode':'existing-apk-collect-failures','result':'failed','qualified':False,'software_passed':False,'apk':{'sha256':qualification['apk_sha256'],'reused':True,'fresh_build':False}}
            report.write_text(json.dumps(collected))
            with self.assertRaisesRegex(AssertionError,'unresolved qualification'):review.qualified_apk(audit,project,identity)
            collected.update(result='passed',qualified=True)
            report.write_text(json.dumps(collected))
            with self.assertRaisesRegex(AssertionError,'unresolved qualification'):review.qualified_apk(audit,project,identity)
            collected['software_passed']=True;collected['apk']['sha256']='wrong-apk'
            report.write_text(json.dumps(collected))
            with self.assertRaisesRegex(AssertionError,'unresolved qualification'):review.qualified_apk(audit,project,identity)
            collected['apk']['sha256']=qualification['apk_sha256'];report.write_text(json.dumps(collected))
            self.assertEqual(review.qualified_apk(audit,project,identity),(apk,qualification))

    def test_fixture_matches_canonical_project_paths_through_directory_alias(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-alias-') as directory:
            root=Path(directory);actual=root/'actual';actual.mkdir();alias=root/'alias'
            alias.symlink_to(actual,target_is_directory=True)
            project,identity,audit,apk,qualification=self.fixture(alias)
            self.assertEqual(project,project.resolve())
            self.assertEqual(review.qualified_apk(audit,project,identity),(apk,qualification))

    def test_source_receipt_from_software_only_cannot_qualify_an_existing_apk(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-') as directory:
            project,identity,audit,apk,qualification=self.fixture(Path(directory))
            source=json.loads((audit/'source-identity.json').read_text());source.update(apk_sha256=None,apk_runtime_sources_verified=False)
            (audit/'source-identity.json').write_text(json.dumps(source))
            with self.assertRaisesRegex(AssertionError,'not bound'):review.qualified_apk(audit,project,identity)

    def test_replacement_apk_cannot_change_frozen_pair_identity(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-') as directory:
            project,identity,audit,apk,qualification=self.fixture(Path(directory));frozen=qualification['apk_sha256']
            apk.write_bytes(b'rebuilt APK fixture');qualification['apk_sha256']=review.digest(apk)
            (audit/'bundled-apk.json').write_text(json.dumps(qualification))
            source=json.loads((audit/'source-identity.json').read_text());source['apk_sha256']=qualification['apk_sha256'];(audit/'source-identity.json').write_text(json.dumps(source))
            with self.assertRaisesRegex(AssertionError,'changed during capture'):review.qualified_apk(audit,project,identity,frozen)

    def test_pair_attaches_one_apk_without_touching_either_video(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-') as directory:
            root=Path(directory);project,identity,audit,apk,qualification=self.fixture(root);output=root/'review';output.mkdir();members=[];before={}
            for short in (True,False):
                names=review.review_names(short);video=output/names['video'];video.write_bytes(('tutorial' if short else 'extended').encode());before[video]=(video.read_bytes(),video.stat().st_mtime_ns)
                review.write_review_json(output,names['runtime'],identity)
                members.append((short,{'video_only':True,'video_sha256':review.digest(video)}))
            updated=review.attach_qualified_apk(output,project,members,apk,qualification)
            for short,item in updated:
                self.assertFalse(item['video_only']);self.assertTrue(item['runtime_code_matches_qualified_apk']);self.assertEqual(item['apk_sha256'],qualification['apk_sha256'])
                self.assertEqual(json.loads(review.review_meta_path(output,review.review_names(short)['review']).read_text()),item)
            for video,(content,mtime) in before.items():self.assertEqual((video.read_bytes(),video.stat().st_mtime_ns),(content,mtime))

    def test_pair_validation_finishes_before_any_metadata_is_replaced(self):
        with tempfile.TemporaryDirectory(prefix='paired-review-') as directory:
            root=Path(directory);project,identity,audit,apk,qualification=self.fixture(root);output=root/'review';output.mkdir();members=[]
            for short in (True,False):
                names=review.review_names(short);video=output/names['video'];video.write_bytes(b'video fixture')
                review.write_review_json(output,names['runtime'],identity if short else {'stale':'runtime'})
                review.write_review_json(output,names['review'],{'unchanged':'prior metadata'})
                members.append((short,{'video_only':True,'video_sha256':review.digest(video)}))
            with self.assertRaisesRegex(AssertionError,'Runtime differs'):review.attach_qualified_apk(output,project,members,apk,qualification)
            for short,_ in members:self.assertEqual(json.loads(review.review_meta_path(output,review.review_names(short)['review']).read_text()),{'unchanged':'prior metadata'})

    def test_recorder_prior_visibility_reads_canonical_source_even_without_renderer(self):
        from test_connection_dialog_completion import method
        source=method(ROOT/'clients/unity/Assets/RerunXRUnityClient/Editor/ReviewWalkthroughCapture.cs','static bool? PriorMapVisible(')
        harness='''using System;using System.Linq;using Newtonsoft.Json.Linq;
class Session {public JObject Recording;}
class Panels {public bool Visible;public bool SourceVisible(uint id){if(id!=7)throw new Exception("noncanonical source");return Visible;}}
class WorkspacePresenter {public Session Session;public Panels WorkspacePanels;}
class Program {'''+source+'''
static void Main(){var p=new WorkspacePresenter();if(PriorMapVisible(p)!=null)throw new Exception("unopened source");
p.Session=new Session{Recording=JObject.Parse("{entities:[{entity_idx:7,path:'/world/prior_map'}]}")};p.WorkspacePanels=new Panels();
if(PriorMapVisible(p)!=false)throw new Exception("hidden source lost");p.WorkspacePanels.Visible=true;if(PriorMapVisible(p)!=true)throw new Exception("enabled source lost");
Console.WriteLine("PASS canonical prior-map capture state independent of renderer admission");}}
'''
        with tempfile.TemporaryDirectory(prefix='review-prior-state-') as directory:
            folder=Path(directory);(folder/'Program.cs').write_text(harness)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (folder/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /></ItemGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),'--artifacts-path',str(folder/'artifacts')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)


if __name__=='__main__':unittest.main()
