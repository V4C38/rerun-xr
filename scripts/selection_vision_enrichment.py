#!/usr/bin/env python3
"""Bounded, source-bound AIST visible-region candidates; no ML or metric claims.

Masks identify image appearance, not ground-truth material or robot identity.
All candidates require human review. Physical left/right arm association is not
inferred from image-left/image-right. No mask interpolation or source edits.
"""
import argparse, hashlib, io, json
from pathlib import Path

SOURCE_SHA='bb2c11da297fa705946ecb7a4377565285998ab7d291ead856cf72c3befa5985'
RRD_SHA='a7d51b27b1df4f22dcc22b48eced77fe852b32febbde914461476dafed959c85'
METHOD='aist-visible-appearance-regions/1'

def digest(p):
 with Path(p).open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def bytes_sha(b):return hashlib.sha256(b).hexdigest()
def dependencies():
 import numpy as np
 import scipy
 from scipy import ndimage
 from PIL import Image,ImageDraw
 import h5py
 return np,ndimage,Image,ImageDraw,h5py,scipy

def nominal_ns(frame,rate):
 from decimal import Decimal
 if frame<0 or rate<=0:raise ValueError('Invalid source clock')
 return str(int(Decimal(frame)*1_000_000_000/Decimal(str(rate))))

def jpeg_payload(padded):
 b=bytes(padded);end=b.rfind(b'\xff\xd9')
 if not b.startswith(b'\xff\xd8') or end<2 or any(b[end+2:]):raise ValueError('Expected JPEG followed only by zero padding')
 return b[:end+2]

