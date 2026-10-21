using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Authentic original-CDR scan/marker expectations through production residency and rendering.</summary>
    [InitializeOnLoad]
    public static class RosReplayVerification
    {
        const string Active="rerunxr.ros.active",Deadline="rerunxr.ros.deadline",Timeline="message_log_time";
        static string Mode=>Environment.GetEnvironmentVariable("RERUN_XR_ROS_MODE")??"scan";
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ros");
        static int stage,index,stable,sourceChecks,gpuChecks,renderedPixels;static long revision,target;static uint hidden;
        static HashSet<ulong> hiddenBlobs;
        static JObject reference;static JArray cases;static int[] order;static Task request;
        static readonly Dictionary<long,string> identities=new Dictionary<long,string>();
        static RosReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Authentic ROS "+Mode+": "+message);}
        public static void Run()
        {
            Need(Mode=="scan"||Mode=="markers","invalid mode");Load();Directory.CreateDirectory(Output);
            WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(12).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static void Load()
        {
            var builds=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
            reference=JObject.Parse(File.ReadAllText(Mode=="scan"?Path.Combine(builds,"m2/ros-source-oracle/registered-reference.json"):Path.Combine(Output,"marker-unity-reference.json")));
            var source=(string)reference["source"];using(var sha=SHA256.Create())using(var stream=File.OpenRead(source))Need(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant()==(string)reference["source_sha256"],"original recording checksum mismatch");
            cases=(JArray)reference[Mode=="scan"?"samples":"cases"];
            order=Mode=="scan"?new[]{0,1,2,3,2,0,3}:Enumerable.Range(0,cases.Count).ToArray();
        }
        static void Seek(WorkspacePresenter p,int selected)
        {
            target=(long)cases[selected][Mode=="scan"?"log_time":"cursor"];revision=p.Session.SceneRevision;stable=0;
            request=p.Session.SendAsync(new{type="time_request",timeline=Timeline,t=target,mode="paused"},CancellationToken.None);
        }
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&!p.Loading&&p.Session.Scene.MatchesCursor(Timeline,target)&&p.Session.Timeline.Current.t==target&&p.motion.ContentReady&&p.motion.PoseAtRest&&p.motion.Opacity>.999f;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage "+stage+" case "+index);
                if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");if(reference==null)Load();
                if(stage==0){if(p.WorkspacePanels.VisibleViews.Length==0)return;
                    foreach(var view in ((JArray)p.Session.Blueprint["views"]).OfType<JObject>())if((string)view["class"]!="Spatial3D"&&(string)view["class"]!="EntityTree")p.WorkspacePanels.SetViewVisible((uint)view["view_id"],false);
                    stage=10;return;}
                if(stage==10){if(p.Loading)return;Seek(p,order[0]);stage=1;return;}
                if(stage==1)
                {
                    if(!Settled(p)||++stable<6)return;Verify(p,(JObject)cases[order[index]]);
                    if(renderedPixels==0&&p.Session.Scene.Representations.Any(e=>PathOf(e).StartsWith(Mode=="scan"?"/ros_scans/":"/ros_markers/")&&e.blob_ids.Length>0)){Render(p);Go2ReplayVerification.Capture(p,Path.Combine(Output,"unity-"+Mode+"-first.png"));}
                    if(++index<order.Length){Seek(p,order[index]);return;}
                    var entity=p.Session.Scene.Representations.FirstOrDefault(e=>PathOf(e).StartsWith(Mode=="scan"?"/ros_scans/":"/ros_markers/")&&(e.blob_ids.Length>0||e.labels.Length>0));Need(entity!=null,"final source cursor has no geometry for visibility proof");hidden=entity.entity_idx;hiddenBlobs=p.Session.Scene.Representations.Where(e=>e.entity_idx==hidden).SelectMany(e=>e.blob_ids).ToHashSet();
                    revision=p.MembershipRevision;p.WorkspacePanels.SetSourceVisible(hidden,false);stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    if(p.MembershipRevision<=revision||p.Loading||++stable<6)return;
                    Need(!p.WorkspacePanels.SourceVisible(hidden),"source hide not applied");
                    var hiddenIds=new HashSet<ulong>(hiddenBlobs);
                    var visibleIds=p.Session.Scene.Representations.Where(e=>e.entity_idx!=hidden&&p.WorkspacePanels.SourceVisible(e.entity_idx)).SelectMany(e=>e.blob_ids).ToHashSet();hiddenIds.ExceptWith(visibleIds);
                    Need(!p.lines.Visible.Any(hiddenIds.Contains)&&!p.instances.Visible.Any(hiddenIds.Contains),"hidden source still in draw lists");
                    revision=p.MembershipRevision;p.WorkspacePanels.SetSourceVisible(hidden,true);stage=3;stable=0;return;
                }
                if(stage==3)
                {
                    if(p.MembershipRevision<=revision||p.Loading||++stable<6)return;Need(p.WorkspacePanels.SourceVisible(hidden),"source reopen failed");Verify(p,(JObject)cases[order.Last()]);
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"unity-"+Mode+"-final.png"));
                    Need(renderedPixels>=8,"no production geometry capture completed");
                    var report=new{result="passed",mode=Mode,source=(string)reference["source"],source_sha256=(string)reference["source_sha256"],seeks=order.Length,source_geometry_checks=sourceChecks,gpu_payload_checks=gpuChecks,production_geometry_pixels=renderedPixels,reverse_repeated_seeks=true,independent_source_visibility=true,missing_authentic_evidence=reference["missing_authentic_evidence"],hardware_verified=false};
                    File.WriteAllText(Path.Combine(Output,"unity-"+Mode+".json"),JsonConvert.SerializeObject(report,Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_AUTHENTIC_ROS_"+Mode.ToUpperInvariant()+"_PASS");EditorApplication.Exit(0);
                }
            }
            catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"unity-"+Mode+".json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static string PathOf(SceneEntity e)=>((string)e.Parameters["entity_path"]??"").Replace("\\","");
        static Vector3 Vec(JToken token)=>new Vector3((float)token[0],(float)token[1],(float)token[2]);
        static List<Vector3> Positions(WorkspacePresenter p,SceneEntity entity)
        {
            var values=new List<Vector3>();foreach(var id in entity.blob_ids)
            {
                var frame=p.Session.Blobs.Get(id);Need(frame!=null,"missing source blob "+id);var header=BinaryHeader.Read(frame);
                if(header.FourCC=="PNTS")
                {
                    var tile=new PointTile(frame);var binding=PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids);
                    var poses=binding.PoseBlobId.HasValue?new PoseWire(p.Session.Blobs.Get(binding.PoseBlobId.Value)):null;
                    if(poses!=null)binding.Validate(poses);
                    var local=new double[12];var world=new double[12];
                    for(var pose=0;pose<Math.Max(1,poses?.Count??0);pose++){
                        if(poses==null||poses.Count==0)Array.Copy(PoseDrawParameters.Identity,local,12);else poses.Affine(pose,local);
                        PoseDrawParameters.Compose(binding.RootFromGeometry,local,world);
                        for(int i=0;i<tile.Count;i++){
                            var x=tile.Coordinate(i,0);var y=tile.Coordinate(i,1);var z=tile.Coordinate(i,2);
                            values.Add(new Vector3((float)(world[0]*x+world[3]*y+world[6]*z+world[9]),(float)(world[1]*x+world[4]*y+world[7]*z+world[10]),(float)(world[2]*x+world[5]*y+world[8]*z+world[11])));
                        }
                    }
                    Need(p.points.Residency.TryPointSlot(id,out var slot),"PNTS not GPU resident");
                    var raw=new uint[header.PayloadLength/4];p.points.Residency.Arena.GetData(raw,0,(int)slot*GpuResidency.SlotBytes/4,raw.Length);Bytes(raw,frame);gpuChecks++;
                }
                else if(header.FourCC=="LINE")
                {
                    var resource=p.points.Residency.Line(id);Need(resource!=null,"LINE not GPU resident");var tile=new LineTile(frame);var offset=BinaryHeader.Size+20+tile.Strips*4;
                    var placement=p.lines.PickDraws(entity.view_id).Single(draw=>draw.Entity.Key.Equals(entity.Key)&&draw.BlobId==id).RootFromGeometry;
                    for(int i=0;i<tile.Points;i++)values.Add(placement.MultiplyPoint3x4(new Vector3(BitConverter.ToSingle(frame,offset+i*12),BitConverter.ToSingle(frame,offset+i*12+4),BitConverter.ToSingle(frame,offset+i*12+8))));
                    var raw=new uint[header.PayloadLength/4];resource.Buffer.GetData(raw);Bytes(raw,frame);gpuChecks++;
                }
                else if(header.FourCC=="MESH")
                {
                    var resource=p.points.Residency.Mesh(id);Need(resource!=null,"MESH not GPU resident");var tile=new MeshTile(frame);var draws=MeshDrawParameters.Read(entity.Parameters,entity.blob_ids).Draws.Where(draw=>draw.BlobId==id);
                    foreach(var draw in draws)for(int i=0;i<tile.Vertices;i++){var a=draw.RootFromMesh;var x=BitConverter.ToSingle(frame,BinaryHeader.Size+8+i*12);var y=BitConverter.ToSingle(frame,BinaryHeader.Size+12+i*12);var z=BitConverter.ToSingle(frame,BinaryHeader.Size+16+i*12);values.Add(new Vector3((float)(a[0]*x+a[3]*y+a[6]*z+a[9]),(float)(a[1]*x+a[4]*y+a[7]*z+a[10]),(float)(a[2]*x+a[5]*y+a[8]*z+a[11])));}
                    var raw=new uint[header.PayloadLength/4];resource.Buffer.GetData(raw);Bytes(raw,frame);gpuChecks++;
                }
                else if(header.FourCC=="INST")
                {var tile=new InstanceTile(frame);foreach(var instance in tile.Instances)values.Add(new Vector3(instance.Pose.Position[0],instance.Pose.Position[1],instance.Pose.Position[2]));Need(p.instances.Visible.Contains(id),"INST absent from production draw list");}
            }return values;
        }
        static void Bytes(uint[] raw,byte[] frame){var bytes=new byte[raw.Length*4];Buffer.BlockCopy(raw,0,bytes,0,bytes.Length);Need(bytes.SequenceEqual(frame.Skip(BinaryHeader.Size)),"GPU payload differs from validated source wire");}
        static void Match(IEnumerable<Vector3> expected,List<Vector3> actual,float tolerance)
        {foreach(var point in expected){Need(actual.Count>0&&actual.Min(value=>Vector3.Distance(value,point))<=tolerance,"original transformed source point missing: "+point);sourceChecks++;}}
        static void Verify(WorkspacePresenter p,JObject sample)
        {
            var entries=p.Session.Scene.Representations.Where(e=>PathOf(e).StartsWith(Mode=="scan"?"/ros_scans/":"/ros_markers/")).ToArray();
            if(Mode=="scan")
            {
                var scan=entries.Single(e=>e.kind=="points");var actual=Positions(p,scan);Need(actual.Count==(int)sample["valid_points"],"registered scan cardinality");
                Match(RosTransformClockOracle.RegisteredRays(sample,scan),actual,.0005f);
                Need(p.Session.Scene.Representations.Any(e=>e.kind=="unsupported"&&((string)e.Parameters["reason"]??"").Contains("not recorded TF")),"author calibration provenance card missing");
            }
            else
            {
                var expected=(JArray)sample["expected"];var active=entries.Where(e=>e.blob_ids.Length>0||e.labels.Length>0).ToArray();Need(active.Select(PathOf).ToHashSet().SetEquals(expected.Select(e=>(string)e["path"])),"original ADD/DELETE marker lifecycle mismatch");
                foreach(var marker in expected)
                {
                    var representations=active.Where(e=>PathOf(e)==(string)marker["path"]).ToArray();var entity=representations[0];var actual=representations.SelectMany(e=>Positions(p,e)).ToList();var kind=(int)marker["kind"];
                    if(kind==9){Need(entity.labels.Length==1&&entity.labels[0].text==(string)marker["text"],"recorded marker text missing");Match(new[]{Vec(marker["center"])},new List<Vector3>{new Vector3(entity.labels[0].anchor[0],entity.labels[0].anchor[1],entity.labels[0].anchor[2])},.0001f);}
                    else Match(kind==1||kind==2||kind==3?new[]{Vec(marker["center"])}:marker["points"].Select(Vec),actual,.0005f);
                }
            }
            var identity=string.Join("|",entries.OrderBy(PathOf).ThenBy(e=>e.kind).Select(e=>PathOf(e)+":"+e.kind+":"+string.Join(",",e.blob_ids)));
            if(identities.TryGetValue(target,out var old))Need(old==identity,"reverse/repeated seek content identity changed");else identities[target]=identity;
            Need(p.Session.Blobs.Bytes<=256L*1024*1024&&p.points.Residency.MeshResidentBytes<=64L*1024*1024&&p.instances.ResidentBytes<=32L*1024*1024,"bounded geometry residency exceeded");
        }
        static void Render(WorkspacePresenter p)
        {
            var source=p.Session.Scene.Representations.Where(e=>PathOf(e).StartsWith(Mode=="scan"?"/ros_scans/":"/ros_markers/")&&e.blob_ids.Length>0).ToArray();
            var positions=source.SelectMany(e=>Positions(p,e)).ToArray();Need(positions.Length>0,"no authentic geometry for production render");
            var scene=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var bounds=new Bounds(scene.MultiplyPoint3x4(positions[0]),Vector3.zero);foreach(var value in positions)bounds.Encapsulate(scene.MultiplyPoint3x4(value));
            var cameraObject=new GameObject("ROS actual source isolated GPU proof");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=Mathf.Max(.02f,bounds.extents.magnitude*1.08f);camera.aspect=1;camera.nearClipPlane=.001f;camera.farClipPlane=1000;camera.cullingMask=1<<31;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;
            var direction=scene.MultiplyVector(Vector3.forward).normalized;camera.transform.position=bounds.center-direction*Mathf.Max(.2f,bounds.size.magnitude*2);camera.transform.rotation=Quaternion.LookRotation(direction,scene.MultiplyVector(Vector3.up));
            var targetTexture=new RenderTexture(1024,1024,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);var image=new Texture2D(1024,1024,TextureFormat.RGBA32,false,true);var old=RenderTexture.active;
            var sourceIds=source.SelectMany(entity=>entity.blob_ids).ToHashSet();var oldLines=p.lines.Visible.ToArray();var oldInstances=p.instances.Visible.ToArray();var oldMeshes=p.meshes.Visible.ToArray();
            var pointLayer=p.points.RenderLayer;var lineLayer=p.lines.RenderLayer;var instanceLayer=p.instances.RenderLayer;var meshLayer=p.meshes.RenderLayer;var instanceCamera=p.instances.RenderCamera;var view=p.points.view;
            try
            {
                camera.targetTexture=targetTexture;p.lines.Visible.RemoveAll(id=>!sourceIds.Contains(id));p.instances.Visible.RemoveAll(id=>!sourceIds.Contains(id));p.meshes.Visible.RemoveAll(id=>!sourceIds.Contains(id));p.points.RenderLayer=p.lines.RenderLayer=p.instances.RenderLayer=p.meshes.RenderLayer=31;p.points.view=camera;p.instances.RenderCamera=camera;
                p.points.SendMessage("LateUpdate");p.lines.SendMessage("LateUpdate");p.instances.SendMessage("LateUpdate");p.meshes.SendMessage("LateUpdate");camera.Render();RenderTexture.active=targetTexture;image.ReadPixels(new Rect(0,0,1024,1024),0,0);image.Apply();
                renderedPixels=image.GetPixels32().Count(c=>c.r<240||c.g>15||c.b<240);Need(renderedPixels>=8,"production actual geometry invisible on isolated layer");File.WriteAllBytes(Path.Combine(Output,"unity-"+Mode+"-geometry.png"),image.EncodeToPNG());
            }
            finally{p.lines.Visible.Clear();p.lines.Visible.AddRange(oldLines);p.instances.Visible.Clear();p.instances.Visible.AddRange(oldInstances);p.meshes.Visible.Clear();p.meshes.Visible.AddRange(oldMeshes);p.points.RenderLayer=pointLayer;p.lines.RenderLayer=lineLayer;p.instances.RenderLayer=instanceLayer;p.meshes.RenderLayer=meshLayer;p.instances.RenderCamera=instanceCamera;p.points.view=view;RenderTexture.active=old;targetTexture.Release();UnityEngine.Object.DestroyImmediate(image);UnityEngine.Object.DestroyImmediate(targetTexture);UnityEngine.Object.DestroyImmediate(cameraObject);}
        }
    }
}
