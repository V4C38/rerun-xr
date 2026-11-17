#!/usr/bin/env python3
"""Create source/package-bound presentation intervals; never modify recording samples."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path
import struct
import math
import sys
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import VerifiedPackage, index, canonical

ROOT=Path(__file__).resolve().parents[1]

def unpack(fmt,data,offset=0): return struct.unpack_from('<'+fmt,data,offset)
def pose(p,q=(0,0,0,1),s=(1,1,1)): return list(p)+list(q)+list(s)
def rotate(q,p):
    x,y,z,w=q; a,b,c=p
    u=(y*c-z*b,z*a-x*c,x*b-y*a)
    v=(y*u[2]-z*u[1],z*u[0]-x*u[2],x*u[1]-y*u[0])
    return [p[i]+2*(w*u[i]+v[i]) for i in range(3)]
def local(trs,p):
    r=rotate([-v for v in trs[3:6]]+[trs[6]],[p[i]-trs[i] for i in range(3)])
    return [r[i]/trs[7+i] for i in range(3)]

def affine_pose(a):
    # Column-major affine, rigid object pose (source recipe does not scale objects).
    m=[[a[c*3+r] for c in range(3)] for r in range(3)];tr=sum(m[i][i] for i in range(3))
    if tr>0:
        d=math.sqrt(tr+1)*2;q=[(m[2][1]-m[1][2])/d,(m[0][2]-m[2][0])/d,(m[1][0]-m[0][1])/d,d/4]
    else:
        i=max(range(3),key=lambda j:m[j][j]);j=(i+1)%3;k=(i+2)%3;d=math.sqrt(1+m[i][i]-m[j][j]-m[k][k])*2;q=[0,0,0,(m[k][j]-m[j][k])/d];q[i]=d/4;q[j]=(m[j][i]+m[i][j])/d;q[k]=(m[k][i]+m[i][k])/d
    return pose(a[9:12],q)

def states(package):
    directory=package.timelines[0]['directory'];records=[]
    for key,kind in [('checkpoints',3),('transitions',2)]:
        for page in directory[key]:
            data=index(package.read(page['file_id']),kind,32)
            for off in range(0,len(data),32):records.append((key,unpack('qQIIQ',data,off)))
    entities={}
    for key,(t,ordinal,fid,size,offset) in sorted(records,key=lambda r:r[1][0]):
        value=json.loads(package.read(fid,offset,size))
        if key=='checkpoints': entities={(e['view_id'],e['entity_idx']):e for e in value['scene']['entities']}
        else:
            for e in value['remove_keys']:entities.pop((e['view_id'],e['entity_idx']),None)
            for e in value['replace_entities']:entities[(e['view_id'],e['entity_idx'])]=e
        yield t,list(entities.values())

def assets(package):
    result={}
    for page in package.json_path('blobs/directory.json')['pages']:
        data=index(package.read(page['file_id']),1,64)
        for off in range(0,len(data),64):
            ident,fid,size,offset=unpack('QIIQ',data,off);result[ident]=(fid,offset,size)
    def read(ident):
        fid,offset,size=result[ident];data=package.read(fid,offset,size)
        if unpack('Q',data,8)[0]!=ident: raise ValueError('Blob identity differs')
        return data
    return read

def geometry(data):
    kind=data[:4]
    if kind==b'PNTS':
        lo=unpack('3f',data,24);scale=unpack('3f',data,48);n=unpack('I',data,60)[0]
        return [pose([lo[a]+unpack('3H',data,72+i*8)[a]*scale[a] for a in range(3)]) for i in range(n)]
    if kind==b'LINE':
        strips,n=unpack('II',data,24);offset=44+strips*4
        return [pose(unpack('3f',data,offset+i*12)) for i in range(n)]
    if kind==b'INST':
        n=unpack('I',data,28)[0];stride=48 if data[25]==2 else 44
        return [list(unpack('10f',data,32+i*stride)) for i in range(n)]
    raise ValueError('Unqualified geometry')

def box_sources(path):
    value=json.loads(path.read_bytes());rows={}
    for item in value['inspect'].values():
        evidence=item.get('evidence',{})
        if evidence.get('kind')!='publisher_track_annotations':continue
        for row in evidence['properties']['observations']:
            w,l,h=row['size_width_length_height'];q=row['rotation_wxyz']
            rows.setdefault(int(row['time']),{})[row['source_instance_token']]=pose(row['translation'],q[1:]+q[:1],(l,w,h))
    return value['binding'],rows

HAND_CHAINS=((0,1,2,3,4),(0,5,6,7,8),(0,9,10,11,12),(0,13,14,15,16),(0,17,18,19,20))
def hand_slots(points,bones):
    """Recover semantic joint IDs after the point tile's spatial permutation."""
    if len(points)!=21 or len(bones)!=40:return None
    joints={};cursor=0
    for chain in HAND_CHAINS:
        for a,b in zip(chain,chain[1:]):
            for joint in (a,b):
                xyz=bones[cursor][:3];cursor+=1
                if joint in joints and joints[joint]!=xyz:return None
                joints[joint]=xyz
    slots=[]
    for point in points:
        matches=[joint for joint,xyz in joints.items() if max(abs(point[a]-xyz[a]) for a in range(3))<.00005]
        if len(matches)!=1:return None
        slots.append(matches[0])
    return slots if len(set(slots))==21 else None

