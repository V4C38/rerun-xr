using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual SDK producer -> serve gRPC -> WebSocket -> production Unity replay.
    /// Synthetic functional regression; physical Go2/throughput remain separate gates.</summary>
    [InitializeOnLoad] public static class LiveReplayVerification
    {
        const string Active="rerunxr.live.verify",Deadline="rerunxr.live.deadline";
        static int stage;static Task request;static long revision;static ulong staticBlob;static uint staticEntity;static double publishedAt;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m4-next","live-replay");
        static LiveReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Live replay: "+message);}
        public static void Run()
        {
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(4).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static SceneEntity Entity(WorkspacePresenter p,string path)=>p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="points"&&(string)e.Parameters["entity_path"]==path);
        static bool Published(int frame)=>File.Exists(Path.Combine(Output,"published"))&&File.ReadAllText(Path.Combine(Output,"published")).Trim()==frame.ToString(CultureInfo.InvariantCulture);
        static void Command(int number){File.WriteAllText(Path.Combine(Output,"command"),number.ToString(CultureInfo.InvariantCulture));}
        static void Seek(WorkspacePresenter p,long time){request=p.Session.SendAsync(new{type="time_request",timeline="frame",t=time},CancellationToken.None);}
        static bool At(WorkspacePresenter p,long time)=>p.Session.Timeline.Current.t==time&&p.Session.Scene.MatchesCursor("frame",time)&&!p.Loading;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(stage==0){if(!Published(9))return;Need(LiveSourceCatalog.Negotiated(p.Session.Hello),"live not negotiated");Seek(p,0);stage=1;return;}
                if(stage==1){if(!At(p,0))return;var immutable=Entity(p,"/world/static");Need(immutable!=null,"static scan absent");staticEntity=immutable.entity_idx;staticBlob=immutable.blob_ids.Single();p.ToggleFollowLive();stage=2;return;}
                if(stage==2){if(p.Session.Timeline.Current.mode!="follow_live")return;Command(1);stage=3;return;}
                if(stage==3){if(!Published(49)||!At(p,49))return;Need(Entity(p,"/world/scan")!=null,"latest source scan missing");Need(p.points.Residency.TryPointSlot(staticBlob,out _),"static GPU presence lost");revision=p.Session.SceneRevision;p.ToggleFollowLive();stage=4;return;}
                if(stage==4){if(p.Session.Timeline.Current.mode!="paused"||p.Session.SceneRevision<=revision||!At(p,49))return;revision=p.Session.SceneRevision;Command(2);stage=5;return;}
                if(stage==5){if(!Published(59))return;if(publishedAt==0){publishedAt=EditorApplication.timeSinceStartup;return;}if(EditorApplication.timeSinceStartup-publishedAt<.5)return;Need(p.Session.Timeline.Current.t==49&&p.Session.SceneRevision==revision,"paused producer updates replaced presented cursor/scene");Need(p.Session.Recording["entities"].Any(e=>(string)e["path"]=="/world/a-later"),"new entity missing from incremental metadata");Seek(p,0);stage=6;return;}
                if(stage==6){if(!At(p,0))return;Need(Entity(p,"/world/a-later")==null,"reverse seek leaked future entity");p.ToggleFollowLive();stage=7;return;}
                if(stage==7){if(p.Session.Timeline.Current.mode!="follow_live"||!At(p,59))return;Need(Entity(p,"/world/a-later")!=null,"new source geometry missing");Command(3);stage=8;return;}
                if(stage==8){if(!Published(79)||!At(p,79))return;Need(Entity(p,"/world/a-later")==null,"recursive clear retained geometry");Seek(p,59);stage=9;return;}
                if(stage==9){if(!At(p,59))return;Need(p.Session.Timeline.Current.mode=="paused"&&Entity(p,"/world/a-later")!=null,"reverse seek failed to restore cleared source");Seek(p,79);stage=10;return;}
                if(stage==10){if(!At(p,79))return;var immutable=Entity(p,"/world/static");Need(immutable.entity_idx==staticEntity&&immutable.blob_ids.Single()==staticBlob,"source growth changed immutable source identity");Need(Entity(p,"/world/a-later")==null,"repeat seek failed clear");Need(p.points.Residency.PointResidentCount<=p.points.Residency.PointCapacity&&p.Session.Blobs.Bytes<=256L*1024*1024,"resource bounds escaped");Go2ReplayVerification.Capture(p,Path.Combine(Output,"live-workspace.png"));File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"synthetic",true},{"authentic_demo_evidence",false},{"hardware_verified",false},{"sdk_grpc_websocket_unity",true},{"follow_pause_scrub_resume",true},{"source_growth_stable_identity",true},{"clear_reverse_repeat",true},{"source_frames",80},{"resident_point_slots",p.points.Residency.PointResidentCount},{"blob_bytes",p.Session.Blobs.Bytes}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_LIVE_REPLAY_PASS");EditorApplication.Exit(0);}
            } catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"error",error.ToString()},{"synthetic",true},{"hardware_verified",false}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
