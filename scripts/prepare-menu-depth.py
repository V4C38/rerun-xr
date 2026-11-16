#!/usr/bin/env python3
"""Bake matched RGB/depth directly from licensed intro meshes; no RGB depth inference.

Catalogue and relief thumbnails both use the same licensed source meshes and
actual z-buffer. No source camera calibration or measured scene depth is inferred
from the illustrative hardware models.
"""
from __future__ import annotations
import argparse,hashlib,json,struct,uuid,os
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
RESOURCES=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources'
OUTPUT=RESOURCES/'RerunXR/MenuDepth'
ART=RESOURCES/'RerunXR/MenuIllustrations'
MODELS={'go2-moving':'Go2Robot','ur5-hanoi':'BimanualRig','nuscenes':'SensorVehicle','hocap':'HandCaptureRig','openneuro-mri':'MriScanner','mast3r-slam':'ReconstructionCamera'}
SOURCES=[(name,'RerunXR/MenuIllustrations/'+name,'.png',.150) for name in MODELS]
BRAND_HERO_SHA256='95acc5832b5ec42ce8ca3e8250ef509b69ea7f5c0518e10b181730b78cd7e504'
def digest(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def meta(path, texture=False):
    path = Path(path)
    target = path.with_name(path.name + '.meta')
    if target.exists():
        return
    text = 'fileFormatVersion: 2\nguid: ' + uuid.uuid5(uuid.NAMESPACE_URL, 'rerunxr/menu-depth/' + path.name).hex + '\n'
    if texture:
        text += '''TextureImporter:
  serializedVersion: 13
  mipmaps:
    mipMapMode: 0
    enableMipMap: 0
    sRGBTexture: 0
  isReadable: 0
  textureSettings:
    serializedVersion: 2
    filterMode: 1
    aniso: 0
    mipBias: 0
    wrapU: 1
    wrapV: 1
    wrapW: 1
  maxTextureSize: 512
  textureCompression: 0
  alphaSource: 0
  textureType: 0
  textureShape: 1
  platformSettings:
  - serializedVersion: 3
    buildTarget: DefaultTexturePlatform
    maxTextureSize: 512
    textureFormat: 9
    textureCompression: 0
    overridden: 1
'''
    target.write_text(text)

def meta_rgb(path):
    """Declare PNG presentation assets as textures, not default-imported files."""
    path=Path(path);target=path.with_name(path.name+'.meta')
    guid=next((line.split(':',1)[1].strip() for line in target.read_text().splitlines() if line.startswith('guid:')),None) if target.exists() else None
    guid=guid or uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr/menu-illustration/'+path.name).hex
    target.write_text('fileFormatVersion: 2\nguid: '+guid+'''
TextureImporter:
  externalObjects: {}
  serializedVersion: 13
  mipmaps:
    enableMipMap: 0
  sRGBTexture: 1
  isReadable: 0
  textureSettings:
    serializedVersion: 2
    filterMode: 1
    aniso: 0
    mipBias: 0
    wrapU: 1
    wrapV: 1
    wrapW: 1
  maxTextureSize: 512
  textureCompression: 0
  alphaSource: 0
  textureType: 0
  textureShape: 1
''')
def read_mesh_data(path):
 import numpy as np
 raw=path.read_bytes()
 if len(raw)<16:raise ValueError('Truncated intro mesh')
 magic,version,n,count=struct.unpack_from('<4I',raw)
 legacy=(magic,version)==(0x31525854,1)
 if not legacy and (magic,version)!=(0x32525854,2):raise ValueError('Invalid intro mesh version')
 if not 0<n<=600000 or not 0<count<=1800000 or count%3 or (legacy and count!=n):raise ValueError('Invalid bounded intro mesh')
 if len(raw)!=16+n*(16 if legacy else 28)+4*count:raise ValueError('Invalid intro mesh length')
 vertices=np.frombuffer(raw,dtype='<f4',count=n*3,offset=16).reshape(-1,3).astype('float64')
 offset=16+12*n
 normals=None
 if not legacy:normals=np.frombuffer(raw,dtype='<f4',count=n*3,offset=offset).reshape(-1,3).astype('float64');offset+=12*n
 colors=np.frombuffer(raw,dtype='u1',count=n*4,offset=offset).reshape(-1,4)
 triangles=np.frombuffer(raw,dtype='<u4',count=count,offset=offset+n*4).reshape(-1,3)
 if not np.isfinite(vertices).all() or triangles.max()>=n:raise ValueError('Invalid intro mesh vertex/index')
 if legacy:
  normals=np.zeros_like(vertices);tri=vertices[triangles];face=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0])
  for axis in range(3):np.add.at(normals,triangles[:,axis],face)
  normals/=np.maximum(np.linalg.norm(normals,axis=1,keepdims=True),1e-15)
 elif not np.isfinite(normals).all() or not np.allclose(np.linalg.norm(normals,axis=1),1,atol=.001):raise ValueError('Invalid intro mesh normals')
 return vertices,colors,triangles,normals

