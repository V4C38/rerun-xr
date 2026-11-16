"""Keep Android development probes bound to independently qualified replacements.

These are portable catalogue/source checks. They do not claim Android execution.
"""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import struct
import unittest

ROOT = Path(__file__).resolve().parents[1]
CLIENT = ROOT / 'clients/unity/Assets/RerunXRUnityClient'
RUNTIME = CLIENT / 'Runtime'
PACKAGES = Path(os.environ.get('RERUN_XR_SELECTION_ROOT', '/Volumes/M2_EXT_1/Development/Builds/example-loading'))
IDS = ['go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam']


def pins(source, name):
    block = source.split(name + '=new Dictionary<string,string>{', 1)[1].split('};', 1)[0]
    return dict(re.findall(r'\{"([^"]+)","([0-9a-f]{64})"\}', block))


class RuntimeProbeCatalogueTests(unittest.TestCase):
    def test_runtime_has_independent_source_and_manifest_pins_matching_editor_proof(self):
        runtime = (RUNTIME/'SixRecordingRuntimeProof.cs').read_text()
        editor = (CLIENT/'Editor/SixRecordingProof.cs').read_text()
        self.assertNotIn('UnityEditor', runtime)
        self.assertNotIn('RerunXR.Spikes.Editor', runtime)
        self.assertNotIn('#if UNITY_EDITOR', runtime)
        self.assertEqual(re.findall(r'"([^"]+)"', runtime.split('Ids={',1)[1].split('};',1)[0]), IDS)
        for name in ('SourcePins','ManifestPins'):
            self.assertEqual(set(pins(runtime,name)),set(IDS))
            self.assertEqual(pins(runtime,name),pins(editor,name))
        self.assertIn('presenter.ActiveExampleId!=id',runtime)
        self.assertIn('presenter.LocalPackageIdentity!=ManifestPins[id]',runtime)

    def test_independent_ho_depth_witness_executes_latest_at_zero_and_endpoint_policy(self):
        from tests.csharp_harness import execute
        source=(RUNTIME/'HoCapDepthSourceProof.cs').read_text()
        execute(source+r'''
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  const string weak="105322251225";
  Need(RerunXR.Presentation.HoCapDepthSourceProof.SourceSha256=="f268f4e39ffcfce345ff00d505952842b042514d8152021be47a579134ea312a","Witness must bind final eight-camera source");
  foreach(var sample in new[]{new[]{0,26},new[]{3,8},new[]{8,4},new[]{9,0},new[]{11,0},new[]{12,3},new[]{789,8},new[]{790,12}})
   Need(RerunXR.Presentation.HoCapDepthSourceProof.ExpectedAt(weak,sample[0])==sample[1],"Original source positivity/latest-at/irregular endpoint differs");
  foreach(var camera in new[]{"105322251564","043422252387","037522251142","108222250342","117222250549","046122250168","115422250549"})
   for(int t=0;t<=790;t++)Need(RerunXR.Presentation.HoCapDepthSourceProof.ExpectedAt(camera,t)>0,"Qualified source-positive perspective unexpectedly optional");
  foreach(long cursor in new[]{-1L,791L,long.MaxValue}){bool rejected=false;try{RerunXR.Presentation.HoCapDepthSourceProof.ExpectedAt(weak,cursor);}catch(InvalidOperationException){rejected=true;}Need(rejected,"Out-of-source cursor must fail closed");}
  bool unknown=false;try{RerunXR.Presentation.HoCapDepthSourceProof.ExpectedAt("unknown",0);}catch(InvalidOperationException){unknown=true;}Need(unknown,"Unknown source camera must fail closed");
  Console.WriteLine("PASS independent source-positive depth witness: real zero samples, latest-at clocks, final irregular endpoint, all seven always-positive cameras and closed bounds");
 }
}
''')

    def test_delivered_ho_witness_is_separate_and_manifest_bound(self):
        from tests.csharp_harness import execute
        source=(RUNTIME/'HoCapDepthSourceProof.cs').read_text()+'\n'+(RUNTIME/'HoCapDepthDeliveryProof.cs').read_text().replace('using System;','').replace('using System.Collections.Generic;','')
        execute(source+r'''
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  Need(RerunXR.Presentation.HoCapDepthDeliveryProof.SourceSha256==RerunXR.Presentation.HoCapDepthSourceProof.SourceSha256,"Delivery must retain original source identity");
  Need(RerunXR.Presentation.HoCapDepthDeliveryProof.InputManifestSha256!=""&&RerunXR.Presentation.HoCapDepthDeliveryProof.ReplayManifestSha256!=RerunXR.Presentation.HoCapDepthDeliveryProof.InputManifestSha256,"Independent input/delivery pins required");
  foreach(var camera in new[]{"105322251225","105322251564","043422252387","037522251142","108222250342","117222250549","046122250168","115422250549"})
   for(int t=0;t<=790;t++){
    int original=RerunXR.Presentation.HoCapDepthSourceProof.ExpectedAt(camera,t),delivered=RerunXR.Presentation.HoCapDepthDeliveryProof.ExpectedAt(camera,t);
    Need(delivered>=0&&delivered<=original,"Exact delivered subset cannot add original positive rays");
    if(t<790)Need(delivered==RerunXR.Presentation.HoCapDepthDeliveryProof.ExpectedAt(camera,t/3*3),"Latest original sample time must remain unchanged");
   }
  foreach(long cursor in new[]{-1L,791L,long.MaxValue}){bool rejected=false;try{RerunXR.Presentation.HoCapDepthDeliveryProof.ExpectedAt("105322251225",cursor);}catch(InvalidOperationException){rejected=true;}Need(rejected,"Out-of-source delivered cursor must fail closed");}
  bool unknown=false;try{RerunXR.Presentation.HoCapDepthDeliveryProof.ExpectedAt("unknown",0);}catch(InvalidOperationException){unknown=true;}Need(unknown,"Unknown delivered camera must fail closed");
 }
}
''')

    def test_bundled_and_performance_probes_use_new_catalogue_and_runtime_assertions(self):
        bundled=(RUNTIME/'AndroidBundledReplaySmoke.cs').read_text()
        performance=(RUNTIME/'AndroidPerformanceProbe.cs').read_text()
        for source in (bundled,performance):
            for old in ('"urdf"','"arkit-scenes"','"dicom-mri"','/world/global_costmap','/world/color_image'):
                self.assertNotIn(old,source)
            self.assertIn('SixRecordingRuntimeProof.Ids',source)
            self.assertIn('SixRecordingRuntimeProof.RequirePresentation',source)
            self.assertIn('CancelOpeningAutoplay()',source)
        self.assertIn('if(presenter.TimelineLoopEnabled)presenter.ToggleTimelineLoop()',bundled)
        self.assertIn('SixRecordingRuntimeProof.CameraPath(current.Id)',bundled)
        self.assertIn('completedExamples==SixRecordingRuntimeProof.Ids.Length',performance)
        self.assertIn('isolation-requires-mri',performance)

    def test_host_keeps_remote_costmap_fixture_but_uses_replacement_local_proof(self):
        source=(RUNTIME/'AndroidHostReplaySmoke.cs').read_text()
        self.assertIn('SixRecordingRuntimeProof.RequirePresentation(p,"go2-moving")',source)
        self.assertIn('/world/global_costmap',source)
        self.assertIn('/world/color_image',source)
        # The source-specific host seek range must be chosen after connection.
        stage=source.split('if(stage==2)',1)[1].split('// Active host playback',1)[0]
        self.assertIn('clipStart=presenter.Session.Timelines.Single(t=>t.name=="log_time").Bounds.Start',stage)
        self.assertIn('operation=OpenLocalSource();Next(7)',source)


