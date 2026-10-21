using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Original licensed upstream assets; SDK replay clocks and placements are explicitly derived.</summary>
    [InitializeOnLoad] public static class AssetFormatsReplayVerification
    {
        const string Active="rerunxr.assets.formats.active",Deadline="rerunxr.assets.formats.deadline";
        static readonly int[] Order={0,1,2,3,4,2,0,3,1,0};
        static int stage,index,settled,checks,gpuChecks,pixels; static long revision,target; static uint hidden;
        static JObject oracle; static Task request;
        static readonly Dictionary<int,string> identities=new Dictionary<int,string>();
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_ASSET_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"asset-formats");
        static string Reference=>Environment.GetEnvironmentVariable("RERUN_XR_ASSET_REFERENCE")??Path.Combine(Output,"source-reference.json");
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("DAE/PLY: "+message);}
        static AssetFormatsReplayVerification(){EditorApplication.update+=Update;}
        static void Load(){oracle=JObject.Parse(File.ReadAllText(Reference));Need((bool)oracle["physical_recording"]==false,"derived fixture misrepresented");}
        public static void Run(){Debug.Log("DAE/PLY verification: loading original source oracle");Load();Directory.CreateDirectory(Output);Debug.Log("DAE/PLY verification: configuring production scene");WalkingSkeletonBuild.Configure();Debug.Log("DAE/PLY verification: opening configured scene");EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString(CultureInfo.InvariantCulture));Debug.Log("DAE/PLY verification: entering play mode");EditorApplication.isPaused=false;EditorApplication.delayCall+=()=>EditorApplication.isPlaying=true;}
        static string PathOf(SceneEntity e)=>(string)e.Parameters["entity_path"]??"";
        static void Seek(WorkspacePresenter p,int frame){target=(long)oracle["frames"][frame]["t"];revision=p.Session.SceneRevision;settled=0;request=p.Session.SendAsync(new{type="time_request",timeline="asset_time",t=target,mode="paused"},CancellationToken.None);}
        static void Update(){if(!SessionState.GetBool(Active,false))return;try{
            Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage="+stage+" index="+index);
            if(!EditorApplication.isPlaying)return;if(oracle==null)Load();
            if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null){Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation");Need(p.Status==null||!p.Status.StartsWith("request_failed:",StringComparison.Ordinal),p.Status??"source admission");}if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
            if(stage==0){Seek(p,Order[0]);stage=1;return;}
            if(stage==1){if(p.Session.SceneRevision<=revision||p.Session.Timeline.Current.t!=target||!p.Session.Scene.MatchesCursor("asset_time",target)||p.Loading||++settled<6)return;
                Verify(p,Order[index]);if(index==0){pixels=Gpu(p);Go2ReplayVerification.Capture(p,Path.Combine(Output,"original-assets-replay.png"));}
                if(++index<Order.Length){Seek(p,Order[index]);return;}hidden=p.Session.Scene.Representations.First(e=>PathOf(e)=="/assets/groups").entity_idx;revision=p.MembershipRevision;p.WorkspacePanels.SetSourceVisible(hidden,false);settled=0;stage=2;return;}
            if(stage==2){if(p.MembershipRevision<=revision||p.Loading||++settled<6)return;Need(!p.WorkspacePanels.SourceVisible(hidden),"source hide failed");revision=p.MembershipRevision;p.WorkspacePanels.SetSourceVisible(hidden,true);settled=0;stage=3;return;}
            if(stage==3){if(p.MembershipRevision<=revision||p.Loading||++settled<6)return;Verify(p,0);Need(p.points.Residency.MeshResidentBytes<=64L*1024*1024,"mesh residency");File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",original_asset_files=true,derived_replay_clocks_rowids_placements=true,physical_robot_recording=false,source_checks=checks,gpu_payload_checks=gpuChecks,gpu_pixels=pixels,seeks=Order.Length,clear_reverse_repeat=true,source_hide_reopen=true,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);EditorApplication.Exit(0);}
        }catch(Exception e){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=e.ToString()},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(e);EditorApplication.Exit(1);}}
        static Vector3 Vec(JToken t)=>new Vector3((float)t[0],(float)t[1],(float)t[2]);
        static Vector3 Transform(double[] a,Vector3 p)=>new Vector3((float)(a[0]*p.x+a[3]*p.y+a[6]*p.z+a[9]),(float)(a[1]*p.x+a[4]*p.y+a[7]*p.z+a[10]),(float)(a[2]*p.x+a[5]*p.y+a[8]*p.z+a[11]));
        static IEnumerable<double[]> Affines(WorkspacePresenter p,MeshDraw draw){
            if(draw.Poses==null){yield return draw.RootFromMesh;yield break;}
            var poses=draw.Poses;var wire=poses.PoseBlobId.HasValue?new PoseWire(p.Session.Blobs.Get(poses.PoseBlobId.Value)):null;
            for(int i=0;i<Math.Max(1,wire?.Count??0);i++){var local=new double[12];if(wire==null||wire.Count==0)Array.Copy(PoseDrawParameters.Identity,local,12);else wire.Affine(i,local);var wp=new double[12];var final=new double[12];PoseDrawParameters.Compose(poses.RootFromGeometry,local,wp);PoseDrawParameters.Compose(wp,draw.GeometryFromMesh,final);yield return final;}}
        static void Match(List<Vector3> actual,IEnumerable<Vector3> expected,string label){var wanted=expected.ToArray();Need(actual.Count==wanted.Length,label+" vertex count");foreach(var v in wanted){int at=actual.FindIndex(p=>Vector3.Distance(p,v)<.00002f);Need(at>=0,label+" original source vertex "+v);actual.RemoveAt(at);checks++;}}
        static void Verify(WorkspacePresenter p,int frame){var entities=p.Session.Scene.Representations.Where(e=>PathOf(e).StartsWith("/assets/",StringComparison.Ordinal)&&e.kind=="mesh").ToArray();var expected=(JArray)oracle["frames"][frame]["entities"];
            if(expected.Count==0){Need(entities.All(e=>e.blob_ids.Length==0),"recursive clear retained meshes");return;}
            foreach(var source in expected){string path=(string)source["path"];var entity=entities.Single(e=>PathOf(e)==path);var draws=MeshDrawParameters.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);var vertices=new List<Vector3>();
                foreach(var draw in draws.Draws){var resource=p.points.Residency.Mesh(draw.BlobId);Need(resource!=null,"resident source mesh missing");var tile=resource.Tile;
                    foreach(var a in Affines(p,draw))for(int j=0;j<tile.Indices;j++){int v=BitConverter.ToInt32(tile.Frame,BinaryHeader.Size+tile.IndicesOffset+j*4),o=BinaryHeader.Size+8+v*12;vertices.Add(Transform(a,new Vector3(BitConverter.ToSingle(tile.Frame,o),BitConverter.ToSingle(tile.Frame,o+4),BitConverter.ToSingle(tile.Frame,o+8))));}
                    var words=new uint[tile.Header.PayloadLength/4];resource.Buffer.GetData(words);var gpu=new byte[words.Length*4];Buffer.BlockCopy(words,0,gpu,0,gpu.Length);Need(gpu.SequenceEqual(tile.Frame.Skip(BinaryHeader.Size)),"GPU mutated original mesh bytes");gpuChecks++;
                    var originals=(JArray)oracle["sources"][path]["meshes"];Need(originals.Any(m=>m["factor"].Select(x=>(byte)x).SequenceEqual(tile.AlbedoFactor)),"source material factor lost");}
                Match(vertices,source["triangles"].SelectMany(t=>t["points"]).Select(Vec),path);}
            string ids=string.Join(";",entities.OrderBy(PathOf).Select(e=>PathOf(e)+":"+string.Join(",",e.blob_ids.Concat(e.resource_blob_ids).OrderBy(v=>v))));if(identities.TryGetValue(frame,out var prior))Need(prior==ids,"reverse/repeat resource identity changed");else identities.Add(frame,ids);
        }
        static int Gpu(WorkspacePresenter p){int ink=0;var go=new GameObject("Original asset GPU oracle",typeof(Camera));var camera=go.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.8f;camera.aspect=1;var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();var read=new Texture2D(128,128,TextureFormat.RGBA32,false,true);var material=new Material(Shader.Find("RerunXR/Meshes")){enableInstancing=true};var prior=RenderTexture.active;
            try{foreach(var entity in p.Session.Scene.Representations.Where(e=>e.kind=="mesh"&&PathOf(e).StartsWith("/assets/",StringComparison.Ordinal))){var path=PathOf(entity);int drawIndex=0;foreach(var draw in MeshDrawParameters.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids).Draws){var resource=p.points.Residency.Mesh(draw.BlobId);var a=Affines(p,draw).First();var src=(JObject)oracle["frames"][0]["entities"].First(t=>(string)t["path"]==path);var boundsMin=Vec(src["bounds_min"]);var boundsMax=Vec(src["bounds_max"]);var center=(boundsMin+boundsMax)*.5f;
                    camera.transform.position=center+new Vector3(0,0,-4);camera.transform.LookAt(center);var block=new MaterialPropertyBlock();RoboticsMeshRenderer.BindDraw(block,resource,null,RoboticsMeshRenderer.Matrix(a),1,false); // one composed pose at a time uses the exact production mesh path
                    var commands=new CommandBuffer{name="Original licensed DAE/PLY GPU"};try{commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Color.black);commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,resource.Tile.Indices,1,block);Graphics.ExecuteCommandBuffer(commands);}finally{commands.Release();}
                    RenderTexture.active=target;read.ReadPixels(new Rect(0,0,128,128),0,0);read.Apply();int count=read.GetPixels().Count(c=>c.maxColorComponent>.1f);Need(count>80,"source material produced no visible GPU pixels "+path);ink+=count;
                    if(path!="/assets/ply"){bool red=resource.Tile.AlbedoFactor[0]>100;Need(read.GetPixels().Count(c=>red?c.r>.5f&&c.b<.05f:c.b>.5f&&c.r<.05f)>80,"source diffuse group color lost");}
                    if(path=="/assets/ply"){
                        // Original fan triangle (v0,v2,v3), away from the overlapping third face.
                        // Original endpoint RGB is primary red/blue/yellow; sRGB->linear leaves 0/1 exact.
                        var triangle=src["triangles"][1]["points"];var sample=Vec(triangle[0])*.15f+Vec(triangle[1])*.2f+Vec(triangle[2])*.65f;
                        var clip=GL.GetGPUProjectionMatrix(camera.projectionMatrix,true)*camera.worldToCameraMatrix*new Vector4(sample.x,sample.y,sample.z,1);
                        int x=Mathf.FloorToInt((clip.x/clip.w*.5f+.5f)*128),y=Mathf.FloorToInt((clip.y/clip.w*.5f+.5f)*128);
                        var color=read.GetPixel(x,y);Need(Mathf.Abs(color.r-.8f)<.035f&&Mathf.Abs(color.g-.65f)<.035f&&Mathf.Abs(color.b-.2f)<.035f,"original PLY interpolated linear vertex RGB differs "+color);ink++;
                    }
                    File.WriteAllBytes(Path.Combine(Output,PathOf(entity).Split('/').Last()+"-"+(drawIndex++)+"-gpu.png"),read.EncodeToPNG());}}return ink;
            }finally{RenderTexture.active=prior;UnityEngine.Object.DestroyImmediate(go);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(read);UnityEngine.Object.DestroyImmediate(material);}}
    }
}
