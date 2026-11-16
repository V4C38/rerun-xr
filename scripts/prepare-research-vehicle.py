#!/usr/bin/env python3
"""Prepare the attributed production-car geometry with UVs and separate materials."""
import argparse,hashlib,json,struct
from pathlib import Path
import numpy as np,trimesh
p=argparse.ArgumentParser();p.add_argument('--source',type=Path,required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args();original=a.source.with_name('tesla-model-3.glb');a.output.mkdir(parents=True,exist_ok=True)
assert hashlib.sha256(original.read_bytes()).hexdigest()=='78d13400b134a085b3a295935ca08d0eeec2a900e2b42060a4f188ac9e49f70f','Pinned source model differs'
s=trimesh.load(a.source,process=False);bounds=s.bounds;scale=.60/np.ptp(bounds,axis=0)[2];center=bounds.mean(axis=0);groups={}
for node in sorted(s.graph.nodes_geometry):
 transform,key=s.graph[node];g=s.geometry[key];mat=g.visual.material;name=mat.name;v=trimesh.transform_points(g.vertices,transform);v-=[center[0],bounds[0,1],center[2]];v*=scale;v=np.column_stack((v[:,2],v[:,1]+.015,v[:,0]));n=np.asarray(g.vertex_normals)@np.linalg.inv(transform[:3,:3]);n=np.column_stack((n[:,2],n[:,1],n[:,0]));n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-12);uv=np.asarray(g.visual.uv).copy() if hasattr(g.visual,'uv') and g.visual.uv is not None else np.zeros((len(v),2));uv[:,1]=1-uv[:,1]
 groups.setdefault(name,[]).append((v,n,uv,np.asarray(g.faces)[:,::-1],mat))
# Authored, illustrative rooftop sensing hardware; no recording calibration implied.
def hardware(name,mesh,color,metallic=.2,roughness=.35):
 mat=trimesh.visual.material.PBRMaterial(name=name,baseColorFactor=color,metallicFactor=metallic,roughnessFactor=roughness)
 groups.setdefault(name,[]).append((mesh.vertices,mesh.vertex_normals,np.zeros((len(mesh.vertices),2)),mesh.faces[:,::-1],mat))
base=trimesh.creation.uv_sphere(count=[24,32]);base.apply_scale([.044,.012,.032]);base.apply_translation([0,.204,0]);hardware('sensor-pod-body',base,[210,215,219,255])
for name,y,r,h,color in [('lidar-base',.218,.020,.008,[70,77,82,255]),('lidar-window',.233,.018,.024,[13,20,24,255]),('lidar-cap',.247,.019,.004,[185,193,198,255])]:
 mesh=trimesh.creation.cylinder(radius=r,height=h,sections=48);mesh.apply_transform(trimesh.transformations.rotation_matrix(np.pi/2,[1,0,0]));mesh.apply_translation([0,y,0]);hardware(name,mesh,color,.45,.22)
for i in range(6):
 angle=i*np.pi/3;direction=np.array([np.cos(angle),0,np.sin(angle)]);mesh=trimesh.creation.cylinder(radius=.0065,height=.010,sections=32);mesh.apply_transform(trimesh.geometry.align_vectors([0,0,1],direction));mesh.apply_translation(direction*.036+[0,.205,0]);hardware('camera-housing',mesh,[18,23,28,255],.25,.22)
 lens=trimesh.creation.cylinder(radius=.0045,height=.0007,sections=32);lens.apply_transform(trimesh.geometry.align_vectors([0,0,1],direction));lens.apply_translation(direction*.0415+[0,.205,0]);hardware('camera-lens',lens,[27,48,57,255],.7,.08)
rows=[]
for index,(name,parts) in enumerate(sorted(groups.items())):
 vertices=[];normals=[];uvs=[];faces=[];offset=0
 for v,n,uv,f,mat in parts:vertices.append(v);normals.append(n);uvs.append(uv);faces.append(f+offset);offset+=len(v)
 v=np.concatenate(vertices).astype('<f4');n=np.concatenate(normals).astype('<f4');uv=np.concatenate(uvs).astype('<f4');f=np.concatenate(faces).astype('<u4')
 if name.startswith('primary'):
  # Smooth coincident UV-seam vertices on painted bodywork, retaining the source silhouette.
  _,weld=np.unique(np.round(v,7),axis=0,return_inverse=True);tri=v[f[:,::-1]];weighted=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]);smooth=np.zeros((weld.max()+1,3))
  for corner in range(3):np.add.at(smooth,weld[f[:,corner]],weighted)
  smooth=smooth[weld];length=np.linalg.norm(smooth,axis=1);valid=length>1e-12;smooth[valid]/=length[valid,None];valid&=np.sum(smooth*n,axis=1)>.25;n[valid]=smooth[valid]
 resource='part-'+str(index);(a.output/(resource+'.bytes')).write_bytes(struct.pack('<4I',0x33525854,3,len(v),f.size)+v.tobytes()+n.tobytes()+uv.tobytes()+f.tobytes());mat=parts[0][4];color=np.asarray(mat.baseColorFactor if mat.baseColorFactor is not None else [255]*4,dtype=float)/255
 # A restrained white exterior presents the sensor platform without manufacturer livery.
 if name=='primary':color=np.array([.82,.84,.86,1.])
 row=dict(resource=resource,name=name,color=color.tolist(),metallic=float(mat.metallicFactor or 0),roughness=float(mat.roughnessFactor if mat.roughnessFactor is not None else .6),glass='glass' in name.lower() or 'windows' in name.lower(),triangles=len(f))
 for attr,target in [('baseColorTexture','albedo'),('normalTexture','normal'),('metallicRoughnessTexture','metallicRoughness')]:
  image=getattr(mat,attr,None)
  if image is not None:image=image.copy();image.thumbnail((2048,2048));file=resource+'-'+target;image.save(a.output/(file+'.png'));row[target]=file
 row['files']={file:hashlib.sha256((a.output/file).read_bytes()).hexdigest() for file in [resource+'.bytes']+[row[key]+'.png' for key in ['albedo','normal','metallicRoughness'] if key in row]}
 rows.append(row)
