import importlib.util,pathlib,tempfile,unittest,json,sqlite3
from unittest.mock import patch
spec=importlib.util.spec_from_file_location('handoff',pathlib.Path(__file__).parents[1]/'scripts/selection_handoff.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
class HandoffTests(unittest.TestCase):
 def setUp(self):
  self.tmp=tempfile.TemporaryDirectory();self.addCleanup(self.tmp.cleanup);self.root=pathlib.Path(self.tmp.name);(self.root/'x').mkdir()
  self.recipe=dict(baseline_apk_bytes=1,hard_apk_limit_bytes=500,recordings=[dict(id='x',budget_bytes=20)])
 def audit(self,v):
  (self.root/'x/handoff.json').write_text(json.dumps(v));return m.audit(self.recipe,self.root)
 def test_missing_is_not_ready(self):
  r=m.audit(self.recipe,self.root);self.assertFalse(r['ready']);self.assertFalse(r['complete_size_measurement']);self.assertFalse(r['actual_apk_verified'])
 def test_escape_rejected(self):
  (self.root/'secret').write_text('outside')
  r=self.audit(dict(artifacts=[dict(role='source',path='../secret',sha256=m.digest(self.root/'secret'),bytes=7)]))
  self.assertFalse(r['ready']);self.assertIn('Artifact escapes recording directory',r['recordings'][0]['blockers'])
 def test_original_false_ready_exploit(self):
  p=self.root/'x/unrelated.txt';p.write_text('not a recording')
  r=self.audit(dict(source_sha256='a'*64,replay_manifest_sha256='b'*64,semantic_revision='',source_license='',distribution_cleared='yes',capabilities={},labels=[dict(reference='absent',anchor={'anything':True},validity={'anything':True},review='passed')],artifacts=[dict(path=p.name,sha256=m.digest(p),bytes=15,bundled=False)]))
  self.assertFalse(r['ready']);self.assertFalse(r['complete_size_measurement'])
 def test_internal_symlink_rejected_before_resolve(self):
  p=self.root/'x/data';p.write_bytes(b'x');(self.root/'x/link').symlink_to('data')
  r=self.audit(dict(artifacts=[dict(role='source',path='link',sha256=m.digest(p),bytes=1)]))
  self.assertIn('Symlink in artifact path',r['recordings'][0]['blockers'])
 def test_malformed_does_not_abort_all(self):
  (self.root/'x/handoff.json').write_text('{')
  r=m.audit(self.recipe,self.root);self.assertFalse(r['ready']);self.assertFalse(r['complete_size_measurement'])
 def test_missing_roles_block(self):
  p=self.root/'x/data';p.write_bytes(b'x')
  r=self.audit(dict(artifacts=[dict(role='source',path='data',sha256=m.digest(p),bytes=1)]))
  self.assertTrue(any('Missing required artifact roles' in s for s in r['recordings'][0]['blockers']))

 def test_failed_semantic_constructor_closes_partial_database(self):
  connections=[]
  class BrokenStore:
   def __init__(self,*args):
    self.db=sqlite3.connect(':memory:');connections.append(self.db)
    raise ValueError('malformed semantic database')
  with patch.object(m,'SemanticStore',BrokenStore):
   with self.assertRaisesRegex(ValueError,'malformed semantic database'):
    with m.verified_semantic_store(self.root,self.root):self.fail('must not enter')
  with self.assertRaises(sqlite3.ProgrammingError):connections[0].execute('SELECT 1')
 def test_successful_semantic_constructor_closes_database(self):
  class Store:
   def __init__(self,*args):self.db=sqlite3.connect(':memory:')
  with patch.object(m,'SemanticStore',Store):
   with m.verified_semantic_store(self.root,self.root) as store:
    self.assertEqual(store.db.execute('SELECT 1').fetchone(),(1,))
   with self.assertRaises(sqlite3.ProgrammingError):store.db.execute('SELECT 1')

if __name__=='__main__':unittest.main()
