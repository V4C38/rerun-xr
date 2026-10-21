#!/usr/bin/env python3
"""Independent original XML/PLY oracle; never reads converted server geometry."""
import argparse,hashlib,json,math,pathlib,struct,xml.etree.ElementTree as ET
NS={"c":"http://www.collada.org/2005/11/COLLADASchema"}
def f32(v):return struct.unpack("<f",struct.pack("<f",float(v)))[0]
def identity():return [[1.,0.,0.,0.],[0.,1.,0.,0.],[0.,0.,1.,0.],[0.,0.,0.,1.]]
def mul(a,b):return [[sum(a[i][k]*b[k][j]for k in range(4))for j in range(4)]for i in range(4)]
def point(m,p):return [sum(m[i][j]*p[j]for j in range(3))+m[i][3]for i in range(3)]
def affine(m):return [m[r][c]for c in range(3)for r in range(3)]+[m[r][3]for r in range(3)]
def translate(x,y,z):m=identity();m[0][3]=x;m[1][3]=y;m[2][3]=z;return m
def factor(v):
 out=[]
 for i,x in enumerate(v):
  x=max(0.,min(1.,x));x=(12.92*x if x<=.0031308 else 1.055*x**(1/2.4)-.055)if i<3 else x
  out.append(int(math.floor(x*255+.5)))
 return out

def dae(path):
 root=ET.parse(path).getroot();sources={};geometries={};meshes=[];effects={};materials={}
 for effect in root.findall(".//c:library_effects/c:effect",NS):
  c=effect.find(".//c:diffuse/c:color",NS)
  if c is None:c=effect.find(".//c:emission/c:color",NS)
  if c is not None:effects[effect.attrib["id"]]=factor([f32(x)for x in c.text.split()])
 for material in root.findall(".//c:library_materials/c:material",NS):materials[material.attrib["id"]]=effects.get(material.find("c:instance_effect",NS).attrib["url"].lstrip("#"),[255]*4)
 for geometry in root.findall(".//c:library_geometries/c:geometry",NS):
  mesh=geometry.find("c:mesh",NS);groups=[];vertices={}
  for s in mesh.findall("c:source",NS):
   data=[f32(x)for x in s.find("c:float_array",NS).text.split()];access=s.find("c:technique_common/c:accessor",NS);stride=int(access.attrib.get("stride","1"));sources[s.attrib["id"]]=[data[i:i+stride]for i in range(0,len(data),stride)]
  for v in mesh.findall("c:vertices",NS):vertices[v.attrib["id"]]={i.attrib["semantic"]:i.attrib["source"].lstrip("#")for i in v.findall("c:input",NS)}
  for t in mesh.findall("c:triangles",NS):
   inputs=[(i.attrib["semantic"],i.attrib["source"].lstrip("#"),int(i.attrib.get("offset","0")))for i in t.findall("c:input",NS)];stride=max(i[2]for i in inputs)+1;raw=[int(x)for x in t.find("c:p",NS).text.split()];pos=[];norm=[];uv=[]
   for k in range(0,len(raw),stride):
    row={}
    for semantic,source,offset in inputs:
     if semantic=="VERTEX":row["POSITION"]=sources[vertices[source]["POSITION"]][raw[k+offset]]
     else:row[semantic]=sources[source][raw[k+offset]]
    pos.append(row["POSITION"]);norm.append(row.get("NORMAL",[0.,0.,0.]));uv.append(row.get("TEXCOORD",[0.,0.]))
   assert len(pos)==int(t.attrib["count"])*3
   groups.append(len(meshes));meshes.append({"positions":pos,"normals":norm,"uv":uv,"colors":[[255]*4 for _ in pos],"indices":list(range(len(pos))),"factor":materials.get(t.attrib.get("material"),[255]*4)})
  geometries[geometry.attrib["id"]]=groups
 def basis(asset):
  axis=asset.find("c:up_axis",NS)if asset is not None else None;axis=axis.text if axis is not None else "Y_UP"
  return identity()if axis=="Z_UP"else [[1.,0.,0.,0.],[0.,0.,-1.,0.],[0.,1.,0.,0.],[0.,0.,0.,1.]]if axis=="Y_UP"else [[0.,-1.,0.,0.],[0.,0.,-1.,0.],[1.,0.,0.,0.],[0.,0.,0.,1.]]
 draws=[];default=basis(root.find("c:asset",NS))
 def gather(node,parent,parent_basis,b):
  local=identity()
  for tag in node:
   name=tag.tag.rsplit("}",1)[-1]
   if name in("translate","scale","matrix","rotate"):
    v=[f32(x)for x in tag.text.split()];m=identity()
    if name=="translate":m=translate(*v)
    elif name=="scale":m[0][0],m[1][1],m[2][2]=v
    elif name=="matrix":m=[v[i:i+4]for i in range(0,16,4)]
    else:
     x,y,z,angle=v;c=math.cos(math.radians(angle));s=math.sin(math.radians(angle));d=1-c
     m=[[c+x*x*d,x*y*d-z*s,x*z*d+y*s,0.],[y*x*d+z*s,c+y*y*d,y*z*d-x*s,0.],[z*x*d-y*s,z*y*d+x*s,c+z*z*d,0.],[0.,0.,0.,1.]]
    local=mul(local,m)
  inverse=[[parent_basis[j][i]for j in range(4)]for i in range(4)]
  world=mul(mul(mul(parent,inverse),b),local)
  for instance in node.findall("c:instance_geometry",NS):
   for index in geometries[instance.attrib["url"].lstrip("#")]:draws.append({"mesh":index,"node":world})
  for child in node.findall("c:node",NS):gather(child,world,b,basis(child.find("c:asset",NS))if child.find("c:asset",NS)is not None else b)
 for scene in root.findall(".//c:library_visual_scenes/c:visual_scene",NS):
  sb=basis(scene.find("c:asset",NS))if scene.find("c:asset",NS)is not None else default
  for node in scene.findall("c:node",NS):gather(node,identity(),identity(),basis(node.find("c:asset",NS))if node.find("c:asset",NS)is not None else sb)
 return {"meshes":meshes,"draws":draws}

