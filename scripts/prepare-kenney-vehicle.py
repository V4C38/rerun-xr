#!/usr/bin/env python3
"""Bake the downloaded CC0 Kenney compact hatchback as an illustrative vehicle.

The identified Zoe download requires Sketchfab authentication. This model is an
explicit substitute, never a claim of Renault geometry or sensor calibration.
"""
import argparse,importlib.util,json,zipfile
from pathlib import Path
ARCHIVE_SHA='fac7dacac5c7874348cf19729af3ef205f3d366493edaf0a827d93f4fdf3d0c4'
MODEL_SHA='bd5c9d4c3b4bdd254a66b8426563a68b1487ae7a5076df3a2488e6ffed7be64f'
URL='https://opengameart.org/sites/default/files/kenney_car-kit_3.1.zip'
def build(cache,Model,normals):
 import numpy as np,trimesh,hashlib,io
 archive=cache/'kenney_car-kit_3.1.zip'
 if hashlib.sha256(archive.read_bytes()).hexdigest()!=ARCHIVE_SHA:raise ValueError('Kenney archive differs')
 with zipfile.ZipFile(archive) as z:blob=z.read('Models/GLB format/hatchback-sports.glb')
 if hashlib.sha256(blob).hexdigest()!=MODEL_SHA:raise ValueError('Kenney hatchback differs')
 scene=trimesh.load(io.BytesIO(blob),file_type='glb',process=False);vertices=[];colors=[];faces=[];offset=0
 for node in sorted(scene.graph.nodes_geometry):
  transform,key=scene.graph[node];g=scene.geometry[key];v=trimesh.transform_points(g.vertices,transform)
  # Bake source texture/material to vertex colour, retaining downloaded geometry.
  visual=g.visual.to_color() if hasattr(g.visual,'to_color') else g.visual
  g.visual=visual
  color=np.asarray(visual.vertex_colors).copy();color[:,3]=255
  vertices.append(v);colors.append(color);faces.append(np.asarray(g.faces)+offset);offset+=len(v)
 v=np.concatenate(vertices);f=np.concatenate(faces);color=np.concatenate(colors);area=np.linalg.norm(np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]]),axis=1);f=f[area>1e-14];used,inverse=np.unique(f,return_inverse=True);v=v[used];color=color[used];f=inverse.reshape(-1,3);v-=[(v[:,0].min()+v[:,0].max())/2,v[:,1].min(),(v[:,2].min()+v[:,2].max())/2];v*=.60/max(np.ptp(v,axis=0));v[:,1]+=.015
 provenance=dict(source='Kenney Car Kit 3.1 compact hatchback (hatchback-sports)',source_url='https://kenney.nl/assets/car-kit',source_download_url=URL,source_archive_sha256=ARCHIVE_SHA,source_sha256=MODEL_SHA,license='CC0-1.0',license_url='https://creativecommons.org/publicdomain/zero/1.0/',changes='Original compact-hatchback mesh and source material colours; display scale, smooth normals and TXR2 encoding. Illustrative substitute, not Renault Zoe geometry or a calibrated sensor rig.',zoe_download_attempt=dict(url='https://api.sketchfab.com/v3/models/ffa8a5d60a7e4713855bacdea8bb3565/download',http_status=401,reason='Authentication credentials were not provided.'))
 return Model(v,normals(v,f),color,f,provenance),dict(vehicle_body=[0,.13,0],wheels=[.12,.06,.18])
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--cache',type=Path,required=True);p.add_argument('--output',type=Path,default=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');a=p.parse_args()
 spec=importlib.util.spec_from_file_location('intro',Path(__file__).with_name('prepare-six-intro-models.py'));m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
 model,features=build(a.cache,m.Model,m.normals);model.save(a.output/'SensorVehicle.bytes',features)
 with zipfile.ZipFile(a.cache/'kenney_car-kit_3.1.zip') as z:(a.output/'SensorVehicle-LICENSE.txt').write_bytes(z.read('License.txt'))
 print(json.dumps(dict(vertices=len(model.vertices),triangles=len(model.indices)//3,illustrative=True)))
if __name__=='__main__':main()
