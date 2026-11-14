#!/usr/bin/env python3
"""Bake the pinned official Unitree Go2 URDF/DAE visuals into one bounded mesh.
Requires NumPy. Source inputs remain in the external dataset cache.
"""
import argparse,hashlib,json,math,struct
from pathlib import Path
from urllib.request import urlopen
import xml.etree.ElementTree as ET
import numpy as np
REV='41dec58c7a3ccb3050243ef16ac2ca74b2b0f9ca'
BASE=f'https://raw.githubusercontent.com/unitreerobotics/unitree_ros/{REV}/'
NS={'c':'http://www.collada.org/2005/11/COLLADASchema'}
def pose(node):
    result=np.eye(4)
    if node is None:return result
    x,y,z=map(float,node.get('xyz','0 0 0').split());r,p,yaw=map(float,node.get('rpy','0 0 0').split())
    cr,sr,cp,sp,cy,sy=math.cos(r),math.sin(r),math.cos(p),math.sin(p),math.cos(yaw),math.sin(yaw)
    result[:3,:3]=[[cy*cp,cy*sp*sr-sy*cr,cy*sp*cr+sy*sr],[sy*cp,sy*sp*sr+cy*cr,sy*sp*cr-cy*sr],[-sp,cp*sr,cp*cr]];result[:3,3]=[x,y,z];return result

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--cache',type=Path,required=True);parser.add_argument('--outline-only',action='store_true');a=parser.parse_args();a.cache.mkdir(parents=True,exist_ok=True)
    provenance={}
    def source(path):
        f=a.cache/Path(path).name
        if not f.exists():f.write_bytes(urlopen(BASE+path).read())
        data=f.read_bytes();provenance[path]=hashlib.sha256(data).hexdigest();return data
    urdf=ET.fromstring(source('robots/go2_description/urdf/go2_description.urdf'));license=source('LICENSE')
    transforms={'base':np.eye(4)}
    joints=list(urdf.findall('joint'))
    while joints:
        progressed=False
        for j in joints[:]:
            parent=j.find('parent').get('link')
            if parent not in transforms:continue
            matrix=pose(j.find('origin'));name=j.get('name');angle=.8 if name.endswith('thigh_joint') else -1.5 if name.endswith('calf_joint') else 0
            axis=j.find('axis');v=np.array(list(map(float,axis.get('xyz').split()))) if axis is not None else np.array([0,0,1]);v=v/max(1e-9,np.linalg.norm(v));cross=np.array([[0,-v[2],v[1]],[v[2],0,-v[0]],[-v[1],v[0],0]]);matrix[:3,:3]=matrix[:3,:3]@(np.eye(3)+math.sin(angle)*cross+(1-math.cos(angle))*(cross@cross));transforms[j.find('child').get('link')]=transforms[parent]@matrix;joints.remove(j);progressed=True
        if not progressed:raise ValueError('Disconnected URDF')
    cache={};triangles=[];colors=[]
    for link in urdf.findall('link'):
        if a.outline_only and link.get('name')!='base':continue
        for visual in link.findall('visual'):
            mesh=visual.find('geometry/mesh')
            if mesh is None:continue
            filename=mesh.get('filename').replace('package://go2_description/','robots/go2_description/')
            if filename not in cache:
                doc=ET.fromstring(source(filename));effects={}
                for effect in doc.findall('c:library_effects/c:effect',NS):
                    color=effect.find('.//c:diffuse/c:color',NS);effects[effect.get('id')]=list(map(float,color.text.split())) if color is not None else [.4,.4,.4,1]
                materials={m.get('id'):effects[m.find('c:instance_effect',NS).get('url')[1:]] for m in doc.findall('c:library_materials/c:material',NS)};pieces=[]
                for node in doc.findall('c:library_visual_scenes/c:visual_scene//c:node',NS):
                    mat=node.find('c:matrix',NS);local=np.fromstring(mat.text,sep=' ').reshape(4,4) if mat is not None else np.eye(4)
                    for instance in node.findall('c:instance_geometry',NS):
                        geometry=doc.find("c:library_geometries/c:geometry[@id='"+instance.get('url')[1:]+"']/c:mesh",NS);sources={v.get('id'):np.fromstring(v.find('c:float_array',NS).text,sep=' ').reshape(-1,int(v.find('c:technique_common/c:accessor',NS).get('stride','3'))) for v in geometry.findall('c:source',NS)}
                        vertex={v.get('id'):v.find("c:input[@semantic='POSITION']",NS).get('source')[1:] for v in geometry.findall('c:vertices',NS)}
                        for primitive in geometry.findall('c:triangles',NS):
                            inputs=primitive.findall('c:input',NS);stride=max(int(i.get('offset')) for i in inputs)+1;position=next(i for i in inputs if i.get('semantic')=='VERTEX');ids=np.fromstring(primitive.find('c:p',NS).text,sep=' ',dtype=int).reshape(-1,stride)[:,int(position.get('offset'))];v=sources[vertex[position.get('source')[1:]]][ids,:3];v=v@local[:3,:3].T+local[:3,3];pieces.append((v.reshape(-1,3,3),materials.get(primitive.get('material'),[.4,.4,.4,1])))
                cache[filename]=pieces
            transform=transforms[link.get('name')]@pose(visual.find('origin'))
            for tri,color in cache[filename]:
                v=tri.reshape(-1,3)@transform[:3,:3].T+transform[:3,3]
                # Cluster vertices at 3 mm, retaining connected triangles and materials.
                cells=np.round(v/.003).astype(np.int32);_,inverse=np.unique(cells,axis=0,return_inverse=True);counts=np.bincount(inverse);merged=np.column_stack([np.bincount(inverse,weights=v[:,i])/counts for i in range(3)]);idx=inverse.reshape(-1,3);idx=idx[(idx[:,0]!=idx[:,1])&(idx[:,1]!=idx[:,2])&(idx[:,0]!=idx[:,2])];tri=merged[idx];normal=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]);normal/=np.maximum(np.linalg.norm(normal,axis=1)[:,None],1e-9);shade=.4+.6*np.maximum(0,normal@np.array([-.3,-.4,.866]));rgb=np.maximum(.1,np.sqrt(np.array(color[:3])))*shade[:,None];triangles.append(tri);colors.append(np.repeat(np.column_stack([rgb,np.ones(len(tri))]),3,axis=0))
    tri=np.vstack(triangles);v=tri.reshape(-1,3);v=v[:,[1,2,0]];v[:,0]*=-1;floor=0 if a.outline_only else v[:,1].min();v[:,1]-=floor;c=(np.clip(np.vstack(colors),0,1)*255).astype('u1');indices=np.arange(len(v),dtype='<u4');indices=indices.reshape(-1,3)[:,[0,2,1]].reshape(-1) if a.outline_only else indices;assert len(v)<600000
    out=Path('clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');data=struct.pack('<IIII',0x31525854,1,len(v),len(indices))+v.astype('<f4').tobytes()+c.tobytes()+indices.tobytes();name='Go2Torso' if a.outline_only else 'Go2Robot';(out/(name+'.bytes')).write_bytes(data);(out/(name+'-LICENSE.txt')).write_bytes(license)
    # Sensor positions in original base coordinates; camera and LiDAR are on the front head assembly.
    sensors={'LiDAR':[0,float(transforms['Head_lower'][2,3]-floor),float(transforms['Head_lower'][0,3])],'Camera':[float(-transforms['front_camera'][1,3]),float(transforms['front_camera'][2,3]-floor),float(transforms['front_camera'][0,3])]}
    (out/(name+'-provenance.json')).write_text(json.dumps({'repository':'https://github.com/unitreerobotics/unitree_ros','revision':REV,'source_sha256':provenance,'vertices':len(v),'triangles':len(indices)//3,'units':'metres','presentation':'URDF base link torso and integrated head; base origin preserved; RDF Unity axes' if a.outline_only else 'URDF standing pose; 3mm vertex clustering; baked diffuse material/light','sensor_positions':sensors,'output_sha256':hashlib.sha256(data).hexdigest()},indent=2)+'\n');print(len(v),'vertices',len(data),'bytes',v.min(0),v.max(0))
if __name__=='__main__':main()
