"""Exercise refusal paths without ejecting a disk or modifying real preferences."""
import importlib.machinery
import importlib.util
from pathlib import Path
from types import SimpleNamespace
import tempfile
import unittest
from unittest.mock import patch

loader = importlib.machinery.SourceFileLoader("dev", str(Path(__file__).resolve().parents[1] / "scripts/dev"))
spec = importlib.util.spec_from_loader(loader.name, loader)
dev = importlib.util.module_from_spec(spec)
loader.exec_module(dev)


class StorageGuardTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.mount = Path(self.temp.name)
        self.root = self.mount / "Development"
        self.repo = self.root / "Repositories/project"
        self.repo.mkdir(parents=True)
        self.config = {"mount": str(self.mount), "volume_uuid": "EXPECTED",
                       "development_root": str(self.root), "repository": str(self.repo)}
        self.info = {"MountPoint": str(self.mount), "VolumeUUID": "EXPECTED", "Internal": False,
                     "FilesystemName": "APFS", "GlobalPermissionsEnabled": True}
        self.enter_patch(patch.object(dev.os.path, "ismount", return_value=True))
        self.disk = self.enter_patch(patch.object(dev, "disk_info", return_value=self.info))

    def enter_patch(self, patcher):
        result = patcher.start()
        self.addCleanup(patcher.stop)
        return result

    def test_correct_volume(self):
        self.assertEqual(dev.guard(self.config)[2], self.repo)

    def test_absent_mount_creates_nothing(self):
        missing = self.mount / "absent"
        self.config["mount"] = str(missing)
        with patch.object(dev.os.path, "ismount", return_value=False):
            with self.assertRaises(dev.SetupError):
                dev.guard(self.config)
        self.assertFalse(missing.exists())
        self.disk.assert_not_called()

    def test_wrong_uuid(self):
        self.info["VolumeUUID"] = "OTHER"
        with self.assertRaises(dev.SetupError):
            dev.guard(self.config)
        self.assertFalse((self.root / "Caches").exists())

    def test_wrong_mount(self):
        self.info["MountPoint"] = "/somewhere/else"
        with self.assertRaises(dev.SetupError):
            dev.guard(self.config)

    def test_internal_disk(self):
        self.info["Internal"] = True
        with self.assertRaises(dev.SetupError):
            dev.guard(self.config)

    def test_wrong_filesystem(self):
        self.info["FilesystemName"] = "Case-sensitive APFS"
        with self.assertRaises(dev.SetupError):
            dev.guard(self.config)

    def test_missing_required_storage_link(self):
        self.config["storage_links"] = {str(self.mount / "missing-link"): str(self.root)}
        with self.assertRaises(dev.SetupError):
            dev.guard(self.config)

    def test_symlink_escape_creates_no_cache(self):
        with tempfile.TemporaryDirectory() as internal:
            (self.root / "Caches").symlink_to(internal, target_is_directory=True)
            with self.assertRaises(dev.SetupError):
                dev.environment(self.root, self.mount)
            self.assertEqual(list(Path(internal).iterdir()), [])

    def test_low_space_warning(self):
        with patch.object(dev.shutil, "disk_usage", return_value=SimpleNamespace(free=29_000_000_000)):
            with patch.object(dev.sys, "stderr") as stderr:
                dev.guard(self.config)
        self.assertTrue(any("30 GB threshold" in str(call) for call in stderr.write.call_args_list))


if __name__ == "__main__":
    unittest.main()
