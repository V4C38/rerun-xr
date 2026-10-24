using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Authentic public examples through local replay and production GPU resources.</summary>
    [InitializeOnLoad]
    public static class PublicExampleReplayVerification
    {
        const string Active="rerunxr.public.example.active",Deadline="rerunxr.public.example.deadline";
        static int stage,stable;static Task work;static long first,last,middle;static string source,identity;
        static Dictionary<string,string> initialGeometry;static Dictionary<string,Matrix4x4> initialPoses;
        static bool moved,restarted,defaultTabs;static int meshDraws,depthPixels,rgbPlanes;
        static double restartAt;static readonly List<object> samples=new List<object>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"standalone-unity");
        static bool Urdf=>source=="urdf";
        static PublicExampleReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);source=Environment.GetEnvironmentVariable("RERUN_XR_TEST_SOURCE_KIND")??"";
            if(source!="urdf"&&source!="arkit")throw new ArgumentException("Set RERUN_XR_TEST_SOURCE_KIND=urdf|arkit");
            // Domain reload clears statics; keep only the run selection in SessionState.
            SessionState.SetString(Active+".source",source);
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Public example replay: "+reason);}
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>.99f&&p.Session.PresentedRevision==p.Session.SceneRevision;
        static PickDraw[] Draws(WorkspacePresenter p)=>p.Session.Layout.Views.Keys.SelectMany(id=>p.meshes.PickDraws(id)).Where(d=>!Urdf||((string)d.Entity.Parameters["entity_path"]??"").StartsWith("/so_arm100/visual_geometries/",StringComparison.Ordinal)).ToArray();
        static string Geometry(MeshTile mesh)
        {
            // The source URDF deliberately animates jaw albedo; compare original
            // topology/positions, rather than mistaking its material for geometry.
            using(var hash=SHA256.Create())using(var bytes=new MemoryStream()){
                bytes.Write(mesh.Frame,BinaryHeader.Size,mesh.ColoursOffset);
                bytes.Write(mesh.Frame,BinaryHeader.Size+mesh.IndicesOffset,mesh.Indices*4);
                return Convert.ToBase64String(hash.ComputeHash(bytes.ToArray()));
            }
        }
        static string DrawKey(PickDraw draw)=>draw.Entity.Key+":"+draw.BlobId+":"+draw.PoseIndex;
        static Dictionary<string,string> GeometryState(PickDraw[] draws)=>draws.GroupBy(d=>(string)d.Entity.Parameters["entity_path"]).ToDictionary(g=>g.Key,g=>string.Join("|",g.Select(d=>Geometry(d.Mesh)).OrderBy(v=>v,StringComparer.Ordinal)));
        static Dictionary<string,Matrix4x4> PoseState(PickDraw[] draws)=>draws.Select((draw,i)=>(draw,i)).ToDictionary(item=>((string)item.draw.Entity.Parameters["entity_path"])+":"+item.i,item=>item.draw.RootFromGeometry);
        static void Check(WorkspacePresenter p,string label)
        {
            Need(p.Session.IsLocal&&p.Session.Hello==null&&p.Session.LocalPresentationCoversCursor,"offline presented cursor is not coherent");
            Need(p.Session.Layout.Recorded,"original blueprint missing");
            p.depths.RenderPass();p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();p.instances.SendMessage("LateUpdate");
            var draws=Draws(p);Need(draws.Length>0&&p.meshes.LastRenderedDraws>0,"production GPU mesh draw missing");
            Need(draws.All(d=>d.Buffer!=null&&d.Buffer.IsValid()&&d.Count>0&&p.points.Residency.Mesh(d.BlobId)!=null),"original mesh not resident on GPU");meshDraws=Math.Max(meshDraws,p.meshes.LastRenderedDraws);
            if(Urdf){Need(draws.Select(d=>(string)d.Entity.Parameters["entity_path"]).Distinct().Count()==13,"expected all 13 original URDF visual entities");}
            else {
                Need(draws.Sum(d=>(long)d.Mesh.Indices)/3==1119791,"ARKit source mesh triangle count was reduced");
                var images=p.Session.Scene.Representations.Where(e=>e.kind=="image").ToArray();
                rgbPlanes=Math.Max(rgbPlanes,images.Count(e=>e.blob_ids.Any(id=>p.images.Get(id)?.Texture?.IsCreated()==true)&&p.images.PlaneVisible(e)));
                depthPixels=Math.Max(depthPixels,p.depths.DrawnPixels);
                Need(p.Session.Scene.Representations.Any(e=>e.kind=="depth")&&p.depths.Visible.Count>0&&p.depths.DrawnPixels>0,"original depth did not reach production cloud draw");
                Need(rgbPlanes>0,"original RGB has no completed texture and visible plane");
                Need(p.Session.Scene.Representations.Any(e=>e.kind=="instances"||e.kind=="lines"),"original boxes/annotations missing");
                p.labels.RenderPass();
                int sourceLabels=p.Session.Scene.Representations.SelectMany(e=>e.labels).Count(l=>l.text.Length>0&&l.rgba[3]>0);
                Need(sourceLabels>0&&p.labels.CandidateCount==sourceLabels&&p.labels.VisibleCount>0,"original annotation labels did not reach the bounded label presenter");
            }
            var geometry=GeometryState(draws);var poses=PoseState(draws);
            if(label=="first"){initialGeometry=geometry;initialPoses=poses;}
            else {Need(geometry.Count==initialGeometry.Count&&geometry.All(pair=>initialGeometry.TryGetValue(pair.Key,out var value)&&pair.Value==value),"Original geometry changed across seek");if(Urdf&&label=="middle")moved=poses.Any(pair=>!initialPoses.TryGetValue(pair.Key,out var pose)||pair.Value!=pose);if(Urdf&&label=="reverse")Need(poses.Count==initialPoses.Count&&poses.All(pair=>initialPoses.TryGetValue(pair.Key,out var pose)&&pair.Value==pose),"reverse seek changed original joint pose");}
            Go2ReplayVerification.Capture(p,Path.Combine(Output,source+"-"+label+".png"),true);
            samples.Add(new{label,cursor=p.Session.Timeline.Current.t,mesh_draws=p.meshes.LastRenderedDraws,mesh_resident_bytes=p.points.Residency.MeshResidentBytes,visual_entities=draws.Select(d=>(string)d.Entity.Parameters["entity_path"]).Distinct().ToArray(),geometry,poses=poses.ToDictionary(pair=>pair.Key,pair=>Enumerable.Range(0,16).Select(i=>pair.Value[i]).ToArray()),depth_pixels=p.depths.DrawnPixels,rgb_planes=rgbPlanes});
        }
        static void Seek(WorkspacePresenter p,long cursor,int next){work=p.Session.SeekAsync(p.Session.ActiveTimeline.name,cursor,CancellationToken.None,false);stage=next;stable=0;}
        static void Finish(WorkspacePresenter p)
        {
            Need(!Urdf||moved,"original URDF arm did not animate");Need(restarted,"Play at end did not restart");
            File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",source,package_identity=identity,first,middle,last,offline=true,actual_gpu_mesh_draws=meshDraws,original_geometry_retained=true,joint_poses_changed=moved,default_recorded_tabs=defaultTabs,depth_pixels=depthPixels,rgb_planes=rgbPlanes,end_play_restarted=restarted,samples,hardware_verified=false},Formatting.Indented));
            SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_PUBLIC_EXAMPLE_REPLAY_PASS");EditorApplication.Exit(0);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try {
                source=SessionState.GetString(Active+".source","");Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,work=work?.Status.ToString(),cursor=p.Session?.Timeline.Current.t,local=p.Session?.LocalReplayDiagnostics}));
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0){work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(stage==7){Need(EditorApplication.timeSinceStartup-restartAt<90,"restart stalled");if(!p.Session.LocalPlayingIntent||p.Session.Timeline.Current.t>=last||!p.Session.LocalPresentationCoversCursor)return;restarted=true;work=p.Session.SetPlayingAsync(false,CancellationToken.None);stage=8;stable=0;return;}
                if(!Settled(p)||++stable<4)return;
                if(stage==1){
                    var timeline=Urdf?p.Session.Timelines.FirstOrDefault(t=>t.name=="example_time"):p.Session.ActiveTimeline;Need(timeline!=null,"original timeline missing");first=timeline.Bounds.Start;last=timeline.Bounds.End;middle=first+(last-first)/2;Need(last>first,"example has no animated interval");identity=p.LocalPackageIdentity;
                    var tabs=p.Session.Layout.Containers.Values.Where(c=>c.Kind=="Tabs").ToArray();foreach(var tab in tabs)Need(p.WorkspacePanels.ActiveTab(tab.Id)==tab.ActiveTab,"recorded default tab changed");defaultTabs=true;
                    work=p.Session.SeekAsync(timeline.name,first,CancellationToken.None,false);stage=2;stable=0;return;
                }
                if(stage==2){Check(p,"first");Seek(p,middle,3);return;}
                if(stage==3){Check(p,"middle");Seek(p,first,4);return;}
                if(stage==4){Check(p,"reverse");Seek(p,last,5);return;}
                if(stage==5){Check(p,"end");Need(p.Session.Timeline.Current.mode=="paused","seek end must be paused");p.TogglePlayback();restartAt=EditorApplication.timeSinceStartup;stage=7;stable=0;return;}
                if(stage==8){var go2=Environment.GetEnvironmentVariable("RERUN_XR_TEST_GO2_PACKAGE");if(!string.IsNullOrEmpty(go2)){work=p.OpenLocalPackageAsync(go2,CancellationToken.None,true);stage=9;stable=0;return;}Finish(p);return;}
                if(stage==9){Need(p.Session.IsLocal&&p.LocalPackageIdentity!=identity&&p.Session.Scene.Representations.Any(e=>(string)e.Parameters["entity_path"]=="/world/color_image"),"source switch did not present authentic Go2");Go2ReplayVerification.Capture(p,Path.Combine(Output,"switched-go2.png"),true);Finish(p);}
            } catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,source,error=error.ToString(),hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
