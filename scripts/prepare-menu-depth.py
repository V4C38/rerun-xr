#!/usr/bin/env python3
"""Bake matched RGB/depth directly from licensed intro meshes; no RGB depth inference.

Gallery photographs remain original catalogue thumbnails. Only curated menu relief
uses separate, explicitly authored hardware illustrations and their actual z-buffer.
No source camera calibration or measured scene depth is inferred from photographs.
"""
from __future__ import annotations
import argparse,hashlib,json,struct,uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
RESOURCES=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources'
OUTPUT=RESOURCES/'RerunXR/MenuDepth'
ART=RESOURCES/'RerunXR/MenuIllustrations'
MODELS={'go2-moving':'Go2Robot','aist':'BimanualRig','pandaset':'SensorVehicle','hocap':'HandCaptureRig','openneuro-mri':'MriScanner','mast3r-slam':'ReconstructionCamera'}
SOURCES=[('MenuHero','RerunXR/Brand/MenuHero','.jpg',.150),*[(name,'RerunXR/Examples/'+name,'.png',.150) for name in MODELS]]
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
def read_mesh(path):
 import numpy as np
 raw=path.read_bytes();magic,version,n,count=struct.unpack_from('<4I',raw)
 if (magic,version)!=(0x31525854,1) or not 0<n<=600000 or count!=n or len(raw)!=16+20*n:raise ValueError('Invalid bounded intro mesh')
 return np.frombuffer(raw,dtype='<f4',count=n*3,offset=16).reshape(-1,3).astype('float64'),np.frombuffer(raw,dtype='u1',count=n*4,offset=16+n*12).reshape(-1,4),np.frombuffer(raw,dtype='<u4',count=n,offset=16+n*16).reshape(-1,3)
def render_mesh(path,width=512,height=288):
 import numpy as np
 vertices,colors,triangles=read_mesh(path)
 # Orthographic educational product view; this transform is authored, not sensor calibration.
 yaw,pitch=np.deg2rad([145 if path.stem=='Go2Robot' else -30,-18])
 ry=np.array([[np.cos(yaw),0,np.sin(yaw)],[0,1,0],[-np.sin(yaw),0,np.cos(yaw)]])
 rx=np.array([[1,0,0],[0,np.cos(pitch),-np.sin(pitch)],[0,np.sin(pitch),np.cos(pitch)]])
 p=(vertices-(vertices.min(0)+vertices.max(0))/2)@ry.T@rx.T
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
  normal=np.cross(p[ids[1]]-p[ids[0]],p[ids[2]]-p[ids[0]]);normal/=max(np.linalg.norm(normal),1e-12);light=.70+.30*abs(normal@np.array([-.35,.6,-.72]))
  color=(u[...,None]*colors[ids[0],:3]+v[...,None]*colors[ids[1],:3]+w[...,None]*colors[ids[2],:3])*light
  rgb[top:bottom+1,left:right+1][keep]=color[keep];region[keep]=candidate[keep];covered[top:bottom+1,left:right+1][keep]=True
 return np.clip(np.round(rgb),0,255).astype('uint8'),np.round(depth*65535).astype('uint16'),int(covered.sum())
def generate(args):
 from PIL import Image
 OUTPUT.mkdir(parents=True,exist_ok=True);ART.mkdir(parents=True,exist_ok=True);meta(ART)
 folder_meta=ART.with_name(ART.name+'.meta')
 folder_text=folder_meta.read_text()
 if 'folderAsset:' not in folder_text:folder_meta.write_text(folder_text+'folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n')
 rendered={};images=[]
 for name,model in [('MenuHero','Go2Robot'),*MODELS.items()]:
  path=RESOURCES/('RerunXR/Brand/'+model+'.bytes')
  if model not in rendered:rendered[model]=render_mesh(path)
  rgb,depth,coverage=rendered[model]
  resource='RerunXR/Brand/MenuHero' if name=='MenuHero' else 'RerunXR/MenuIllustrations/'+name
  color=RESOURCES/(resource+('.jpg' if name=='MenuHero' else '.png'));Image.fromarray(rgb).save(color,**({'quality':95,'subsampling':0} if name=='MenuHero' else {}));meta_rgb(color)
  dp=OUTPUT/(name+'.png');Image.fromarray(depth).save(dp);meta(dp,True)
  source='RerunXR/Brand/MenuHero' if name=='MenuHero' else 'RerunXR/Examples/'+name
  source_path=RESOURCES/(source+('.jpg' if name=='MenuHero' else '.png'))
  images.append(dict(source_resource=source,source_sha256=digest(source_path),source_size=list(Image.open(source_path).size),presentation_resource=resource,presentation_sha256=digest(color),presentation_size=[512,288],depth_resource='RerunXR/MenuDepth/'+name,depth_sha256=digest(dp),max_depth_metres=.15,mesh_resource='RerunXR/Brand/'+model,mesh_sha256=digest(path),mesh_provenance_sha256=digest(path.with_name(model+'-provenance.json')),covered_pixels=coverage,depth_semantics='Exact orthographic z-buffer of the presentation mesh; background=far plane; authored shallow relief, not recording depth'))
  print(name,coverage,'mesh pixels',flush=True)
 manifest=dict(schema=2,model=dict(name='Authored intro mesh rasterizer',implementation='scripts/prepare-menu-depth.py',depth_source='licensed/original hero mesh geometry; no ML or camera photograph inference'),images=images)
 (OUTPUT/'index.json').write_text(json.dumps(manifest,indent=2)+'\n');meta(OUTPUT/'index.json');verify()
def verify():
 from PIL import Image
 import numpy as np
 manifest=json.loads((OUTPUT/'index.json').read_text())
 if manifest.get('schema')!=2 or manifest['model']['name']!='Authored intro mesh rasterizer' or len(manifest['images'])!=7:raise ValueError('Unexpected authored menu set')
 for record,(name,source,suffix,strength) in zip(manifest['images'],SOURCES):
  if record['source_resource']!=source:raise ValueError('Uncurated source identity')
  original=RESOURCES/(source+suffix);presentation=RESOURCES/(record['presentation_resource']+('.jpg' if name=='MenuHero' else '.png'));depth=RESOURCES/(record['depth_resource']+'.png');mesh=RESOURCES/(record['mesh_resource']+'.bytes')
  if digest(original)!=record['source_sha256'] or list(Image.open(original).size)!=record['source_size']:raise ValueError('Stale source: '+name)
  if digest(presentation)!=record['presentation_sha256'] or digest(depth)!=record['depth_sha256'] or digest(mesh)!=record['mesh_sha256']:raise ValueError('Stale presentation mesh/depth: '+name)
  if digest(mesh.with_name(mesh.stem+'-provenance.json'))!=record['mesh_provenance_sha256']:raise ValueError('Stale mesh provenance')
  data=np.asarray(Image.open(depth))
  if data.shape!=(288,512) or data.max()<=data.min() or data.max()>65535 or record['max_depth_metres']!=strength:raise ValueError('Invalid bounded authored depth')
  if name!='MenuHero' and Image.open(presentation).size!=Image.open(depth).size:raise ValueError('Mismatched presentation/depth dimensions')
 print('PASS: seven curated authored mesh RGB/depth pairs, source and geometry hashes')
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--generate',action='store_true');p.add_argument('--cache',type=Path,help='Deprecated: no model/cache required');a=p.parse_args();generate(a) if a.generate else verify()
