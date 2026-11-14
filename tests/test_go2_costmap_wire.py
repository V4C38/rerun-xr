"""The live Go2 gate must fetch a textured occupancy quad, including its pixels."""
import hashlib
import importlib.util
from pathlib import Path
import struct
import unittest


class Go2CostmapWireTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path=Path(__file__).resolve().parents[1]/'scripts/verify-go2-demo.py'
        spec=importlib.util.spec_from_file_location('go2_costmap_gate',path)
        cls.gate=importlib.util.module_from_spec(spec);spec.loader.exec_module(cls.gate)

    def setUp(self):
        positions=[[-3.,-3.,0.],[3.,-3.,0.],[3.,3.,0.],[-3.,3.,0.]]
        uv=[[0.,1.],[1.,1.],[1.,0.],[0.,0.]]
        self.pixels=bytes([72,73,129,255,0,0,0,255,36,36,64,255,72,73,129,255])
        self.source={'positions':positions,'triangle_indices':[[0,1,2],[0,2,3]],'uv':uv,
                     'texture_format':{'width':2,'height':2},'texture_sha256':hashlib.sha256(self.pixels).hexdigest()}
        payload=struct.pack('<II12f',4,6,*[x for p in positions for x in p])+bytes([255]*16)+struct.pack('<6I',0,1,2,0,2,3)
        payload+=struct.pack('<IQ4sB3x',5,456,bytes([255]*4),1)+struct.pack('<8f',*[x for p in uv for x in p])
        self.mesh=struct.pack('<4sHHQII',b'MESH',1,0,123,7,len(payload))+payload
        payload=struct.pack('<HHBBH',2,2,4,1,0)+self.pixels
        self.image=struct.pack('<4sHHQII',b'IMG ',1,0,456,7,len(payload))+payload

    def test_valid_material_keeps_scale_topology_uv_and_exact_rgba(self):
        mesh=self.gate.costmap_mesh(self.mesh,self.source)
        texture=self.gate.costmap_texture(self.image,self.source,self.pixels)
        self.assertEqual(mesh['texture_blob_id'],texture['texture_blob_id'])
        self.assertEqual(texture['wire_pixel_sha256'],self.source['texture_sha256'])

    def test_vertex_only_costmap_cannot_pass_the_live_material_gate(self):
        damaged=bytearray(self.mesh);struct.pack_into('<IQ',damaged,120,0,0)
        with self.assertRaisesRegex(AssertionError,'UVs and a texture dependency'):
            self.gate.costmap_mesh(damaged,self.source)

    def test_flipped_uv_is_rejected(self):
        damaged=bytearray(self.mesh);struct.pack_into('<f',damaged,144,0.)
        with self.assertRaisesRegex(AssertionError,'UV orientation'):
            self.gate.costmap_mesh(damaged,self.source)

    def test_changed_texture_pixels_are_rejected(self):
        damaged=bytearray(self.image);damaged[32]^=1
        with self.assertRaisesRegex(AssertionError,'texture pixels differ'):
            self.gate.costmap_texture(damaged,self.source,self.pixels)

    def test_legacy_and_retained_declarations_identify_mesh_by_actual_header(self):
        frames={123:self.mesh,456:self.image}
        for part in [
            {'blob_ids':[123,456],'resource_blob_ids':[456],'params':{}},
            {'blob_ids':[123],'resource_blob_ids':[456],'params':{'mesh_draws':[{'blob_id':123}]}},
        ]:
            with self.subTest(part=part):
                identities=self.gate.costmap_geometry_ids(part)
                self.assertEqual(self.gate.costmap_mesh_id(identities,frames),123)
                self.assertEqual(self.gate.costmap_mesh(frames[123],self.source)['texture_blob_id'],456)

    def test_texture_alone_cannot_replace_costmap_geometry(self):
        with self.assertRaisesRegex(AssertionError,'single textured quad'):
            self.gate.costmap_mesh_id([456],{456:self.image})


if __name__=='__main__':unittest.main()
