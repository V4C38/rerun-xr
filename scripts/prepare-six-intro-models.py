#!/usr/bin/env python3
"""Bake pinned licensed source models into bounded indexed, smooth-normal TXR2 meshes.

Requires numpy, trimesh, Pillow, fast-simplification, pycollada and PyYAML. Source downloads belong in
an external cache, never the repository. No authored boxes or placeholder rigs.
"""
import argparse, hashlib, json, struct, uuid
from pathlib import Path

HAND_URL='https://cdn.artec3d.com/content-hub-3dmodels/hand-ply.7z?VersionId=dpiGMk34fv5g.2GjC3Ug__Rwflh3B12W'
HAND_SHA='5ca94832cd2963f22e697401bff79d83384bcf93e6c585fff2e96aced0fb2a8f'
HAND_PLY_SHA='66d3291d5285a05fbaa9137972cc80c38cb42f640cb96fd59377beea23465109'
CAMERA_URL='https://files.innerscene.com/library/compact-camera-f5cb8504/a1ee17f830e3b692d62d/compact-camera.glb'
CAMERA_SHA='4b804e4fe57632b1263c3017be2f330910bd586a70b4a60fa2dfec3a2a98e102'
MAGIC=0x32525854

def digest(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def pinned(path,sha):
 if digest(path)!=sha:raise ValueError('Source hash mismatch: '+str(path))
 return path

def normals(vertices,faces):
 import numpy as np
 # Area-weighted smooth normals, independent of optional scipy availability.
 n=np.zeros_like(vertices,dtype=np.float64);tri=vertices[faces];face=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0])
 for axis in range(3):np.add.at(n,faces[:,axis],face)
 # Coincident two-sided source triangles can cancel the averaged normal.
 # Fall back to an incident non-degenerate source face, never a zero vector.
 for axis in range(3):
  ids=faces[:,axis];bad=(np.linalg.norm(n[ids],axis=1)<1e-14)&(np.linalg.norm(face,axis=1)>1e-14);n[ids[bad]]=face[bad]
 return n/np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-15)