def ply(path):
 lines=path.read_text().splitlines();end=lines.index("end_header");head=lines[:end];vcount=int(next(s.split()[2]for s in head if s.startswith("element vertex")));data=lines[end+1:];positions=[];colors=[];normals=[];indices=[]
 for line in data[:vcount]:
  row=line.split();positions.append([f32(v)for v in row[:3]]);normals.append([f32(v)for v in row[3:6]]);colors.append([int(v)for v in row[6:9]]+[255])
 for line in data[vcount:]:
  row=[int(v)for v in line.split()];face=row[1:row[0]+1]
  for i in range(1,len(face)-1):indices.extend([face[0],face[i],face[i+1]])
 return {"meshes":[{"positions":positions,"colors":colors,"normals":normals,"uv":[],"indices":indices,"factor":[255]*4}],"draws":[{"mesh":0,"node":identity()}]}

def main():
 p=argparse.ArgumentParser();p.add_argument("output",type=pathlib.Path);p.add_argument("--fixtures",type=pathlib.Path,default=pathlib.Path(__file__).resolve().parents[1]/"tests/fixtures/assets");a=p.parse_args();sources={"/assets/box":dae(a.fixtures/"box.dae"),"/assets/groups":dae(a.fixtures/"multi_triangle_groups.dae"),"/assets/ply":ply(a.fixtures/"upstream_colors_faces.ply")};frames=[]
 for frame in range(5):
  entities=[]
  if frame!=2:
   for path,model in sources.items():
    w=translate(-1.5,0.,-2.)if path.endswith("box")else translate(1.5,-.5,0.)if path.endswith("ply")else identity()
    if path.endswith("box")and frame>0:w[0][0]=-1.;w[0][1]=.25
    poses=[identity()]
    if path.endswith("groups")and frame!=4:
     pose=translate(0.,1.5,0.);pose[0][1]=f32(.3);poses.append(pose)
    triangles=[];allpoints=[]
    for draw in model["draws"]:
     mesh=model["meshes"][draw["mesh"]]
     for index,pose in enumerate(poses):
      m=mul(mul(w,pose),draw["node"]);pos=[point(m,v)for v in mesh["positions"]];allpoints.extend(pos)
      for i in range(0,len(mesh["indices"]),3):triangles.append({"points":[pos[k]for k in mesh["indices"][i:i+3]],"mesh":draw["mesh"],"pose":index,"factor":mesh["factor"]})
    entities.append({"path":path,"root":affine(w),"poses":[affine(x)for x in poses],"triangles":triangles,"bounds_min":[min(p[i]for p in allpoints)for i in range(3)],"bounds_max":[max(p[i]for p in allpoints)for i in range(3)]})
  frames.append({"frame":frame,"t":1800000000000000001+frame*1000000000,"entities":entities})
 result={"oracle":"Original XML/ASCII source, independent Python matrix/material/fan reconstruction; no server geometry used","source_revision":"da3164fcb09437b5b32375460a8626cd3f960ddd","source_files":{p.name:hashlib.sha256(p.read_bytes()).hexdigest()for p in a.fixtures.iterdir()if p.suffix in(".dae",".ply")},"sources":sources,"frames":frames,"derived_replay_clocks_placements":True,"physical_recording":False};a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,separators=(",",":"))+"\n");print(a.output)
if __name__=="__main__":main()
