"""Immutable artifact clones preserve data and admit fallback bytes explicitly."""
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).parents[1]/'scripts'))
import selection_storage as storage


class CowArtifactStagingTests(unittest.TestCase):
    def setUp(self):
        self.temporary=tempfile.TemporaryDirectory();self.addCleanup(self.temporary.cleanup)
        self.root=Path(self.temporary.name);self.source=self.root/'source.bin';self.target=self.root/'target.bin'
        self.source.write_bytes(b'immutable original data')
        self.reserve=33*1024**3

    def clone(self,command,**kwargs):
        if Path(command[0]).name=='lsof':return subprocess.CompletedProcess(command,1,'','')
        self.assertEqual(command[:2],['/bin/cp','-c'])
        shutil.copyfile(command[-2],command[-1])
        return subprocess.CompletedProcess(command,0,'','')

    def test_clone_has_independent_identity_and_exact_bytes(self):
        with patch.object(storage.subprocess,'run',side_effect=self.clone),patch.object(storage.shutil,'disk_usage',return_value=SimpleNamespace(free=80*1024**3)):
            receipt=storage.atomic_cow_copy(self.source,self.target,expected_sha256=storage.digest(self.source),minimum_free_bytes=self.reserve)
        self.assertEqual(receipt['method'],'apfs_cow_clone')
        self.assertNotEqual(self.source.stat().st_ino,self.target.stat().st_ino)
        self.source.write_bytes(b'later source edit')
        self.assertEqual(self.target.read_bytes(),b'immutable original data')

    def test_full_copy_fallback_requires_its_complete_storage_budget(self):
        failure=subprocess.CompletedProcess(['cp'],1,'','clone unsupported')
        with patch.object(storage.subprocess,'run',return_value=failure),patch.object(storage.shutil,'disk_usage',return_value=SimpleNamespace(free=self.reserve+self.source.stat().st_size-1)):
            with self.assertRaisesRegex(RuntimeError,'full artifact copy would consume'):
                storage.atomic_cow_copy(self.source,self.target,minimum_free_bytes=self.reserve)
        self.assertFalse(self.target.exists());self.assertFalse(list(self.root.glob('*.cow-*')))
        with patch.object(storage.subprocess,'run',return_value=failure),patch.object(storage.shutil,'disk_usage',return_value=SimpleNamespace(free=self.reserve+self.source.stat().st_size+1024)):
            receipt=storage.atomic_cow_copy(self.source,self.target,minimum_free_bytes=self.reserve)
        self.assertEqual(receipt['method'],'budgeted_full_copy');self.assertEqual(self.target.read_bytes(),self.source.read_bytes())

    def test_active_or_mismatched_target_is_never_replaced(self):
        self.target.write_bytes(b'previous known data')
        with patch.object(storage.shutil,'which',return_value='/usr/sbin/lsof'),patch.object(storage.shutil,'disk_usage',return_value=SimpleNamespace(free=80*1024**3)),patch.object(storage.subprocess,'run',return_value=subprocess.CompletedProcess(['lsof'],0,'123\n','')):
            with self.assertRaisesRegex(RuntimeError,'another process uses'):
                storage.atomic_cow_copy(self.source,self.target,minimum_free_bytes=self.reserve)
        with patch.object(storage.shutil,'which',return_value='/usr/sbin/lsof'),patch.object(storage.shutil,'disk_usage',return_value=SimpleNamespace(free=80*1024**3)),patch.object(storage.subprocess,'run',side_effect=self.clone):
            with self.assertRaisesRegex(ValueError,'pinned content'):
                storage.atomic_cow_copy(self.source,self.target,expected_sha256='0'*64,minimum_free_bytes=self.reserve)
        self.assertEqual(self.target.read_bytes(),b'previous known data')


if __name__=='__main__':unittest.main()