def read_mesh(path):
 # Retain the original three-value inspection API.
 vertices,colors,triangles,normals=read_mesh_data(path)
 return vertices,colors,triangles
def render_mesh(path,width=512,height=288):
 import numpy as np
 vertices,colors,triangles,normals=read_mesh_data(path)
 # Orthographic educational product view; this transform is authored, not sensor calibration.
 yaw,pitch=np.deg2rad([145 if path.stem=='Go2Robot' else -30 if path.stem=='SensorVehicle' else -30,-18])
 ry=np.array([[np.cos(yaw),0,np.sin(yaw)],[0,1,0],[-np.sin(yaw),0,np.cos(yaw)]])
 rx=np.array([[1,0,0],[0,np.cos(pitch),-np.sin(pitch)],[0,np.sin(pitch),np.cos(pitch)]])
 p=(vertices-(vertices.min(0)+vertices.max(0))/2)@ry.T@rx.T
 normal_view=normals@ry.T@rx.T
 # Same per-vertex matte lighting as the production TutorialRobot shader.
 light_direction=np.array([-.4,.8,-.5]);light_direction/=np.linalg.norm(light_direction)
 lit_colors=colors[:,:3]*(.6+.4*np.maximum(0,normal_view@light_direction))[:,None]
 span=np.ptp(p,axis=0);scale=min(width*.74/span[0],height*.80/span[1]);screen=p[:,:2]*[scale,-scale]+[width*.5,height*.51]
 lo,hi=p[:,2].min(),p[:,2].max();z=(p[:,2]-lo)/max(hi-lo,1e-9)*.68+.10
 # Uniform matte background is the far plane; all depth comes from the same mesh rasterization.
 yy=np.linspace(0,1,height)[:,None,None];rgb=np.broadcast_to(np.array([[[28.,37.,48.]]])+yy*np.array([[[15.,19.,23.]]]),(height,width,3)).copy()
 depth=np.ones((height,width),dtype='float64');covered=np.zeros((height,width),dtype=bool)
 for ids in triangles:
  q=screen[ids];left=max(0,int(np.floor(q[:,0].min())));right=min(width-1,int(np.ceil(q[:,0].max())));top=max(0,int(np.floor(q[:,1].min())));bottom=min(height-1,int(np.ceil(q[:,1].max())))
  if left>right or top>bottom:continue
  a,b,c=q;den=(b[1]-c[1])*(a[0]-c[0])+(c[0]-b[0])*(a[1]-c[1])
  if abs(den)<1e-7:continue
  x,y=np.meshgrid(np.arange(left,right+1)+.5,np.arange(top,bottom+1)+.5)
  u=((b[1]-c[1])*(x-c[0])+(c[0]-b[0])*(y-c[1]))/den;v=((c[1]-a[1])*(x-c[0])+(a[0]-c[0])*(y-c[1]))/den;w=1-u-v
  candidate=u*z[ids[0]]+v*z[ids[1]]+w*z[ids[2]];region=depth[top:bottom+1,left:right+1];keep=(u>=-1e-8)&(v>=-1e-8)&(w>=-1e-8)&(candidate<region)
  if not keep.any():continue
  color=u[...,None]*lit_colors[ids[0]]+v[...,None]*lit_colors[ids[1]]+w[...,None]*lit_colors[ids[2]]
  rgb[top:bottom+1,left:right+1][keep]=color[keep];region[keep]=candidate[keep];covered[top:bottom+1,left:right+1][keep]=True
 return np.clip(np.round(rgb),0,255).astype('uint8'),np.round(depth*65535).astype('uint16'),int(covered.sum())
