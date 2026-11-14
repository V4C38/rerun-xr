"""Official UR5e and Robotiq visual meshes in an explicitly illustrative pose."""
import hashlib,json,math,xml.etree.ElementTree as ET
from pathlib import Path

POSE=[0,-1.2,1.6,-1.97,-1.57,0]
UR_PINS='48d42fe5d15071c40b94525254adea658387d6f70ffd1d5091ce9f3daf0363f8'
GRIPPER_PINS='e6a3a2c2e6253fc2c8f87371474ca0b818b9da8145433897c7cd547c7d39cc08'

def build(cache,model_type,normal_function):
 import numpy as np,trimesh,yaml
 def checked_tree(root,sha):
  raw=(root/'source-pins.json').read_bytes()
  if hashlib.sha256(raw).hexdigest()!=sha:raise ValueError('Source index changed')
  doc=json.loads(raw)
  for record in doc['files']:
   if hashlib.sha256((root/record['path']).read_bytes()).hexdigest()!=record['sha256']:raise ValueError('Robot visual source changed: '+record['path'])
  return doc
 ur=cache/'ur5e-official';gripper=cache/'robotiq-2f85';urp=checked_tree(ur,UR_PINS);gp=checked_tree(gripper,GRIPPER_PINS)
 class Loader(yaml.SafeLoader):pass
 Loader.add_constructor('!degrees',lambda loader,node:math.radians(float(loader.construct_scalar(node))))
 kin=yaml.load((ur/'config/ur5e/default_kinematics.yaml').read_text(),Loader=Loader)['kinematics'];visual=yaml.load((ur/'config/ur5e/visual_parameters.yaml').read_text(),Loader=Loader)['mesh_files']
 def pose(xyz=(0,0,0),rpy=(0,0,0)):
  matrix=trimesh.transformations.euler_matrix(*rpy,axes='sxyz');matrix[:3,3]=xyz;return matrix
 def config_pose(config):return pose([config.get(k,0) for k in ('x','y','z')],[config.get(k,0) for k in ('roll','pitch','yaw')])
 vertices=[];normals=[];colors=[];faces=[];count=0
 def add(mesh,transform,color):
  nonlocal count
  # Source normals retain rounded manufactured surfaces and intentional creases.
  v=trimesh.transform_points(mesh.vertices,transform);n=np.asarray(mesh.vertex_normals)@np.linalg.inv(transform[:3,:3]);f=np.asarray(mesh.faces)
  n/=np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-15)
  if np.linalg.det(transform[:3,:3])<0:f=f[:,::-1]
  vertices.append(v);normals.append(n);colors.append(np.tile(color,(len(v),1)));faces.append(f+count);count+=len(v)
 frames={'base':pose(rpy=(0,0,math.pi))};chain=['shoulder','upper_arm','forearm','wrist_1','wrist_2','wrist_3'];current=frames['base']
 for link,q in zip(chain,POSE):current=current@config_pose(kin[link])@pose(rpy=(0,0,q));frames[link]=current
 for link in ['base']+chain:
  params=visual[link];scene=trimesh.load(ur/params['visual']['mesh']['path'],process=False);transform=frames[link]@config_pose(params['mesh_offset'])
  for node in sorted(scene.graph.nodes_geometry):
   node_transform,key=scene.graph[node];g=scene.geometry[key];material=g.visual.material;factor=getattr(material,'baseColorFactor',None)
   color=np.array(factor if factor is not None else [176,185,192,255],dtype=np.uint8)
   # Author a restrained UR-style silver/blue palette using publisher material groups.
   if color[:3].max()-color[:3].min()<18:
    value=int(color[:3].mean());color=np.array([173,185,197,255] if value>40 else [54,65,77,255])
   add(g,transform@node_transform,color)
 # Official flange/tool0 orientation; attachment is illustrative, not a measured
 # camera/robot extrinsic or a claim to match the recorded robot's calibration.
 tool=frames['wrist_3']@pose(rpy=(0,-math.pi/2,-math.pi/2))@pose(rpy=(math.pi/2,0,math.pi/2))
 tree=ET.parse(gripper/'2f85.xml').getroot();materials={m.get('name'):np.round(np.fromstring(m.get('rgba'),sep=' ')*255).astype(np.uint8) for m in tree.findall('asset/material')}
 assets={Path(m.get('file')).stem:gripper/'assets'/m.get('file') for m in tree.findall('asset/mesh')}
 def body(element,parent):
  transform=parent@pose(np.fromstring(element.get('pos','0 0 0'),sep=' '))
  if element.get('quat'):transform=transform@trimesh.transformations.quaternion_matrix(np.fromstring(element.get('quat'),sep=' '))
  # Published q=0 pose: mechanism fully open. All mesh-only visual geoms, no
  # collision boxes, synthetic fingers, actuators or simulation artefacts.
  for geom in element.findall('geom'):
   if geom.get('class')!='visual' or geom.get('mesh') not in assets:continue
   mesh=trimesh.load(assets[geom.get('mesh')],process=True);mesh.vertex_normals=normal_function(mesh.vertices,mesh.faces);local=pose(np.fromstring(geom.get('pos','0 0 0'),sep=' '));local[:3,:3]*=.001
   add(mesh,transform@local,materials.get(geom.get('material'),np.array([150,160,171,255])))
  for child in element.findall('body'):body(child,transform)
 for root in tree.findall('worldbody/body'):body(root,tool)
 v=np.concatenate(vertices);n=np.concatenate(normals);c=np.concatenate(colors);f=np.concatenate(faces)
 # ROS Z-up to Unity Y-up, retaining handedness; same rigid transform for labels.
 conversion=np.array([[1,0,0],[0,0,1],[0,-1,0]],dtype=float);v=v@conversion.T;n=n@conversion.T
 center=np.array([(v[:,0].min()+v[:,0].max())/2,v[:,1].min(),(v[:,2].min()+v[:,2].max())/2]);scale=.62/max(np.ptp(v,axis=0));v=(v-center)*scale;v[:,1]+=.015
 def anchor(point):
  point=(point@conversion.T-center)*scale;point[1]+=.015;return point.tolist()
 features={'robot_arm':anchor((frames['upper_arm'][:3,3]+frames['forearm'][:3,3])/2),'gripper':anchor(trimesh.transform_points([[0,0,.12]],tool)[0])}
 provenance=dict(source='Official Universal Robots UR5e visual meshes and Robotiq 2F-85 visual meshes from MuJoCo Menagerie',creator='Universal Robots/ROS-Industrial; Robotiq/ROS-Industrial and MuJoCo Menagerie contributors',source_url=urp['source'],source_revision=urp['revision'],source_sha256=hashlib.sha256((UR_PINS+GRIPPER_PINS).encode()).hexdigest(),source_indexes={'ur5e':UR_PINS,'robotiq_2f85':GRIPPER_PINS},source_files={'ur5e':urp['files'],'robotiq_2f85':gp['files']},gripper_source_url=gp['source'],gripper_source_revision=gp['revision'],license='BSD-3-Clause AND BSD-2-Clause',license_urls=['https://opensource.org/license/bsd-3-clause','https://opensource.org/license/bsd-2-clause'],changes='Published visual mesh geometry and hierarchy, source URDF kinematic and visual offsets; authored illustrative six-joint pose and gripper attachment; published zero-joint open gripper pose; authored scale and silver/blue material palette, smooth source normals retained; no collision primitives',illustrative_joint_angles_radians=POSE,gripper_joint_angles='All published joints zero, open resting pose; no simulated dynamics',calibration_claim='Static explanatory illustration; neither the posed joints nor the tool attachment are a recovered sensor/robot calibration or a replay of the recording')
 return model_type(v,n,c,f,provenance),features
