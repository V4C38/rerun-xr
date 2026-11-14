#!/usr/bin/env python3
"""Bake original educational hardware illustrations; no recorded calibration claims."""
import argparse,hashlib,json,math,struct
from pathlib import Path

class Model:
 def __init__(self):self.vertices=[];self.colors=[]
 def tri(self,a,b,c,color):self.vertices.extend((a,b,c));self.colors.extend((color,)*3)
 def box(self,center,size,color):
  p=[tuple(center[j]+size[j]*(1 if i&(1<<j) else -1)/2 for j in range(3)) for i in range(8)]
  for a,b,c,d in [(0,4,6,2),(1,3,7,5),(0,1,5,4),(2,6,7,3),(0,2,3,1),(4,5,7,6)]:self.tri(p[a],p[b],p[c],color);self.tri(p[a],p[c],p[d],color)
 def rod(self,a,b,r,color,n=20):
  axis=[b[j]-a[j] for j in range(3)];length=math.sqrt(sum(v*v for v in axis));axis=[v/length for v in axis];seed=[0,1,0] if abs(axis[1])<.9 else [1,0,0]
  cross=lambda u,v:[u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]]
  u=cross(axis,seed);s=math.sqrt(sum(v*v for v in u));u=[v/s for v in u];v=cross(axis,u)
  ring=lambda origin,i:tuple(origin[j]+r*(u[j]*math.cos(i*2*math.pi/n)+v[j]*math.sin(i*2*math.pi/n)) for j in range(3))
  for i in range(n):
   p,q,x,y=ring(a,i),ring(a,i+1),ring(b,i),ring(b,i+1)
   self.tri(p,q,y,color);self.tri(p,y,x,color);self.tri(tuple(a),q,p,color);self.tri(tuple(b),x,y,color)
 def save(self,path,features):
  data=struct.pack('<4I',0x31525854,1,len(self.vertices),len(self.vertices))+b''.join(struct.pack('<3f',*p) for p in self.vertices)+b''.join(bytes(c) for c in self.colors)+struct.pack('<'+'I'*len(self.vertices),*range(len(self.vertices)))
  path.write_bytes(data);path.with_name(path.stem+'-provenance.json').write_text(json.dumps(dict(source='Original authored geometry; scripts/prepare-six-intro-models.py',license='MIT; project-authored illustration',presentation='Educational hardware illustration; dimensions and sensor placements are authored, not recording calibration or verified hardware identity',vertices=len(self.vertices),features=features,output_sha256=hashlib.sha256(data).hexdigest()),indent=2)+'\n')

GREY=(154,166,180,255);DARK=(43,54,70,255);BLUE=(72,159,205,255);GLASS=(27,75,101,255);SKIN=(203,166,137,255);CLOTH=(181,190,201,255)
def camera(m,p,w=.045):
 m.box(p,(w,w*.7,w*.55),DARK);m.rod((p[0],p[1],p[2]-.012),(p[0],p[1],p[2]-.027),w*.22,GLASS)
def models():
 m=Model();m.box((0,.08,0),(.57,.035,.30),GREY);m.box((0,.103,-.035),(.19,.008,.13),CLOTH)
 for side in [-1,1]:
  base=(side*.22,.13,.055);elbow=(side*.17,.31,.04);wrist=(side*.085,.22,-.06)
  m.box((side*.22,.105,.055),(.075,.025,.075),DARK);m.rod(base,elbow,.024,GREY);m.rod(elbow,wrist,.021,GREY)
  for p in [base,elbow,wrist]:m.rod((p[0]-.027,p[1],p[2]),(p[0]+.027,p[1],p[2]),.027,DARK)
  for d in [-1,1]:m.box((wrist[0]+d*.018,.19,-.06),(.009,.055,.022),DARK)
  camera(m,(side*.085,.25,-.086),.028)
 m.rod((0,.1,.12),(0,.45,.12),.012,DARK);m.rod((0,.45,.12),(0,.45,-.015),.012,DARK);camera(m,(0,.44,-.015))
 yield 'BimanualRig',m,dict(grippers=[-.085,.19,-.06],wrist_cameras=[.085,.25,-.086])
 m=Model();m.box((0,.10,0),(.26,.12,.49),GREY);m.box((0,.205,.025),(.215,.115,.25),GLASS);m.box((0,.267,.025),(.23,.015,.27),DARK)
 for x in [-.14,.14]:
  for z in [-.155,.155]:m.rod((x-.018,.065,z),(x+.018,.065,z),.06,DARK)
 for x in [-.08,.08]:m.box((x,.10,-.25),(.045,.025,.007),(237,225,170,255))
 m.rod((0,.28,0),(0,.33,0),.035,DARK);m.rod((0,.32,0),(0,.355,0),.043,BLUE)
 for x in [-.10,0,.10]:camera(m,(x,.285,-.12),.028)
 yield 'SensorVehicle',m,dict(lidar=[0,.34,0],cameras=[0,.285,-.12])
 m=Model();m.box((0,.065,0),(.56,.025,.34),GREY);m.box((0,.105,-.03),(.075,.055,.065),BLUE)
 for side in [-1,1]:
  m.rod((side*.25,.12,-.11),(side*.125,.145,-.035),.025,SKIN);m.box((side*.10,.145,-.02),(.065,.024,.065),SKIN)
  for i in range(4):
   x=side*(.075+i*.015);m.rod((x,.145,-.015),(x,.132,.045),.006,SKIN)
  m.rod((side*.125,.142,-.025),(side*.065,.13,-.06),.008,SKIN)
 for side in [-1,1]:
  m.rod((side*.25,.08,.115),(side*.25,.37,.115),.01,DARK);camera(m,(side*.25,.37,.115))
 m.rod((-.25,.37,.115),(.25,.37,.115),.01,DARK);camera(m,(0,.37,.115))
 yield 'HandCaptureRig',m,dict(rgbd_cameras=[.25,.37,.115],hands=[-.10,.145,-.02])
 m=Model();m.box((0,.17,0),(.25,.16,.065),GREY);m.box((.085,.25,0),(.055,.035,.065),DARK);m.rod((0,.17,-.04),(0,.17,-.10),.055,DARK);m.rod((0,.17,-.10),(0,.17,-.105),.044,GLASS)
 m.box((0,.17,.04),(.17,.11,.015),DARK)
 for end in [(-.12,.05,.09),(.12,.05,.09),(0,.05,-.12)]:m.rod((0,.09,.015),end,.008,DARK)
 for end in [(-.17,.08,-.25),(.17,.08,-.25),(-.17,.26,-.25),(.17,.26,-.25)]:m.rod((0,.17,-.105),end,.0018,BLUE)
 yield 'ReconstructionCamera',m,dict(camera=[0,.17,-.105],pose=[0,.09,.015])
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--output',type=Path,default=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');a=p.parse_args();a.output.mkdir(parents=True,exist_ok=True)
 import uuid
 for name,m,features in models():
  path=a.output/(name+'.bytes');m.save(path,features)
  for f in [path,path.with_name(path.stem+'-provenance.json')]:
   meta=Path(str(f)+'.meta')
   if not meta.exists():meta.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:original-intro:'+f.name).hex+'\n')
  print(name,len(m.vertices),'vertices')
if __name__=='__main__':main()
