"""Floor presentation alignment remains source-bound and leaves source geometry untouched."""
import hashlib,importlib.util,json,pathlib,struct,tempfile,unittest
S=importlib.util.spec_from_file_location('mast3r_floor',pathlib.Path(__file__).parents[1]/'scripts/selection_mast3r.py');m=importlib.util.module_from_spec(S);S.loader.exec_module(m)
class FloorTests(unittest.TestCase):
 def test_tilted_floor_becomes_horizontal_and_source_stays_unchanged(self):
  try:import numpy as np
  except ImportError:self.skipTest('numpy is installed in the source-export environment')
  with tempfile.TemporaryDirectory() as td:
   p=pathlib.Path(td);source=p/'source.rrd';source.write_bytes(b'original source');package=p/'package';(package/'blobs').mkdir(parents=True)
   x,z=np.meshgrid(np.linspace(-1,1,20),np.linspace(1,3,20));points=np.column_stack([x.ravel(),1+.4*x.ravel()+.2*z.ravel(),z.ravel()]);lo=points.min(0);hi=points.max(0);scale=(hi-lo)/65535;quant=np.zeros((len(points),4),dtype='<u2');quant[:,:3]=np.rint((points-lo)/scale).astype('<u2')
   raw=b'PNTS'+b'\0'*20+struct.pack('<9fIIf',*lo,*hi,*scale,len(points),1,.01)+quant.tobytes()+bytes(len(points)*4);(package/'points').write_bytes(raw)
   (package/'index').write_bytes(bytes(32)+struct.pack('<QIIQ',7,1,len(raw),0)+bytes(40));(package/'blobs/directory.json').write_text(json.dumps(dict(pages=[dict(file_id=2)])))
   angle=np.pi/4;view=np.array([[np.cos(angle),np.sin(angle),0],[-np.sin(angle),np.cos(angle),0],[0,0,1],[.25,.1,-.4]])
   manifest=dict(source_sha256=hashlib.sha256(source.read_bytes()).hexdigest(),files=[dict(id=1,path='points'),dict(id=2,path='index')]);(package/'manifest.json').write_text(json.dumps(manifest));samples=p/'samples.json';samples.write_text(json.dumps(dict(manifest_sha256=hashlib.sha256((package/'manifest.json').read_bytes()).hexdigest(),samples=[dict(frame=1900,entities=[dict(kind='points',blob_ids=[7],params=dict(view_coordinates='RDF',root_from_geometry=[1,0,0,0,1,0,0,0,1,0,0,0],view_from_root=view.reshape(-1).tolist(),view_origin='/world'))])])));before=source.read_bytes();result=m.derive_floor_alignment(source,package,samples)
   q=np.array(result['rotation_xyzw']);v=q[:3];w=q[3];normal=-np.array(result['source_plane_normal'])*[1,-1,1];rotated=normal+2*np.cross(v,np.cross(v,normal)+w*normal)
   self.assertTrue(np.allclose(rotated,[0,1,0],atol=1e-7))
   # Independently carry the source points through the actual recorded view
   # and RDF axes, then the descriptor quaternion. Ignoring view_from_root
   # (the previous bug) leaves this plane visibly tilted and fails this check.
   presented=(points@view[:3]+view[3])*[1,-1,1]
   aligned=presented+2*np.cross(v,np.cross(v,presented)+w*presented)
   self.assertLess(float(np.ptp(aligned[:,1])),1e-4)
   self.assertAlmostEqual(float(aligned[:,1].mean()),result['floor_height'],places=4)
   self.assertEqual(result['source_plane_coordinate_frame'],'recorded_view_before_axes')
   self.assertEqual(result['source_view_origin'],'/world')
   root_normal=np.array([-.4,1,-.2]);root_normal/=np.linalg.norm(root_normal)
   old_up=-root_normal*[1,-1,1];bad=np.r_[np.cross(old_up,[0,1,0]),1+old_up[1]];bad/=np.linalg.norm(bad)
   wrong=presented+2*np.cross(bad[:3],np.cross(bad[:3],presented)+bad[3]*presented)
   self.assertGreater(float(np.ptp(wrong[:,1])),.5,'root-only quaternion must fail for a nonidentity recorded view')
   self.assertLess(result['fitting']['residual_sigma'],1e-4);self.assertLess(result['floor_height'],0);self.assertEqual(source.read_bytes(),before)
   source.write_bytes(b'changed')
   with self.assertRaisesRegex(ValueError,'does not bind'):m.derive_floor_alignment(source,package,samples)
if __name__=='__main__':unittest.main()
