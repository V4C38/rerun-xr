import importlib.util
import json
from pathlib import Path
import struct
import tempfile
import unittest

spec=importlib.util.spec_from_file_location('bundles',Path(__file__).resolve().parents[1]/'scripts/prepare-bundled-examples.py')
bundles=importlib.util.module_from_spec(spec);spec.loader.exec_module(bundles)

class CheckpointBudgetTests(unittest.TestCase):
    def check(self,checkpoints,transitions):
        with tempfile.TemporaryDirectory() as root:
            root=Path(root);(root/'timelines/0000').mkdir(parents=True)
            directory={};files=[]
            for file_id,(name,kind,times) in enumerate((('checkpoints',3,checkpoints),('transitions',2,transitions))):
                data=struct.pack('<4sHHIIQQ',b'RXPK',1,kind,32,32,len(times),0)+b''.join(struct.pack('<qQIIQ',time,0,0,1,0) for time in times)
                path=name+'.idx';(root/path).write_bytes(data);files.append(dict(id=file_id,path=path))
                directory[name]=[dict(file_id=file_id)]
            (root/'timelines/0000/directory.json').write_text(json.dumps(directory))
            bundles.assert_bounded_replay(root,dict(files=files,timelines=['clock']))
    def test_dense_signed_times(self):
        self.check([-2**63,0,2**63-2],[-1,1,2**63-1])
    def test_original_long_chain_rejected(self):
        with self.assertRaisesRegex(ValueError,'exceeds one delta'):
            self.check([0],[1,2])
    def test_static(self):
        self.check([0],[])
