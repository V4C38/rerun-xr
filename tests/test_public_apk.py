import importlib.util
from pathlib import Path
import tempfile
import unittest
import zipfile

spec = importlib.util.spec_from_file_location('public_apk', Path(__file__).resolve().parents[1]/'scripts/verify-public-apk.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)

class PublicApkTests(unittest.TestCase):
    def check_archive(self, files, rejected=False):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/'test.apk'
            with zipfile.ZipFile(path, 'w') as archive:
                for name, data in files.items(): archive.writestr(name, data)
            if rejected:
                with self.assertRaises(ValueError): module.verify(path)
            else: module.verify(path)

    def test_parser_constant_is_not_a_secret_resource(self):
        self.check_archive({'assets/bin/Data/Managed/Metadata/global-metadata.dat':module.MARKER,
                            'assets/bin/Data/resources.assets':b'normal content'})

    def test_private_payload_crossing_chunk_boundary_is_rejected(self):
        self.check_archive({'assets/bin/Data/resource':b'x'*65530+module.MARKER}, True)

    def test_private_named_resource_is_rejected(self):
        self.check_archive({'assets/RerunXRPrivate/OpenAI.json':b'{}'}, True)