@unittest.skipUnless((PACKAGES/'packages.json').is_file(),'external qualified six-package staging unavailable')
class ActualPreparedSourceTests(unittest.TestCase):
    def test_android_pins_match_all_actual_package_bytes_and_original_sources(self):
        source=(RUNTIME/'SixRecordingRuntimeProof.cs').read_text()
        sources,manifests=pins(source,'SourcePins'),pins(source,'ManifestPins')
        rows=json.loads((PACKAGES/'packages.json').read_text())['recordings']
        self.assertEqual(len(rows),len(IDS))
        self.assertEqual({row['id'] for row in rows},set(IDS))
        for row in rows:
            ident=row['id'];path=PACKAGES/'packages'/ident/'manifest.json';raw=path.read_bytes();manifest=json.loads(raw)
            self.assertEqual(hashlib.sha256(raw).hexdigest(),manifests[ident])
            self.assertEqual(manifest['source_sha256'],sources[ident])
            self.assertEqual(row['manifest_sha256'],manifests[ident])
            self.assertEqual(row['source_sha256'],sources[ident])

    def test_delivered_ho_count_pins_match_all_original_scalar_subsets(self):
        spec=importlib.util.spec_from_file_location('hocap_delivery_witness', ROOT/'scripts/prepare-hocap-delivery-proof.py')
        witness=importlib.util.module_from_spec(spec);spec.loader.exec_module(witness)
        text,report=witness.build(json.loads((ROOT/'preparation/selection-six/loading.json').read_text()), PACKAGES/'packages')
        self.assertEqual(report['result'],'passed')
        self.assertEqual(len(report['delivered_positive_counts']),8)
        self.assertEqual({len(values) for values in report['delivered_positive_counts'].values()},{265})
        self.assertEqual((RUNTIME/'HoCapDepthDeliveryProof.cs').read_text(),text)

    def test_registered_depth_targets_hands_and_mri_axes_exist_in_actual_packages(self):
        from assistant.semantic.package import VerifiedPackage, index, parse_json
        runtime=(RUNTIME/'SixRecordingRuntimeProof.cs').read_text()
        package=VerifiedPackage(PACKAGES/'packages/hocap')
        state,_=package.first_state(package.timelines[0])
        entities=state['scene']['entities'];paths={e['params'].get('entity_path'):e['kind'] for e in entities}
        self.assertNotIn('/world/workbench/points',paths)
        for camera in ('105322251564','043422252387','037522251142','105322251225','108222250342','117222250549','046122250168','115422250549'):
            self.assertEqual(paths[f'/world/cameras/{camera}/depth'],'depth')
            if camera in ('105322251564','105322251225','108222250342'):
                self.assertEqual(paths[f'/world/cameras/{camera}/rgb'],'image')
        hanoi=VerifiedPackage(PACKAGES/'packages/ur5-hanoi')
        # The original camera streams start at different times. The first
        # checkpoint legitimately contains only the wrist image; inspect a
        # mature, verified checkpoint for the registered side depth and RGB.
        timeline=hanoi.timelines[0]
        hanoi_initial,_=hanoi.first_state(timeline)
        self.assertTrue(any(e['params'].get('entity_path')=='/panels/wrist/rgb'
                            for e in hanoi_initial['scene']['entities']))
        page=timeline['directory']['checkpoints'][0]
        records=index(hanoi.read(page['file_id']),3,32)
        _,_,fid,length,offset=struct.unpack_from('<qQIIQ',records,(page['count']//2)*32)
        hanoi_state=parse_json(hanoi.read(fid,offset,length))
        hanoi_paths={e['params'].get('entity_path'):e['kind'] for e in hanoi_state['scene']['entities']}
        self.assertEqual(hanoi_paths['/world/cameras/side/depth'],'depth')
        self.assertEqual(hanoi_paths['/world/cameras/side/rgb'],'image')
        self.assertEqual(hanoi_paths['/panels/wrist/rgb'],'image')
        for side in ('right','left'):
            self.assertEqual(paths[f'/world/workbench/annotations/hands/{side}/joints'],'points')
            self.assertEqual(paths[f'/world/workbench/annotations/hands/{side}/bones'],'lines')
        self.assertEqual(sum(e['kind']=='image' for e in entities),3)
        tensors=json.loads((PACKAGES/'packages/openneuro-mri/queries/tensors.json').read_text())['sources']
        self.assertEqual(len(tensors),3)
        self.assertEqual(sorted(int(row['default_controls']['selection']['sliders'][0]) for row in tensors),[0,1,2])
        for row in tensors:
            self.assertEqual([d['size'] for d in row['dimensions']],[256,156,256])
        for condition in ('resource.Texture.width==256','resource.Texture.height==156','resource.Texture.volumeDepth==256','panels.Length==3'):
            self.assertIn(condition,runtime)


if __name__=='__main__':unittest.main()