def candidate_masks(rgb):
 np,nd,_,_,_,_=dependencies()
 a=np.asarray(rgb)
 if a.ndim!=3 or a.shape[2]!=3 or a.dtype!=np.uint8:raise ValueError('Expected uint8 RGB')
 h,w=a.shape[:2];lo=a.min(axis=2).astype('i2');hi=a.max(axis=2).astype('i2')
 gray=(hi-lo<58)&(lo>54)&(hi<215)
 gray[:int(.06*h)]=False;gray[int(.94*h):]=False
 gray=nd.binary_opening(gray,iterations=2);gray=nd.binary_closing(gray,iterations=2)
 labs,n=nd.label(gray);areas=np.bincount(labs.ravel());areas[0]=0
 # Prefer a large component containing a central pixel, otherwise largest.
 candidates=[]
 for i in range(1,n+1):
  yy,xx=np.where(labs==i)
  if len(xx)<250:continue
  dist=((xx.mean()/w-.5)**2+(yy.mean()/h-.5)**2)**.5
  candidates.append((len(xx)/(1+dist*4),i))
 cloth=labs==max(candidates)[1] if candidates else np.zeros((h,w),bool)
 dark=(hi<84);dark=nd.binary_opening(dark,iterations=1)
 center=np.array(nd.center_of_mass(cloth)) if cloth.any() else np.array([h/2,w/2])
 result={'towel_visible_gray_candidate':cloth}
 for side in ['image_left','image_right']:
  mask=dark.copy();mask[:,w//2:]=False if side=='image_left' else mask[:,w//2:]
  if side=='image_right':mask[:,:w//2]=False
  labs,n=nd.label(mask);best=None
  for i in range(1,n+1):
   yy,xx=np.where(labs==i)
   if len(xx)<80:continue
   edge=(xx.min()<4 or xx.max()>=w-4 or yy.min()<4 or yy.max()>=h-4)
   if not edge:continue
   distances=(yy-center[0])**2+(xx-center[1])**2
   score=float(np.percentile(distances,2))
   if best is None or score<best[0]:best=(score,labs==i)
  result[f'robot_dark_region_{side}_candidate']=best[1] if best else np.zeros((h,w),bool)
 return result

def geometry(mask):
 np,nd,_,_,_,_=dependencies();yy,xx=np.where(mask);h,w=mask.shape
 if not len(xx):return None
 return dict(bbox_xyxy_normalized=[float(xx.min()/w),float(yy.min()/h),float((xx.max()+1)/w),float((yy.max()+1)/h)],anchor_xy_normalized=[float((xx.mean()+.5)/w),float((yy.mean()+.5)/h)],pixels=int(len(xx)))

def enrich(source,rrd,output,step=50):
 np,nd,Image,Draw,h5py,scipy=dependencies();source=Path(source);rrd=Path(rrd);output=Path(output)
 if output.exists():raise ValueError('Immutable output already exists')
 if digest(source)!=SOURCE_SHA or digest(rrd)!=RRD_SHA:raise ValueError('Source binding differs from reviewed episode23/showcase')
 if not 1<=step<=250:raise ValueError('Sample step outside bounded1..250')
 output.mkdir(parents=True);rows=[];tiles=[]
 with h5py.File(source,'r') as f:
  rate=float(f.attrs['frame_rate']);ds=f['observations/images/cam_high'];n=len(ds)
  for frame in sorted(set(range(0,n,step))|{n-1}):
   padded=np.asarray(ds[frame],dtype='uint8').tobytes();jpeg=jpeg_payload(padded);im=Image.open(io.BytesIO(jpeg)).convert('RGB');a=np.asarray(im);masks=candidate_masks(a);overlay=a.copy();targets=[]
   colors=[(90,220,220),(185,140,250),(250,200,90)]
   for index,(name,mask) in enumerate(masks.items()):
    rel=f'frame-{frame:04d}-{name}.png';Image.fromarray(mask.astype('u1')*255).save(output/rel)
    g=geometry(mask)
    if g is None:continue
    overlay[mask]=(a[mask]*.65+np.array(colors[index])*.35).astype('u1')
    targets.append(dict(id=name,mask_path=rel,mask_sha256=digest(output/rel),geometry=g,review='pending_parent_review',grounding_kind='deterministic_image_appearance_candidate',semantic_class='towel' if index==0 else 'unverified_robot_tool_region',physical_arm_side=None))
   ov=Image.fromarray(overlay);draw=Draw.Draw(ov)
   for target in targets:
    x0,y0,x1,y1=target['geometry']['bbox_xyxy_normalized'];draw.rectangle((x0*im.width,y0*im.height,x1*im.width-1,y1*im.height-1),outline=colors[list(masks).index(target['id'])],width=2)
   rel=f'frame-{frame:04d}-overlay.jpg';ov.save(output/rel,quality=90)
   tile=ov.copy();tile.thumbnail((320,240));tiles.append((frame,tile))
   rows.append(dict(frame_index=str(frame),nominal_time_ns=nominal_ns(frame,rate),camera='cam_high',entity_path='/cameras/cam_high/rgb',image_size=list(im.size),original_padded_payload_sha256=bytes_sha(padded),jpeg_container_sha256=bytes_sha(jpeg),overlay=rel,targets=targets,validity=dict(kind='exact_sample_only',frame_index=str(frame),interpolation=False)))
  metadata=dict(frames=n,declared_frame_rate=rate)
 columns=3;tw,th=340,270;sheet=Image.new('RGB',(columns*tw,((len(tiles)+columns-1)//columns)*th),(16,20,30));draw=Draw.Draw(sheet)
 for j,(frame,im) in enumerate(tiles):
  x=(j%columns)*tw;y=(j//columns)*th;sheet.paste(im,(x+10,y+25));draw.text((x+10,y+5),f'frame{frame} / nominal{frame/rate:.2f}s / CANDIDATES',fill='white')
 sheet.save(output/'review-contact-sheet.jpg',quality=90)
 doc=dict(schema=1,format='rerun-xr-aist-visible-regions/1',method=METHOD,source_hdf5_sha256=SOURCE_SHA,showcase_rrd_sha256=RRD_SHA,source_episode='fold_big_towel/episode_23',camera='cam_high',clock=dict(original='frame_index',derived='nominal_time',formula='floor(frame_index*1e9/declared_file_frame_rate)',sensor_timestamps=False,**metadata),review='pending_parent_review',metric_geometry=False,portable_query_compatible=False,model_weights_used=False,dependencies=dict(numpy=np.__version__,scipy=scipy.__version__,h5py=h5py.__version__),notes=['Original padded image payload and trimmed JPEG hashes both retained; only trailing zero padding removed before JPEG decode.','Gray low-chroma and dark boundary-connected appearance regions are candidates, not exact semantic segmentation.','Image-left/right are image positions, not verified physical left/right arms.','Every validity is one sampled source frame; no continuous mask or identity tracking is claimed.','Default always-on targets must not be installed until parent review and runtime adapter qualification.'],bookmarks=[dict(frame_index=str(i),nominal_time_ns=nominal_ns(i,rate),description=text,grounding='manual_source_contact_sheet_observation',review='pending_parent_review') for i,text in [(0,'Crumpled gray textile visible'),(200,'Textile stretched across the view'),(400,'Broad rectangular textile on table'),(600,'Long folded textile visible'),(800,'Additional folding underway'),(999,'Compact folded textile on table')]],rows=rows)
 (output/'enrichment.json').write_text(json.dumps(doc,indent=2)+'\n');return dict(output=str(output),samples=len(rows),bytes=sum(p.stat().st_size for p in output.iterdir()),review=doc['review'])

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--source',type=Path,required=True);p.add_argument('--rrd',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--step',type=int,default=50);a=p.parse_args();print(json.dumps(enrich(a.source,a.rrd,a.output,a.step),indent=2))
if __name__=='__main__':main()
