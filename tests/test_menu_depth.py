"""Integrity and bounded admission of the curated spatial menu images (no ML dependency)."""
import hashlib
import json
from pathlib import Path
import struct
import unittest

ROOT=Path(__file__).resolve().parents[1]
RESOURCES=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources'
DEPTH=RESOURCES/'RerunXR/MenuDepth'


class MenuDepthAssets(unittest.TestCase):
    def test_original_source_and_depth_pairs_are_current(self):
        manifest=json.loads((DEPTH/'index.json').read_text())
        expected={'RerunXR/Brand/MenuHero','RerunXR/Examples/go2-moving','RerunXR/Examples/arkit-scenes','RerunXR/Examples/dicom-mri','RerunXR/Examples/urdf'}
        self.assertEqual({p['source_resource'] for p in manifest['images']},expected)
        self.assertEqual(len(manifest['images']),5)
        self.assertEqual(manifest['model']['name'],'Depth Anything V2 Small')
        for item in manifest['images']:
            source=RESOURCES/(item['source_resource']+('.jpg' if item['source_resource'].endswith('MenuHero') else '.png'))
            depth=RESOURCES/(item['depth_resource']+'.png')
            self.assertEqual(hashlib.sha256(source.read_bytes()).hexdigest(),item['source_sha256'])
            self.assertEqual(hashlib.sha256(depth.read_bytes()).hexdigest(),item['depth_sha256'])
            self.assertEqual(item['max_depth_metres'],.15 if item['source_resource'].endswith('MenuHero') else .08)

    def test_depth_is_linear_uncompressed_and_bounded(self):
        for path in DEPTH.glob('*.png'):
            data=path.read_bytes()
            self.assertEqual(data[:8],b'\x89PNG\r\n\x1a\n')
            width,height,bits,kind=struct.unpack_from('>IIBB',data,16)
            self.assertEqual((bits,kind),(16,0),path.name)
            self.assertLessEqual(max(width,height),512)
            self.assertGreater(min(width,height),100)
            meta=path.with_name(path.name+'.meta').read_text()
            self.assertIn('sRGBTexture: 0',meta)
            self.assertIn('textureCompression: 0',meta)
            self.assertIn('enableMipMap: 0',meta)


if __name__=='__main__':
    unittest.main()