class Model:
 def __init__(self,vertices,normals,colors,indices,provenance):
  import numpy as np
  self.vertices=np.asarray(vertices,dtype='<f4');self.normals=np.asarray(normals,dtype='<f4');self.colors=np.asarray(colors,dtype=np.uint8);self.indices=np.asarray(indices,dtype='<u4').reshape(-1);self.provenance=provenance
 def save(self,path,features):
  import numpy as np
  n=len(self.vertices);count=len(self.indices)
  if not 0<n<=600000 or not 0<count<=1800000 or count%3 or self.indices.max()>=n:raise ValueError('Unbounded indexed mesh')
  if self.normals.shape!=(n,3) or self.colors.shape!=(n,4) or not np.isfinite(self.vertices).all() or not np.isfinite(self.normals).all():raise ValueError('Invalid vertex data')
  if not np.allclose(np.linalg.norm(self.normals,axis=1),1,atol=1e-4):raise ValueError('Invalid smooth normals')
  data=struct.pack('<4I',MAGIC,2,n,count)+self.vertices.tobytes()+self.normals.tobytes()+self.colors.tobytes()+self.indices.tobytes();path.write_bytes(data)
  provenance=dict(self.provenance,format='TXR2',vertices=n,triangles=count//3,features=features,output_sha256=hashlib.sha256(data).hexdigest(),presentation='Licensed illustrative source geometry; authored scale, pose and materials, not recording calibration or verified hardware identity')
  path.with_name(path.stem+'-provenance.json').write_text(json.dumps(provenance,indent=2)+'\n')

def hand_model(cache):
 import numpy as np,trimesh
 pinned(cache/'hand-ply.7z',HAND_SHA)
 source=pinned(cache/'Hand.ply/Hand.ply',HAND_PLY_SHA)
 mesh=trimesh.load(source,process=False).simplify_quadric_decimation(face_count=50000)
 # Source scan is in millimetres. Keep its anatomical proportions; bottom at zero.
 v=mesh.vertices.copy();v[:,0]-=(v[:,0].min()+v[:,0].max())/2;v[:,1]-=v[:,1].min();v[:,2]-=(v[:,2].min()+v[:,2].max())/2;v*=.44/np.ptp(v[:,1]);v[:,1]+=.015
 # Present the palm towards the viewer, whose menu is on local negative Z.
 v[:,2]*=-1;faces=mesh.faces[:,::-1];n=normals(v,faces)
 color=np.tile([203,172,147,255],(len(v),1))
 provenance=dict(source='Hand by Artec Group inc. / Artec 3D',source_url='https://www.artec3d.com/3d-models/hand',source_archive_url=HAND_URL,source_archive_sha256=HAND_SHA,source_sha256=HAND_PLY_SHA,license='CC-BY-3.0',license_url='https://creativecommons.org/licenses/by/3.0/',changes='Quadric decimation from 800000 to 50000 triangles; scale, coordinate reflection, smooth normals and illustrative warm material',license_note='The downloaded archive explicitly supplies CC BY 3.0; its current web page separately states CC BY 4.0. This asset uses the archive grant.')
 return Model(v,n,color,faces,provenance),dict(hand_surface=[0,.22,-.015],joint_annotations=[.07,.33,-.01])

def camera_model(cache):
 import numpy as np,trimesh
 source=pinned(cache/'compact-camera.glb',CAMERA_SHA);scene=trimesh.load(source,process=False);vertices=[];norms=[];colors=[];faces=[];offset=0
 for node in sorted(scene.graph.nodes_geometry):
  transform,key=scene.graph[node];g=scene.geometry[key];v=np.asarray(g.vertices);uv=np.asarray(g.visual.uv);n=np.asarray(g.vertex_normals);f=np.asarray(g.faces)
  # Two deterministic subdivision rounds retain printed material details in the
  # vertex-colour format, while retaining interpolated source smooth normals.
  for unused in range(2):
   edges=np.sort(np.concatenate((f[:,[0,1]],f[:,[1,2]],f[:,[2,0]])),axis=1);unique,inverse=np.unique(edges,axis=0,return_inverse=True);a,b,c=inverse.reshape(3,-1)+len(v)
   v=np.concatenate((v,(v[unique[:,0]]+v[unique[:,1]])/2));uv=np.concatenate((uv,(uv[unique[:,0]]+uv[unique[:,1]])/2));n=np.concatenate((n,(n[unique[:,0]]+n[unique[:,1]])/2));f=np.concatenate((np.column_stack((f[:,0],a,c)),np.column_stack((a,f[:,1],b)),np.column_stack((c,b,f[:,2])),np.column_stack((a,b,c))))
  n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-15)
  material=g.visual.material;rgba=np.asarray(trimesh.visual.color.uv_to_color(uv,material.baseColorTexture),dtype=np.uint8) if material.baseColorTexture is not None else np.tile(np.asarray(material.baseColorFactor,dtype=np.uint8),(len(v),1))
  # This is an illustrative solid model, not a real-time transmission renderer.
  # Keep lens dark/blue instead of importing white transparent optical surfaces.
  if 'glass' in material.name.lower():rgba=np.tile([36,86,110,255],(len(v),1))
  rgba[:,3]=255
  v=trimesh.transform_points(v,transform);n=n@np.linalg.inv(transform[:3,:3]);v[:,2]*=-1;n[:,2]*=-1;f=f[:,::-1]
  vertices.append(v);norms.append(n);colors.append(rgba);faces.append(f+offset);offset+=len(v)
 v=np.concatenate(vertices);n=np.concatenate(norms);n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-15);v[:,0]-=(v[:,0].min()+v[:,0].max())/2;v[:,1]-=v[:,1].min();v[:,2]-=(v[:,2].min()+v[:,2].max())/2;v*=.48/np.ptp(v[:,0]);v[:,1]+=.03
 provenance=dict(source='Compact camera by Innerscene',source_url='https://www.innerscene.com/tools/library/3d-parts/compact-camera-f5cb8504',source_download_url=CAMERA_URL,source_sha256=CAMERA_SHA,license='CC0-1.0',license_url='https://creativecommons.org/publicdomain/zero/1.0/',changes='Coordinate reflection and illustrative scale; two indexed subdivision rounds; source UV base-colour sampled to vertices; optical glass given opaque dark-blue illustrative finish; source smooth normals retained')
 return Model(v,n,np.concatenate(colors),np.concatenate(faces),provenance),dict(camera=[0,.17,-.12],estimated_pose=[.17,.20,0])

