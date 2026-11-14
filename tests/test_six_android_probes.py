"""Keep Android development probes bound to independently qualified replacements.

These are portable catalogue/source checks. They do not claim Android execution.
"""
import hashlib
import json
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
CLIENT = ROOT / 'clients/unity/Assets/RerunXRUnityClient'
RUNTIME = CLIENT / 'Runtime'
PACKAGES = Path('/Volumes/M2_EXT_1/Development/Builds/selection-six-integration')
IDS = ['go2-moving','aist','pandaset','hocap','openneuro-mri','mast3r-slam']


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
        self.assertEqual([row['id'] for row in rows],IDS)
        for row in rows:
            ident=row['id'];path=PACKAGES/'packages'/ident/'manifest.json';raw=path.read_bytes();manifest=json.loads(raw)
            self.assertEqual(hashlib.sha256(raw).hexdigest(),manifests[ident])
            self.assertEqual(manifest['source_sha256'],sources[ident])
            self.assertEqual(row['manifest_sha256'],manifests[ident])
            self.assertEqual(row['source_sha256'],sources[ident])

    def test_hocap_draw_targets_and_mri_three_axes_exist_in_actual_package(self):
        from assistant.semantic.package import VerifiedPackage
        runtime=(RUNTIME/'SixRecordingRuntimeProof.cs').read_text()
        package=VerifiedPackage(PACKAGES/'packages/hocap')
        state,_=package.first_state(package.timelines[0])
        entities=state['scene']['entities'];paths={e['params'].get('entity_path'):e['kind'] for e in entities}
        self.assertEqual(paths['/world/workbench/points'],'points')
        self.assertIn('hasPoints("/world/workbench/points")',runtime)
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
