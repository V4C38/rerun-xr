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
    def test_original_official_brand_hero_is_preserved(self):
        self.assertEqual(hashlib.sha256((RESOURCES/'RerunXR/Brand/MenuHero.jpg').read_bytes()).hexdigest(),'95acc5832b5ec42ce8ca3e8250ef509b69ea7f5c0518e10b181730b78cd7e504')

    def test_original_source_and_depth_pairs_are_current(self):
        manifest=json.loads((DEPTH/'index.json').read_text())
        expected={'RerunXR/Examples/go2-moving','RerunXR/Examples/ur5-hanoi','RerunXR/Examples/nuscenes','RerunXR/Examples/hocap','RerunXR/Examples/openneuro-mri','RerunXR/Examples/mast3r-slam'}
        self.assertEqual({p['source_resource'] for p in manifest['images']},expected)
        self.assertEqual(len(manifest['images']),6)
        self.assertEqual(manifest['model']['name'],'Authored intro mesh rasterizer')
        for item in manifest['images']:
            source=RESOURCES/(item['source_resource']+('.jpg' if item['source_resource'].endswith('MenuHero') else '.png'))
            depth=RESOURCES/(item['depth_resource']+'.png')
            if source.is_file():
                self.assertEqual(hashlib.sha256(source.read_bytes()).hexdigest(),item['source_sha256'])
            else:
                # Only these two source-derived thumbnails are private generated inputs.
                self.assertIn(item['source_resource'], {'RerunXR/Examples/go2-moving', 'RerunXR/Examples/mast3r-slam'})
                self.assertEqual(item['source_sha256'], item['presentation_sha256'])
            self.assertEqual(hashlib.sha256(depth.read_bytes()).hexdigest(),item['depth_sha256'])
            self.assertEqual(item['max_depth_metres'],.15)
            mesh=RESOURCES/(item['mesh_resource']+'.bytes')
            self.assertEqual(hashlib.sha256(mesh.read_bytes()).hexdigest(),item['mesh_sha256'])
            presentation=RESOURCES/(item['presentation_resource']+('.jpg' if item['presentation_resource'].endswith('MenuHero') else '.png'))
            self.assertEqual(hashlib.sha256(presentation.read_bytes()).hexdigest(),item['presentation_sha256'])
            self.assertIn('Exact orthographic z-buffer',item['depth_semantics'])
            color_meta=presentation.with_name(presentation.name+'.meta').read_text()
            self.assertIn('TextureImporter:',color_meta)
            self.assertIn('sRGBTexture: 1',color_meta)
            self.assertGreater(item['covered_pixels'],1000)

    def test_depth_is_linear_uncompressed_and_bounded(self):
        for item in json.loads((DEPTH/'index.json').read_text())['images']:
            path=RESOURCES/(item['depth_resource']+'.png')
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

class AuthoredDepthGeometry(unittest.TestCase):
    def test_mesh_zbuffer_is_not_inferred_from_photographs(self):
        try:
            import numpy as np
        except ImportError:
            self.skipTest('NumPy required for actual geometry proof')
        import importlib.util
        spec=importlib.util.spec_from_file_location('menu_depth',ROOT/'scripts/prepare-menu-depth.py')
        module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
        mesh=RESOURCES/'RerunXR/Brand/ReconstructionCamera.bytes'
        rgb,depth,covered=module.render_mesh(mesh)
        from PIL import Image
        self.assertTrue(np.array_equal(depth,np.asarray(Image.open(DEPTH/'mast3r-slam.png'))))
        self.assertTrue(np.array_equal(rgb,np.asarray(Image.open(RESOURCES/'RerunXR/MenuIllustrations/mast3r-slam.png'))))
        self.assertEqual(covered,int((depth<65535).sum()))


if __name__=='__main__':
    unittest.main()