def robot_model(cache):
 import importlib.util
 path=Path(__file__).with_name('prepare-ur5-intro.py');spec=importlib.util.spec_from_file_location('ur5_intro',path);module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
 return module.build(cache,Model,normals)

def car_model(cache):
 # The material-preserving vehicle is regenerated by prepare-research-vehicle.py.
 # Reuse its hash-bound relief mesh here instead of replacing it with the retired hatchback.
 import numpy as np
 brand=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'
 profile=json.loads((brand/'SensorVehicle-provenance.json').read_text());path=pinned(brand/'SensorVehicle.bytes',profile['output_sha256']);data=path.read_bytes();magic,version,n,count=struct.unpack_from('<4I',data)
 if (magic,version)!=(MAGIC,2):raise ValueError('Vehicle relief must use TXR2')
 v=np.frombuffer(data,dtype='<f4',count=n*3,offset=16).reshape(n,3);norm=np.frombuffer(data,dtype='<f4',count=n*3,offset=16+n*12).reshape(n,3);colors=np.frombuffer(data,dtype=np.uint8,count=n*4,offset=16+n*24).reshape(n,4);indices=np.frombuffer(data,dtype='<u4',count=count,offset=16+n*28)
 return Model(v,norm,colors,indices,profile),profile['features']

def models(cache):
 for name,builder in [('HandCaptureRig',hand_model),('ReconstructionCamera',camera_model),('SensorVehicle',car_model)]:
  model,features=builder(cache);yield name,model,features
 model,features=robot_model(cache);yield 'BimanualRig',model,features

def meta(path):
 target=Path(str(path)+'.meta')
 if not target.exists():target.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:sourced-intro:'+path.name).hex+'\n')
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--cache',type=Path,required=True);p.add_argument('--output',type=Path,default=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');a=p.parse_args();a.output.mkdir(parents=True,exist_ok=True)
 for name,model,features in models(a.cache):
  path=a.output/(name+'.bytes');model.save(path,features)
  for f in [path,path.with_name(path.stem+'-provenance.json')]:meta(f)
  print(name,len(model.vertices),'vertices',len(model.indices)//3,'triangles',flush=True)
 # Retain the exact archive license, including its older explicit version.
 license=a.output/'HandCaptureRig-LICENSE.txt';license.write_bytes(pinned(a.cache/'Hand.ply/license.txt','4211d679dceb5d5e7d11541db839c2cbafcd7a5fa746c903da36b30c369178cc').read_bytes());meta(license)
 license=a.output/'BimanualRig-LICENSE.txt';license.write_text('Official UR5e visual meshes: BSD-3-Clause. Robotiq 2F-85 visual meshes: BSD-2-Clause.\nStatic illustrative pose, source geometry and smooth normals; authored joint angles, attachment, scale and palette.\n\nUR5e original notice:\n'+(a.cache/'ur5e-official/LICENSE').read_text()+'\nRobotiq original notice:\n'+(a.cache/'robotiq-2f85/LICENSE').read_text());meta(license)
 import importlib.util
 vehicle_spec=importlib.util.spec_from_file_location('compact_vehicle',Path(__file__).with_name('prepare-compact-vehicle.py'));vehicle=importlib.util.module_from_spec(vehicle_spec);vehicle_spec.loader.exec_module(vehicle)
 license=a.output/'SensorVehicle-LICENSE.txt';license.write_text((a.output/'ResearchVehicle/LICENSE.txt').read_text());meta(license)
 license=a.output/'ReconstructionCamera-LICENSE.txt';license.write_text('Compact camera by Innerscene. CC0 1.0 Universal.\nhttps://www.innerscene.com/tools/library/3d-parts/compact-camera-f5cb8504\nhttps://creativecommons.org/publicdomain/zero/1.0/\n');meta(license)
if __name__=='__main__':main()
