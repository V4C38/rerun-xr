"""Specialists may only start from an exact source/package-bound input recipe."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

from assistant.semantic.package import VerifiedPackage, digest
from assistant.semantic.test_semantic import fixture

spec=importlib.util.spec_from_file_location('selection_knowledge',Path(__file__).parents[1]/'scripts/prepare-selection-knowledge.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)


class SemanticSourceRecipeTests(unittest.TestCase):
    def setUp(self):
        self.temporary=tempfile.TemporaryDirectory();self.addCleanup(self.temporary.cleanup)
        self.root=Path(self.temporary.name);self.packages=self.root/'packages';self.packages.mkdir()
        self.rows=[]
        for identity in m.IDS:
            source=self.root/(identity+'.rrd');source.write_bytes(('source '+identity).encode())
            package=self.packages/identity;fixture(package)
            path=package/'manifest.json';manifest=json.loads(path.read_bytes());manifest['source_sha256']=digest(source);path.write_text(json.dumps(manifest))
            verified=VerifiedPackage(package)
            inputs={name:source.name for name in m.INPUTS[identity][1]}
            self.rows.append(dict(id=identity,source=source.name,inputs=inputs,binding=dict(source_sha256=verified.source_sha,replay_manifest_sha256=verified.identity,store_id=verified.store_id)))
        self.recipe=self.root/'sources.json';self.save()

    def save(self):
        self.recipe.write_text(json.dumps(dict(schema=1,recordings=self.rows)))

    def test_every_source_and_specialist_input_resolves_from_builds(self):
        result=m.source_recipe(self.recipe,self.root,self.packages)
        self.assertEqual(tuple(result),m.IDS)
        self.assertEqual(result['ur5-hanoi'][0],self.root/'ur5-hanoi.rrd')
        self.assertEqual(len(result['hocap'][1]),3)

    def test_stale_bindings_source_bytes_and_missing_arguments_are_rejected(self):
        for key in ('source_sha256','replay_manifest_sha256','store_id'):
            old=self.rows[0]['binding'][key];self.rows[0]['binding'][key]='wrong';self.save()
            with self.assertRaisesRegex(ValueError,'binding differs'):m.source_recipe(self.recipe,self.root,self.packages)
            self.rows[0]['binding'][key]=old
        self.rows[1]['inputs'].pop('episode_root');self.save()
        with self.assertRaisesRegex(ValueError,'inputs differ'):m.source_recipe(self.recipe,self.root,self.packages)
        self.rows[1]['inputs']['episode_root']='ur5-hanoi.rrd';self.save()
        (self.root/'nuscenes.rrd').write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError,'source hash differs'):m.source_recipe(self.recipe,self.root,self.packages)

    def test_old_ids_or_linked_source_cannot_enter_new_catalogue(self):
        self.rows[1]['id']='aist';self.save()
        with self.assertRaisesRegex(ValueError,'ordered six-recording'):m.source_recipe(self.recipe,self.root,self.packages)
        self.rows[1]['id']='ur5-hanoi'
        linked=self.root/'linked.rrd';linked.symlink_to(self.root/'ur5-hanoi.rrd');self.rows[1]['source']=linked.name;self.save()
        with self.assertRaisesRegex(ValueError,'linked semantic source'):m.source_recipe(self.recipe,self.root,self.packages)


if __name__=='__main__':unittest.main()