# The bounded vertex-colour mesh remains the shared menu-relief geometry.
import importlib.util
spec=importlib.util.spec_from_file_location('intro',Path(__file__).with_name('prepare-six-intro-models.py'));intro=importlib.util.module_from_spec(spec);spec.loader.exec_module(intro)
flat_v=[];flat_f=[];flat_c=[];flat_n=[];offset=0
from scipy.spatial import cKDTree
for name,parts in sorted(groups.items()):
 source_v=[];source_f=[];source_c=[];source_n=[];source_offset=0
 for v,n,uv,f,mat in parts:
  colors=trimesh.visual.color.uv_to_color(uv*np.array([1,-1])+[0,1],mat.baseColorTexture) if mat.baseColorTexture is not None else np.tile(mat.baseColorFactor if mat.baseColorFactor is not None else [255]*4,(len(v),1))
  if name=='primary':colors=np.tile([209,214,219,255],(len(v),1))
  if 'glass' in name:colors=np.tile([26,38,48,255],(len(v),1))
  source_v.append(v);source_f.append(f+source_offset);source_c.append(colors);source_n.append(n);source_offset+=len(v)
 v=np.concatenate(source_v);f=np.concatenate(source_f);c=np.concatenate(source_c);n=np.concatenate(source_n)
 mesh=trimesh.Trimesh(v,f[:,::-1],process=False)
 simple=mesh.simplify_quadric_decimation(face_count=max(12,int(len(f)*.30))) if len(f)>40 else mesh
 simple.update_faces(simple.nondegenerate_faces());simple.remove_unreferenced_vertices()
 if not len(simple.vertices):continue
 _,nearest=cKDTree(v).query(simple.vertices);norm=intro.normals(simple.vertices,simple.faces);bad=np.linalg.norm(norm,axis=1)<.9;norm[bad]=n[nearest[bad]]
 flat_v.append(simple.vertices);flat_f.append(simple.faces[:,::-1]+offset);flat_c.append(c[nearest]);flat_n.append(norm);offset+=len(simple.vertices)
v=np.concatenate(flat_v);f=np.concatenate(flat_f);c=np.concatenate(flat_c);menu_normals=np.concatenate(flat_n)
provenance=dict(source='Tesla 2018 Model 3 by Ameer Studio with authored illustrative sensing hardware',creator='Ameer Studio',title='Research vehicle based on Tesla 2018 Model 3',source_url='https://sketchfab.com/3d-models/tesla-2018-model-3-5ef9b845aaf44203b6d04e2c677e444f',source_download_url='https://raw.githubusercontent.com/jamesalmeida/tesla-infotainment/main/public/car-models/tesla-model-3-2018.glb',source_sha256=hashlib.sha256(original.read_bytes()).hexdigest(),license='CC-BY-4.0',license_url='https://creativecommons.org/licenses/by/4.0/',changes='Coordinate conversion, display scale, white paint and illustrative rooftop sensor hardware. Full material-preserving hero; simplified source geometry for menu relief. Not the original nuScenes vehicle or calibrated sensor geometry.')
intro.Model(v,menu_normals,c,f,provenance).save(a.output.parent/'SensorVehicle.bytes',dict(lidar=[0,.233,0],camera=[-.0415,.205,0]))
(a.output/'index.json').write_text(json.dumps(dict(parts=rows,scale=scale,illustrative=True,source='Tesla 2018 Model 3 by Ameer Studio',source_url='https://sketchfab.com/3d-models/tesla-2018-model-3-5ef9b845aaf44203b6d04e2c677e444f',license='CC-BY-4.0',source_sha256=hashlib.sha256(original.read_bytes()).hexdigest()),indent=2)+'\n')
(a.output/'LICENSE.txt').write_text('Tesla 2018 Model 3 by Ameer Studio. CC BY 4.0.\nhttps://creativecommons.org/licenses/by/4.0/\nhttps://sketchfab.com/3d-models/tesla-2018-model-3-5ef9b845aaf44203b6d04e2c677e444f\nChanges: display scale, coordinate conversion, white paint. Illustrative research platform, not the nuScenes recording vehicle.\n')
print('Prepared',len(rows),'material groups;',sum(r['triangles'] for r in rows),'triangles')

(a.output.parent/'SensorVehicle-LICENSE.txt').write_bytes((a.output/'LICENSE.txt').read_bytes())
expected={'index.json','LICENSE.txt'}
for row in rows:
 expected.add(row['resource']+'.bytes')
 for key in ['albedo','normal','metallicRoughness']:
  if key in row:expected.add(row[key]+'.png')
for path in a.output.iterdir():
 if path.is_file() and path.name not in expected and path.suffix!='.meta':path.unlink()
for path in a.output.glob('*.meta'):
 if not Path(str(path)[:-5]).exists():path.unlink()
