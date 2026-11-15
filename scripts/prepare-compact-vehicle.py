#!/usr/bin/env python3
"""Bake the pinned downloaded CC0 compact hatchback into the introduction mesh.

The source is an unbranded illustrative substitute, not Renault Zoe geometry or
recording calibration. Original component geometry and material colours survive.
"""
import argparse, hashlib, importlib.util, json
from pathlib import Path
SOURCE_NAME='silver-five-door-compact-hatchback.glb'
SOURCE_SHA='0c4970bf8673e60bcc7b2db007f1fdd78f4dd393e8f24ff1d05b393ac52a4067'
SOURCE_URL='https://www.innerscene.com/tools/library/3d-parts/silver-five-door-compact-hatchback-6bf4a878'
DOWNLOAD_URL='https://files.innerscene.com/library/silver-five-door-compact-hatchback-6bf4a878/d40c0ce1ee7464556dc8/silver-five-door-compact-hatchback.glb'
LICENSE='Silver five-door compact hatchback by Innerscene.\nPublic domain: CC0 1.0 Universal.\n'+SOURCE_URL+'\nhttps://creativecommons.org/publicdomain/zero/1.0/\n\nThe original publisher states: "Public domain (CC0). Free to use, modify and redistribute for any purpose, including commercially, with no credit required."\n\nIllustrative unbranded substitute, not Renault Zoe geometry or a calibrated sensor rig. Original component geometry and source material colours with opaque dark-blue glazing for the non-transmissive display shader; authored display scale, smooth normals and TXR2 encoding.\n'
def build(cache,Model,normals):
 import numpy as np, trimesh
 source=cache/SOURCE_NAME
 if hashlib.sha256(source.read_bytes()).hexdigest()!=SOURCE_SHA:raise ValueError('Compact hatchback source differs')
 scene=trimesh.load(source,process=False);vertices=[];vertex_normals=[];colors=[];faces=[];offset=0
 for node in sorted(scene.graph.nodes_geometry):
  transform,key=scene.graph[node];geometry=scene.geometry[key]
  v=trimesh.transform_points(geometry.vertices,transform)
  n=np.asarray(geometry.vertex_normals)@np.linalg.inv(transform[:3,:3]);n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-15)
  visual=geometry.visual.to_color() if hasattr(geometry.visual,'to_color') else geometry.visual
  color=np.asarray(visual.vertex_colors).copy();color[:,3]=255
  # The lightweight hero shader has no glass transmission. A restrained opaque
  # blue-grey finish keeps the source glazing readable as windows.
  if 'glass' in geometry.visual.material.name.lower():color[:]=[35,59,72,255]
  f=np.asarray(geometry.faces).copy()
  # glTF right-handed coordinates to Unity left-handed coordinates. Preserve
  # source normals and winding rather than re-smoothing disconnected trim.
  v[:,2]*=-1;n[:,2]*=-1;f=f[:,::-1]
  vertices.append(v);vertex_normals.append(n);colors.append(color);faces.append(f+offset);offset+=len(v)
 v=np.concatenate(vertices);n=np.concatenate(vertex_normals);f=np.concatenate(faces);color=np.concatenate(colors)
 area=np.linalg.norm(np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]]),axis=1);f=f[area>1e-14]
 used,inverse=np.unique(f,return_inverse=True);v=v[used];n=n[used];color=color[used];f=inverse.reshape(-1,3)
 bounds=np.stack((v.min(axis=0),v.max(axis=0)));dimensions=np.ptp(v,axis=0)
 v-=[bounds[:,0].mean(),bounds[0,1],bounds[:,2].mean()];v*=.60/dimensions[0];v[:,1]+=.015
 provenance=dict(source='Silver five-door compact hatchback by Innerscene',creator='Innerscene',title='Silver five-door compact hatchback',source_url=SOURCE_URL,source_download_url=DOWNLOAD_URL,source_sha256=SOURCE_SHA,license='CC0-1.0',license_url='https://creativecommons.org/publicdomain/zero/1.0/',source_dimensions_m=dimensions.tolist(),source_nodes=len(scene.graph.nodes_geometry),changes='Original detailed component geometry, source smooth normals and UV material colours sampled to vertices; glazing given an opaque dark-blue display finish; handedness conversion, 0.60 m display length and TXR2 encoding. No geometry decimation. Illustrative unbranded substitute, not Renault Zoe geometry or a calibrated sensor rig.',source_orientation='Source and display length along X; front toward negative X; Y up. Introduction yaw -30 degrees shows front quarter.')
 return Model(v,n,color,f,provenance),dict(vehicle_body=[0,.15,-.10],wheels=[-.19,.061,-.13])
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--cache',type=Path,required=True);p.add_argument('--output',type=Path,default=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');a=p.parse_args()
 spec=importlib.util.spec_from_file_location('intro',Path(__file__).with_name('prepare-six-intro-models.py'));module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
 model,features=build(a.cache,module.Model,module.normals);model.save(a.output/'SensorVehicle.bytes',features);(a.output/'SensorVehicle-LICENSE.txt').write_text(LICENSE)
 print(json.dumps(dict(vertices=len(model.vertices),triangles=len(model.indices)//3,illustrative=True,source_sha256=SOURCE_SHA)))
if __name__=='__main__':main()