def joint_pairs(current,following,first,last):
    if first is None or last is None:return None
    a=dict(zip(first,current));b=dict(zip(last,following))
    if set(a)!=set(range(21)) or set(b)!=set(a):return None
    return [a[i]+b[i] for i in range(21)],[[i,0,0,0] for i in first]

def build(package,ident,portable):
    read=assets(package);samples={};boxes={};binding=None;slots={}
    if ident=='nuscenes': binding,boxes=box_sources(portable)
    active=set()
    for t,entities in states(package):
        present=set()
        for parent in entities:
            for e in [parent]+[dict(a,view_id=parent['view_id'],entity_idx=parent['entity_idx']) for a in parent.get('attachments',[])]:
                path=e['params'].get('entity_path','');kind=e['kind']
                allowed=(ident=='hocap' and '/world/workbench/annotations/' in path and kind in ('points','lines','instances')) or (ident=='nuscenes' and path=='/world/boxes' and kind in ('lines','instances'))
                if not allowed:continue
                key=(e['view_id'],e['entity_idx'],kind);present.add(key)
                placement=ident=='hocap' and '/objects/' in path
                affine=e['params'].get('root_from_geometry',[1,0,0,0,1,0,0,0,1,0,0,0])
                signature=(tuple(e['blob_ids']),tuple(affine)) if placement else (tuple(e['blob_ids']),None)
                rows=samples.setdefault(key,[])
                if not rows or rows[-1][1]!=signature:
                    decoded=[affine_pose(affine)] if placement else [geometry(read(b)) for b in e['blob_ids']]
                    rows.append((t,signature,decoded))
                    if ident=='hocap' and kind=='points' and '/hands/' in path:
                        sibling=next((candidate for candidate in entities if candidate['params'].get('entity_path')==path.rsplit('/',1)[0]+'/bones'),None)
                        mapping=None
                        if sibling is not None and len(sibling['blob_ids'])==1 and len(decoded)==1:
                            raw=read(sibling['blob_ids'][0])
                            if unpack('II',raw,24)==(20,40) and unpack('21I',raw,40)==tuple(range(0,41,2)):
                                mapping=hand_slots(decoded[0],geometry(raw))
                        slots[(key,t)]=mapping
        for key in active-present:samples[key].append((t,((),None),[]))
        active=present
    output=[]
    for key,rows in samples.items():
        for (start,signature,current),(end,_,following) in zip(rows,rows[1:]):
            blobs,affine=signature
            if not blobs or not following:continue
            if end-start>(6 if ident=='hocap' else 1000000000):continue
            for bi,blob in enumerate(blobs):
                values=current[bi] if affine is None else current
                entry=dict(view=key[0],entity=key[1],kind=key[2],blob=str(blob),start=str(start),end=str(end),poses=[],vertices=[])
                if affine is not None:
                    entry['placement']=True;entry['poses']=[current[0]+following[0]];entry['vertices']=[[0,0,0,0]]
                elif ident=='hocap':
                    if bi>=len(following) or len(values)!=len(following[bi]):continue
                    if key[2]=='points' and len(values)!=21:continue
                    if key[2]=='lines' and len(values)!=40:continue
                    # Only explicitly qualified named-joint, bone and named-object streams.
                    if key[2]=='points':
                        pair=joint_pairs(values,following[bi],slots.get((key,start)),slots.get((key,end)))
                        if pair is None:continue
                        entry['poses'],entry['vertices']=pair
                    else:
                        entry['poses']=[a+b for a,b in zip(values,following[bi])]
                        entry['vertices']=[[i,0,0,0] for i in range(len(values))]
                else:
                    # Match each rendered box to source geometry, then use publisher identity.
                    source=boxes.get(start);target=boxes.get(end)
                    if not source or not target:continue
                    if binding['source_sha256']!=package.manifest['source_sha256'] or binding['replay_manifest_sha256']!=package.identity:raise ValueError('Box evidence binding differs')
                    pairs={};mapping=[]
                    for value in values:
                        matches=[]
                        for token,a in source.items():
                            xyz=local(a,value[:3])
                            if key[2]=='instances':valid=max(abs(value[i]-a[i]) for i in range(3))<.0002
                            else:valid=all(abs(abs(x)-.5)<.0005 for x in xyz)
                            if valid:matches.append((token,xyz))
                        if len(matches)!=1:raise ValueError('Ambiguous or unverified rendered box/source correspondence')
                        token,xyz=matches[0];a=source[token];b=target.get(token,a)
                        if token not in pairs:pairs[token]=len(entry['poses']);entry['poses'].append(a+b)
                        mapping.append([pairs[token]]+xyz)
                    entry['vertices']=mapping
                output.append(entry)
    return dict(format='rerun-xr-motion/1',binding=dict(source_sha256=package.manifest['source_sha256'],replay_manifest_sha256=package.identity,store_id=package.manifest['store_id']),timeline=package.timelines[0]['name'],intervals=output)

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--packages',type=Path,required=True);parser.add_argument('--portable',type=Path,required=True);args=parser.parse_args()
    resources=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples';catalogue=resources/'index.json';catalog=json.loads(catalogue.read_bytes())
    for ident in ('hocap','nuscenes'):
        package=VerifiedPackage(args.packages/ident);row=next(r for r in catalog['recordings'] if r['id']==ident)
        if row['manifest_sha256']!=package.identity:raise ValueError('Catalogue/package mismatch')
        portable=args.portable/(ident+'.json')
        if ident=='nuscenes' and hashlib.sha256(portable.read_bytes()).hexdigest()!=row['portable_sha256']:raise ValueError('Publisher identity companion hash differs')
        doc=build(package,ident,portable);raw=canonical(doc)
        if len(raw)>32*1024**2:raise ValueError('Motion companion exceeds bound')
        data=gzip.compress(raw,mtime=0);name=ident+'-motion';path=resources/(name+'.bytes');path.write_bytes(data)
        import uuid
        Path(str(path)+'.meta').write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:motion:'+ident).hex+'\n')
        row['motion_resource']='RerunXR/Examples/'+name;row['motion_sha256']=hashlib.sha256(data).hexdigest()
        print(ident,'intervals',len(doc['intervals']),'json bytes',len(raw),'compressed',len(data))
    encoded=json.dumps(catalog,ensure_ascii=False,indent=2)+'\n'
    catalogue.write_text(encoded)
    (ROOT/'clients/unity/Assets/StreamingAssets/RerunXRExamples/index.json').write_text(encoded)
if __name__=='__main__':main()
