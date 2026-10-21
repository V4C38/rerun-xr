using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
    /// <summary>Ordinary --file server through production session and GPU upload.
    /// Source fidelity is independently checked by the eager/source oracle;
    /// this gate checks source identities survive real presentation and seeks.</summary>
    [InitializeOnLoad] public static class PagingReplayVerification
    {
        const string Active="rerunxr.paging.verify",Deadline="rerunxr.paging.deadline";
        static JObject spec;static int index,stage;static Task request;
        static long revision;static uint[] views;static readonly Dictionary<long,string> hashes=new Dictionary<long,string>();
        static readonly List<JObject> evidence=new List<JObject>();static IEnumerator<object> gpu;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"paging-next","unity-replay",(string)spec["name"]);
        static PagingReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Paged replay: "+why);}
        public static void Run()
        {
            var path=Environment.GetEnvironmentVariable("RERUN_XR_PAGING_SPEC");Need(!string.IsNullOrEmpty(path)&&Path.IsPathRooted(path),"absolute external specification required");
            spec=JObject.Parse(File.ReadAllText(path));Need(spec["cursors"] is JArray cursors&&cursors.Count>=4&&spec["required_paths"] is JArray,"seek matrix/source paths required");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetString("rerunxr.paging.spec",path);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static long Cursor=>long.Parse(spec["cursors"][index].ToString(),CultureInfo.InvariantCulture);
        static string Timeline=>(string)spec["timeline"];
        static void Seek(WorkspacePresenter p){revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="time_request",timeline=Timeline,t=Cursor},CancellationToken.None);}
        static string Signature(WorkspacePresenter p)
        {
            using var digest=SHA256.Create();using var bytes=new MemoryStream();
            foreach(var entity in p.Session.Scene.Representations.OrderBy(e=>e.view_id).ThenBy(e=>e.entity_idx).ThenBy(e=>e.kind)) {
                var source=(string)entity.Parameters["entity_path"];
                if(!spec["required_paths"].Values<string>().Contains(source))continue;
                foreach(var id in entity.blob_ids.Concat(entity.resource_blob_ids).Distinct().OrderBy(id=>id)) {
                    var body=p.Session.Blobs.Get(id);Need(body!=null,"complete scene resource absent");var identity=BitConverter.GetBytes(id);bytes.Write(identity,0,identity.Length);bytes.Write(body,0,body.Length);
                }
            }
            return Convert.ToBase64String(digest.ComputeHash(bytes.ToArray()));
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try {
                if(spec==null)spec=JObject.Parse(File.ReadAllText(SessionState.GetString("rerunxr.paging.spec","")));
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.Session==null)return;
                Need(p.Session.ReplayState?.Failed!=true,p.Session.ReplayState?.Reason??"source preparation failed");
                if(!p.Ready||p.Session.ActiveTimeline==null)return;
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                if(stage==0){Need(p.Session.ReplayState?.Ready==true&&p.Session.ReplayState.Mode=="paged","ordinary source did not use paged replay");views=p.Session.SubscribedViews.ToArray();Need(views.Length>0,"no visible views");Seek(p);stage=1;return;}
                if(stage==1){
                    if(p.Session.SceneRevision<=revision||p.Session.Timeline.Current.t!=Cursor||!p.Session.Scene.MatchesCursor(Timeline,Cursor)||p.Loading)return;
                    foreach(var path in spec["required_paths"].Values<string>())Need(p.Session.Scene.Representations.Any(e=>(string)e.Parameters["entity_path"]==path),"missing source "+path);
                    Need(p.Session.Scene.Representations.All(e=>e.blob_ids.Concat(e.resource_blob_ids).All(id=>p.Session.Blobs.Get(id)!=null)),"required immutable resource missing after Loading cleared");
                    Need(p.points.PendingPresentations==0,"point accumulation remained partial");
                    var hash=Signature(p);if(hashes.TryGetValue(Cursor,out var earlier))Need(hash==earlier,"repeat/reverse changed immutable bytes at "+Cursor);else hashes.Add(Cursor,hash);
                    Need(p.Session.Blobs.Bytes<=256L*1024*1024&&p.Session.Blobs.SpeculativeBytes<=8L*1024*1024,"CPU residency exceeded bounds");
                    Need(p.points.Residency.PointResidentCount<=p.points.Residency.PointCapacity&&p.points.PoseResources.ResidentBytes<=2*1024*1024,"GPU arena escaped bounds");
                    evidence.Add(new JObject{{"cursor",Cursor},{"signature",hash},{"blob_bytes",p.Session.Blobs.Bytes},{"speculative_bytes",p.Session.Blobs.SpeculativeBytes},{"point_slots",p.points.Residency.PointResidentCount},{"source_resident_bytes",p.Session.ReplayState.ResidentBytes},{"source_peak_bytes",p.Session.ReplayState.PeakBytes}});
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"seek-"+index+".png"));
                    if(++index<spec["cursors"].Count()){Seek(p);return;}
                    gpu=RerunXR.Presentation.Editor.PointEpochRenderingVerification.Verify(p,Path.Combine(Output,"point-epochs"),result=>File.WriteAllText(Path.Combine(Output,"point-epochs.json"),result.ToString()));stage=2;return;
                }
                if(stage==2){if(gpu.MoveNext())return;stage=3;}
                if(stage==3){
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"source_file",spec["source_file"]},{"synthetic",spec["synthetic"]},{"hardware_verified",false},{"ordinary_file_websocket_unity",true},{"paged_replay",true},{"reverse_repeat_exact_ids_and_bytes",true},{"seek_matrix",new JArray(evidence)}}.ToString());
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_PAGING_REPLAY_PASS");EditorApplication.Exit(0);
                }
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"index",index},{"error",error.ToString()}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