def vehicle_manifest():
 path=RESOURCES/'RerunXR/Brand/ResearchVehicle/index.json'
 manifest=json.loads(path.read_text())
 for part in manifest['parts']:
  if not part.get('files'):raise ValueError('Missing vehicle geometry/texture hashes')
  for name,sha in part['files'].items():
   if Path(name).name!=name or digest(path.parent/name)!=sha:raise ValueError('Stale vehicle part: '+name)
 return path

def render_vehicle(args):
 import numpy as np
 from PIL import Image
 folder=args.vehicle_render_dir
 evidence=json.loads((folder/'menu-provenance.json').read_text())
 manifest=vehicle_manifest()
 if evidence['material_manifest_sha256']!=digest(manifest) or not evidence['production_shader'] or evidence['depth_origin']!='bottom-left':raise ValueError('Stale Unity vehicle render')
 for name,key in [('menu-color.png','color_sha256'),('menu-depth.f32','depth_sha256')]:
  if digest(folder/name)!=evidence[key]:raise ValueError('Stale Unity capture: '+name)
 rgb=np.asarray(Image.open(folder/'menu-color.png').convert('RGB'))
 depth=np.flipud(np.fromfile(folder/'menu-depth.f32',dtype='<f4').reshape(288,512))
 if rgb.shape!=(288,512,3) or not np.isfinite(depth).all() or depth.min()<.09 or depth.max()>1.001:raise ValueError('Invalid Unity RGB/depth capture')
 coverage=int((depth<.999).sum())
 if not 10000<coverage<120000:raise ValueError('Invalid vehicle framing')
 return rgb,np.round(np.clip(depth,0,1)*65535).astype('uint16'),coverage

def generate(args):
 from PIL import Image
 OUTPUT.mkdir(parents=True,exist_ok=True);ART.mkdir(parents=True,exist_ok=True);meta(ART)
 folder_meta=ART.with_name(ART.name+'.meta')
 folder_text=folder_meta.read_text()
 if 'folderAsset:' not in folder_text:folder_meta.write_text(folder_text+'folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n')
 rendered={};images=[]
 selected=getattr(args,'only',None)
 previous={r['source_resource']:r for r in json.loads((OUTPUT/'index.json').read_text())['images']} if selected else {}
 for name,model in MODELS.items():
  source='RerunXR/MenuIllustrations/'+name
  if selected and name not in selected:
   retained=previous.get(source) or previous['RerunXR/Examples/'+name]
   retained=dict(retained,source_resource=source,source_sha256=retained['presentation_sha256'],source_size=retained['presentation_size'])
   images.append(retained);continue
  path=RESOURCES/('RerunXR/Brand/'+model+'.bytes')
  if model not in rendered:rendered[model]=render_vehicle(args) if name=='nuscenes' else render_mesh(path)
  rgb,depth,coverage=rendered[model]
  resource='RerunXR/MenuIllustrations/'+name
  color=RESOURCES/(resource+'.png');Image.fromarray(rgb).save(color);meta_rgb(color)
  dp=OUTPUT/(name+'.png');Image.fromarray(depth).save(dp);meta(dp,True)
  source='RerunXR/MenuIllustrations/'+name
  source_path=RESOURCES/(source+'.png')
  provenance=source_path.with_name(name+'.provenance.json');provenance.write_text(json.dumps(dict(source='Licensed illustrative intro model render',mesh_resource='RerunXR/Brand/'+model,mesh_sha256=digest(path),mesh_provenance_sha256=digest(path.with_name(model+'-provenance.json')),output_sha256=digest(source_path),render='Same orthographic source-mesh RGB/depth rasterizer as menu relief; no recorded camera image or inferred depth'),indent=2)+'\n');meta(provenance)
  images.append(dict(source_resource=source,source_sha256=digest(source_path),source_size=list(Image.open(source_path).size),presentation_resource=resource,presentation_sha256=digest(color),presentation_size=[512,288],depth_resource='RerunXR/MenuDepth/'+name,depth_sha256=digest(dp),max_depth_metres=.15,mesh_resource='RerunXR/Brand/'+model,mesh_sha256=digest(path),mesh_provenance_sha256=digest(path.with_name(model+'-provenance.json')),covered_pixels=coverage,depth_semantics='Exact orthographic z-buffer of the presentation mesh; background=far plane; authored shallow relief, not recording depth'))
  if name=='nuscenes':
   material_path=vehicle_manifest()
   binding=dict(material_manifest_resource='RerunXR/Brand/ResearchVehicle/index',material_manifest_sha256=digest(material_path),mesh_role='Simplified compatibility proxy; RGB and depth use the full material presentation')
   images[-1].update(binding)
   images[-1]['depth_semantics']='Exact orthographic z-buffer from Unity full textured presentation geometry; background=far plane; authored relief, not recording depth'
   proof=json.loads(provenance.read_text());proof.update(binding);proof['render']='Production Unity materials and matching full-geometry depth capture';provenance.write_text(json.dumps(proof,indent=2)+'\n')
  print(name,coverage,'mesh pixels',flush=True)
 manifest=dict(schema=2,model=dict(name='Authored intro mesh rasterizer',implementation='scripts/prepare-menu-depth.py',depth_source='licensed/original hero mesh geometry; no ML or camera photograph inference'),images=images)
 (OUTPUT/'index.json').write_text(json.dumps(manifest,indent=2)+'\n');meta(OUTPUT/'index.json');verify()
