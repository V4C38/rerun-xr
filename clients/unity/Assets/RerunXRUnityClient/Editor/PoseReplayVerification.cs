using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// <summary>Explicit synthetic full-source regression. Never authentic demo evidence.</summary>
    [InitializeOnLoad]
    public static class PoseReplayVerification
    {
        const string Active="rerunxr.pose.active",Deadline="rerunxr.pose.deadline";
        static int stage,index,settled,sourceChecks,gpuChecks,pixels;static long target,revision;static uint hidden;
        static Task request;static JObject reference;static JArray snapshots;
        static readonly int[] Order={0,1,2,3,4,5,6,2,0,4,4,0};
        static readonly Dictionary<int,string> identities=new Dictionary<int,string>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"poses");
        static string ReferencePath=>Environment.GetEnvironmentVariable("RERUN_XR_POSE_REFERENCE")??Path.Combine(Output,"source-reference.json");
        static PoseReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Pose source replay: "+message);}
        static string PathOf(SceneEntity e)=>(string)e.Parameters["entity_path"]??"";
        static Vector3 Vec(JToken p)=>new Vector3((float)p[0],(float)p[1],(float)p[2]);
        static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static void Load(){reference=JObject.Parse(File.ReadAllText(ReferencePath));snapshots=(JArray)reference["snapshots"];Need((bool)reference["synthetic"]&&(bool)reference["authentic_demo_evidence"]==false,"fixture provenance misrepresented");}
        public static void Run()
        {
            Load();Need(Hash(File.ReadAllBytes((string)reference["source"]))==(string)reference["source_sha256"],"recording does not match independent oracle");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static void Seek(WorkspacePresenter p,int at){target=(long)snapshots[at]["time_ns"];revision=p.Session.SceneRevision;settled=0;request=p.Session.SendAsync(new{type="time_request",timeline="recording",t=target,mode="paused"},CancellationToken.None);}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage"+stage+" index"+index);
                if(!EditorApplication.isPlaying)return;if(reference==null)Load();
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(stage==0){Seek(p,Order[0]);stage=1;return;}
                if(stage==1){
                    if(p.Session.SceneRevision<=revision||p.Session.Timeline.Current.t!=target||!p.Session.Scene.MatchesCursor("recording",target)||p.Loading||++settled<6)return;
                    Verify(p,(JObject)snapshots[Order[index]]);
                    if(index==2)pixels+=RerunXR.Presentation.Editor.PoseRenderingVerification.VerifySingular(p,(JObject)snapshots[2],Output);
                    if(index==0){pixels=RerunXR.Presentation.Editor.PoseRenderingVerification.Verify(p,(JObject)snapshots[0],Output);Go2ReplayVerification.Capture(p,Path.Combine(Output,"posed-source-replay.png"));}
                    if(++index<Order.Length){Seek(p,Order[index]);return;}
                    hidden=p.Session.Scene.Representations.First(e=>PathOf(e)=="/world/mixed").entity_idx;revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hidden,false);settled=0;stage=2;return;
                }
                if(stage==2){
                    if(p.Session.SceneRevision<=revision||p.Loading||++settled<6)return;
                    Need(!p.WorkspacePanels.SourceVisible(hidden),"source hide not accepted");Need(p.Session.Scene.Representations.Any(e=>PathOf(e)=="/world/assets/glb"),"hiding cloud hid independent asset");
                    Need(!p.points.TryRootBounds(hidden,out _,out _),"hidden canonical cloud retained draw bounds");revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hidden,true);settled=0;stage=3;return;
                }
                if(stage==3){
                    if(p.Session.SceneRevision<=revision||p.Loading||++settled<6)return;Verify(p,(JObject)snapshots[0]);
                    Need(p.points.PoseResources.ResidentBytes<=2*1024*1024&&p.points.PoseResources.ActivePoseCount<=32768,"pose GPU bounds");Need(p.points.Residency.MeshResidentBytes<=64L*1024*1024&&p.Session.Blobs.Bytes<=256L*1024*1024,"shared resource bounds");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",synthetic=true,authentic_demo_evidence=false,source=(string)reference["source"],source_sha256=(string)reference["source_sha256"],seeks=Order.Length,source_position_checks=sourceChecks,gpu_payload_checks=gpuChecks,gpu_pixel_checks=pixels,whole_cloud_and_mesh_poses=true,asset_formats=new[]{"glb","gltf","obj","stl"},shear_reflection_singular=true,zip_clamp_solids=true,clear_identity=true,pose_reset=true,source_hide_reopen=true,bounded_gpu_arena=true,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_POSE_REPLAY_PASS source_oracle_GPU_whole_geometry_zip_capsules_assets_seeks_clears_visibility");EditorApplication.Exit(0);
                }
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=error.ToString(),synthetic=true,authentic_demo_evidence=false,hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static IEnumerable<double[]> Affines(WorkspacePresenter p,PoseDrawParameters poses,double[] node)
        {
            var wire=poses.PoseBlobId.HasValue?new PoseWire(p.Session.Blobs.Get(poses.PoseBlobId.Value)):null;
            var local=new double[12];var wp=new double[12];var final=new double[12];
            for(var i=0;i<Math.Max(1,wire?.Count??0);i++){
                if(wire==null||wire.Count==0)Array.Copy(PoseDrawParameters.Identity,local,12);else wire.Affine(i,local);
                PoseDrawParameters.Compose(poses.RootFromGeometry,local,wp);PoseDrawParameters.Compose(wp,node,final);yield return(double[])final.Clone();
            }
        }
        static Vector3 Transform(double[] a,Vector3 p)=>new Vector3((float)(a[0]*p.x+a[3]*p.y+a[6]*p.z+a[9]),(float)(a[1]*p.x+a[4]*p.y+a[7]*p.z+a[10]),(float)(a[2]*p.x+a[5]*p.y+a[8]*p.z+a[11]));
        static void Match(IEnumerable<Vector3> expected,IEnumerable<Vector3> actual,string label,float tolerance=.0005f)
        {
            var remaining=actual.ToList();var wanted=expected.ToArray();Need(remaining.Count==wanted.Length,label+" cardinality "+remaining.Count+" expected"+wanted.Length);
            foreach(var point in wanted){var at=remaining.FindIndex(value=>Vector3.Distance(value,point)<tolerance);Need(at>=0,label+" original source position missing "+point);remaining.RemoveAt(at);sourceChecks++;}
        }
        static void Verify(WorkspacePresenter p,JObject sample)
        {
            var all=p.Session.Scene.Representations.Where(e=>PathOf(e).StartsWith("/world/",StringComparison.Ordinal)).ToArray();
            var frame=(int)sample["frame"];var clear=(bool)sample["cleared"];
            if(clear){Need(all.All(e=>e.blob_ids.Length==0&&e.labels.Length==0),"source clear left geometry/labels");return;}
            var cloud=all.Single(e=>PathOf(e)=="/world/mixed"&&e.kind=="points");var actual=new List<Vector3>();var binding=PoseDrawParameters.Read(cloud.Parameters,cloud.resource_blob_ids);
            foreach(var affine in Affines(p,binding,PoseDrawParameters.Identity))foreach(var id in cloud.blob_ids){var tile=new PointTile(p.Session.Blobs.Get(id));for(var i=0;i<tile.Count;i++)actual.Add(Transform(affine,new Vector3(tile.Coordinate(i,0),tile.Coordinate(i,1),tile.Coordinate(i,2))));}
            Match(sample["points"].SelectMany(v=>v["positions"]).Select(Vec),actual,"whole point clouds");
            foreach(var path in new[]{"/world/mixed","/world/assets/glb","/world/assets/gltf","/world/assets/obj","/world/assets/stl"}){
                var entity=all.Single(e=>e.kind=="mesh"&&PathOf(e)==path);var metadata=MeshDrawParameters.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);actual.Clear();
                foreach(var draw in metadata.Draws){
                    var tile=p.points.Residency.Mesh(draw.BlobId)?.Tile;Need(tile!=null,"source mesh not resident");if(tile.Indices!=3)continue;
                    var affines=draw.Poses==null?new[]{draw.RootFromMesh}:Affines(p,draw.Poses,draw.GeometryFromMesh);
                    foreach(var affine in affines)for(var i=0;i<3;i++){var vertex=BitConverter.ToInt32(tile.Frame,BinaryHeader.Size+tile.IndicesOffset+i*4);var offset=BinaryHeader.Size+8+vertex*12;actual.Add(Transform(affine,new Vector3(BitConverter.ToSingle(tile.Frame,offset),BitConverter.ToSingle(tile.Frame,offset+4),BitConverter.ToSingle(tile.Frame,offset+8))));}
                }
                var expected=path=="/world/mixed"?sample["raw_meshes"].SelectMany(v=>v["positions"]):sample["assets"].Where(v=>(string)v["path"]==path).SelectMany(v=>v["positions"]);Match(expected.Select(Vec),actual,path);
            }
            var labels=all.Where(e=>PathOf(e)=="/world/mixed").SelectMany(e=>e.labels).Where(l=>l.text=="shared cloud").ToArray();Need(labels.Length==((JArray)sample["poses"]).Count,"whole-cloud labels lost poses");
            for(var i=0;i<labels.Length;i++)Need(labels[i].source_instance==0&&labels[i].pose_index==(uint)i,"label pose identity overwritten");
            var caps=all.FirstOrDefault(e=>PathOf(e)=="/world/capsules"&&e.kind=="instances");if(frame==0||frame==30){Need(caps!=null,"typed Capsule absent");Need(caps.blob_ids.Select(id=>new InstanceWire(p.Session.Blobs.Get(id))).Any(w=>w.CapsuleDimensions&&w.CapsuleRatio(0)==4),"capsule dimension ratio wrong");}
            foreach(var id in all.SelectMany(e=>e.resource_blob_ids).Distinct()){
                var bytes=p.Session.Blobs.Get(id);if(bytes==null||BinaryHeader.Read(bytes).FourCC!="POSE")continue;
                var resource=p.points.PoseResources.Get(id);Need(resource!=null,"POSE resource not complete");var words=new uint[resource.Wire.Header.PayloadLength/4];p.points.PoseResources.Arena.GetData(words,0,resource.Offset/4,words.Length);var gpu=new byte[words.Length*4];Buffer.BlockCopy(words,0,gpu,0,gpu.Length);Need(gpu.SequenceEqual(bytes.Skip(BinaryHeader.Size)),"GPU changed source affine bytes");gpuChecks++;
            }
            var ids=string.Join(";",all.OrderBy(PathOf).ThenBy(e=>e.kind).Select(e=>PathOf(e)+":"+e.kind+":"+string.Join(",",e.blob_ids.Concat(e.resource_blob_ids).OrderBy(id=>id))));
            if(identities.TryGetValue(frame,out var prior))Need(prior==ids,"reverse/repeated source identities changed");else identities.Add(frame,ids);
        }
    }
}
