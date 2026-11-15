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

    def test_banner_uses_original_rgb_and_bounded_source_bound_depth(self):
        item=json.loads((DEPTH/'banner.json').read_text())['images'][0]
        source=RESOURCES/'RerunXR/Brand/MenuHero.jpg'
        depth=DEPTH/'banner.png'
        self.assertEqual(item['source_resource'], 'RerunXR/Brand/MenuHero')
        self.assertEqual(item['presentation_resource'],item['source_resource'])
        self.assertEqual(item['source_sha256'],hashlib.sha256(source.read_bytes()).hexdigest())
        self.assertEqual(item['presentation_sha256'],item['source_sha256'])
        self.assertEqual(item['depth_sha256'],hashlib.sha256(depth.read_bytes()).hexdigest())
        self.assertEqual(item['max_depth_metres'],.035)
        self.assertIn('not measured',item['depth_semantics'])
        self.assertEqual(struct.unpack_from('>IIBB',depth.read_bytes(),16),(512,288,16,0))
        self.assertIn('sRGBTexture: 0',depth.with_name(depth.name+'.meta').read_text())

    def test_original_source_and_depth_pairs_are_current(self):
        manifest=json.loads((DEPTH/'index.json').read_text())
        expected={'RerunXR/MenuIllustrations/go2-moving','RerunXR/MenuIllustrations/ur5-hanoi','RerunXR/MenuIllustrations/nuscenes','RerunXR/MenuIllustrations/hocap','RerunXR/MenuIllustrations/openneuro-mri','RerunXR/MenuIllustrations/mast3r-slam'}
        self.assertEqual({p['source_resource'] for p in manifest['images']},expected)
        self.assertEqual(len(manifest['images']),6)
        self.assertEqual(manifest['model']['name'],'Authored intro mesh rasterizer')
        for item in manifest['images']:
            source=RESOURCES/(item['source_resource']+('.jpg' if item['source_resource'].endswith('MenuHero') else '.png'))
            depth=RESOURCES/(item['depth_resource']+'.png')
            self.assertEqual(hashlib.sha256(source.read_bytes()).hexdigest(),item['source_sha256'])
            self.assertEqual(item['source_resource'],item['presentation_resource'])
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