def verify():
 from PIL import Image
 import numpy as np
 manifest=json.loads((OUTPUT/'index.json').read_text())
 if manifest.get('schema')!=2 or manifest['model']['name']!='Authored intro mesh rasterizer' or len(manifest['images'])!=len(MODELS):raise ValueError('Unexpected authored menu set')
 for record,(name,source,suffix,strength) in zip(manifest['images'],SOURCES):
  if record['source_resource']!=source:raise ValueError('Uncurated source identity')
  original=RESOURCES/(source+suffix);presentation=RESOURCES/(record['presentation_resource']+'.png');depth=RESOURCES/(record['depth_resource']+'.png');mesh=RESOURCES/(record['mesh_resource']+'.bytes')
  if digest(original)!=record['source_sha256'] or list(Image.open(original).size)!=record['source_size']:raise ValueError('Stale source: '+name)
  if digest(presentation)!=record['presentation_sha256'] or digest(depth)!=record['depth_sha256'] or digest(mesh)!=record['mesh_sha256']:raise ValueError('Stale presentation mesh/depth: '+name)
  if digest(mesh.with_name(mesh.stem+'-provenance.json'))!=record['mesh_provenance_sha256']:raise ValueError('Stale mesh provenance')
  if name=='nuscenes' and (record.get('material_manifest_sha256')!=digest(vehicle_manifest())):raise ValueError('Stale full vehicle presentation')
  data=np.asarray(Image.open(depth))
  if data.shape!=(288,512) or data.max()<=data.min() or data.max()>65535 or record['max_depth_metres']!=strength:raise ValueError('Invalid bounded authored depth')
  if Image.open(presentation).size!=Image.open(depth).size:raise ValueError('Mismatched presentation/depth dimensions')
 if digest(RESOURCES/'RerunXR/Brand/MenuHero.jpg')!=BRAND_HERO_SHA256:raise ValueError('Pinned menu artwork changed')
 print('PASS: six curated authored mesh RGB/depth pairs, source and geometry hashes')
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--generate',action='store_true');p.add_argument('--only',nargs='+',choices=list(MODELS),help='Regenerate selected model RGB/depth pairs; verify retained pairs unchanged');p.add_argument('--vehicle-render-dir',type=Path,default=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))/'recording-intros/vehicle');p.add_argument('--cache',type=Path,help='Deprecated: no model/cache required');a=p.parse_args();generate(a) if a.generate else verify()
