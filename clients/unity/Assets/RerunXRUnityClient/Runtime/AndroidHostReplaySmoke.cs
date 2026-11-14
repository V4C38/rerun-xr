using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Explicit development intent: production local-to-pinned-host play and return, without listeners or input injection.</summary>
    public sealed class AndroidHostReplaySmoke : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        sealed class CheckFailure:Exception{public CheckFailure(string reason):base(reason){}}
        WorkspacePresenter presenter;ConnectionCredentials credentials;BundledRecordingInfo go2;
        CancellationTokenSource lifetime;Task operation;int stage,stable;bool finished;
        double started,stageStarted,nextReport,playStarted;long clipStart,playCursor,uploadPrevious,playUploads;
        readonly HashSet<ulong> cameras=new HashSet<ulong>();readonly JArray phases=new JArray();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_verify_host",false))return;
            var owner=FindFirstObjectByType<WorkspacePresenter>();
            if(owner==null||owner.GetComponent<AndroidHostReplaySmoke>()!=null)return;
            var proof=owner.gameObject.AddComponent<AndroidHostReplaySmoke>();
            try{proof.credentials=ConnectionCredentials.Parse(intent.Call<string>("getStringExtra","rerun_xr_verify_host_code"));}
            catch{proof.finished=true;proof.Write("failed",new CheckFailure("Missing or invalid pinned host credentials"));proof.enabled=false;}
        }
        void Start(){presenter=GetComponent<WorkspacePresenter>();started=stageStarted=Time.realtimeSinceStartupAsDouble;lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(240));Write("running");}
        static void Need(bool value,string reason){if(!value)throw new CheckFailure(reason);}
        void Next(int value){stage=value;stageStarted=Time.realtimeSinceStartupAsDouble;stable=0;}
        bool Settled()=>presenter.Ready&&!presenter.Loading&&presenter.motion.ContentReady&&presenter.motion.Opacity>.99f&&presenter.Session!=null&&presenter.Session.PresentedRevision==presenter.Session.SceneRevision;
        void Write(string result,Exception error=null)
        {
            var session=presenter?.Session;
            var report=new JObject{["schema"]=1,["result"]=result,["same_process"]=true,["stage"]=stage,["frame"]=Time.frameCount,["elapsed_seconds"]=Time.realtimeSinceStartupAsDouble-started,["stage_elapsed_seconds"]=Time.realtimeSinceStartupAsDouble-stageStarted,["ready"]=presenter?.Ready??false,["loading"]=presenter?.Loading??false,["presentation_error"]=!string.IsNullOrEmpty(presenter?.PresentationError),["local"]=session?.IsLocal??false,["host_hello"]=session?.Hello!=null,["mode"]=session?.Timeline.Current.mode,["cursor"]=session?.Timeline.Current.t.ToString(),["presented_camera_identities"]=cameras.Count,["completed_play_uploads"]=playUploads,["menu_page"]=presenter?.ConnectionWizard?.Page,["phases"]=phases.DeepClone(),["error_type"]=error?.GetType().Name,["verification_reason"]=error is CheckFailure?error.Message:null,["hardware_verified"]=false};
            string path=Path.Combine(Application.persistentDataPath,"host-replay-smoke.json");
            string temporary=path+".part";File.WriteAllText(temporary,report.ToString(Formatting.None));
            // One bounded latest receipt; atomic replacement is available on Android's app filesystem.
            if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
        }
        JObject Proof(bool local,string label)
        {
            var p=presenter;var session=p.Session;
            Need(session.IsLocal==local&&(local?session.Hello==null:session.Hello!=null),"Unexpected local/host source front");
            if(local)
            {
                Need(p.LocalPackageIdentity==go2.ManifestIdentity&&session.LocalPresentationCoversCursor,"Local return identity or cursor differs from original bundled source");
                var localProof=SixRecordingRuntimeProof.RequirePresentation(p,"go2-moving");localProof["label"]=label;localProof["local"]=true;localProof["host_hello"]=false;return localProof;
            }
            // The remote pinned host is a separate generic costmap/live fixture.
            // Its paths and GPU assertions deliberately do not describe bundled Hong Kong data.
            var entities=session.Scene.Representations.ToArray();var camera=entities.Single(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
            Need(p.images.TryPresented(camera.Key,out var imageId,out var image,out var snapshot)&&image.Texture.IsCreated()&&p.images.PlaneVisible(snapshot),"Original camera texture/plane is not actually presented");
            var costmap=entities.Single(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
            Need(costmap.resource_blob_ids.Length==1&&p.images.Get(costmap.resource_blob_ids[0])?.Texture?.IsCreated()==true,"Original textured costmap GPU resource missing");
            p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();
            Need(p.points.Residency.PointResidentCount>0&&p.instances.Visible.Count>0&&p.meshes.LastRenderedDraws>0,"Original spatial geometry GPU draws missing");
            return new JObject{["label"]=label,["local"]=local,["host_hello"]=session.Hello!=null,["scene_revision"]=session.PresentationSceneRevision,["presented_revision"]=session.PresentedRevision,["cursor"]=session.Timeline.Current.t.ToString(),["camera_blob"]=imageId.ToString(),["camera_gpu_texture_and_plane"]=true,["mesh_draws"]=p.meshes.LastRenderedDraws,["point_resident_count"]=p.points.Residency.PointResidentCount,["instances"]=p.instances.Visible.Count,["local_manifest"]=local?go2.ManifestIdentity:null};
        }
        void LateUpdate()
        {
            if(finished)return;
            try
            {
                lifetime.Token.ThrowIfCancellationRequested();double now=Time.realtimeSinceStartupAsDouble;
                Need(now-started<240&&now-stageStarted<90,"Host replay smoke bounded deadline");
                if(now>=nextReport){nextReport=now+2;Write("running");}
                if(operation!=null){if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();operation=null;}
                if(presenter.ConnectionWizard==null||presenter.points?.Residency==null)return;
                Need(string.IsNullOrEmpty(presenter.PresentationError),"Production presenter reported an error");
                if(stage==0)
                {
                    go2=presenter.BundledRecordings.Single(e=>e.Id=="go2-moving");presenter.ConnectionWizard.ShowLocalLibrary();
                    operation=OpenLocalSource();Next(1);return;
                }
                if(stage==2)
                {
                    if(!presenter.Ready||presenter.Session?.IsLocal!=false||presenter.Session.Hello==null)return;
                    Need(presenter.Session.Timelines.Any(t=>t.name=="log_time"),"Pinned host original log_time missing");
                    clipStart=presenter.Session.Timelines.Single(t=>t.name=="log_time").Bounds.Start;
                    operation=presenter.Session.SeekAsync("log_time",clipStart,lifetime.Token,false);Next(3);return;
                }
                // Active host playback is observed before the paused/settled gate.
                if(stage==5)
                {
                    var session=presenter.Session;Need(!session.IsLocal&&session.Hello!=null,"Host play lost pinned network session");
                    if(session.Timeline.Current.mode=="playing")
                    {
                        playUploads+=Math.Max(0,presenter.images.CompletedUploadCount-uploadPrevious);
                        var camera=session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&e.view_id==0&&(string)e.Parameters["entity_path"]=="/world/color_image");
                        if(camera!=null&&presenter.images.TryPresented(camera.Key,out var id,out var resource,out var shown)&&resource.Texture.IsCreated()&&presenter.images.PlaneVisible(shown))
                        {
                            cameras.Add(id);
                            // Streaming geometry can advance again before a whole-scene
                            // presentation barrier settles. Measure the source timestamp
                            // bound to the completed camera texture, not a newer scene.
                            Need(shown.Parameters["sample_time"]?.Type==JTokenType.Integer,"Presented camera source timestamp missing");
                            playCursor=Math.Max(playCursor,shown.Parameters.Value<long>("sample_time"));
                        }
                    }
                    uploadPrevious=presenter.images.CompletedUploadCount;
                    if(playCursor<clipStart+3000000000L||cameras.Count<2||playUploads<2)return;
                    phases.Add(new JObject{["label"]="host_play",["source_elapsed_seconds"]=(playCursor-clipStart)/1e9,["cursor_proof"]="completed_camera_snapshot.sample_time",["wall_elapsed_seconds"]=now-playStarted,["requested_speed"]=1,["actual_speed"]=session.Timeline.Current.speed,["presented_camera_identities"]=cameras.Count,["completed_image_uploads"]=playUploads,["real_time_performance_claim"]=false});
                    operation=session.SetPlayingAsync(false,lifetime.Token);Next(6);return;
                }
                if(!Settled()||++stable<4)return;
                if(stage==1)
                {
                    presenter.ConnectionWizard.CloseMenu();phases.Add(Proof(true,"local_before"));
                    operation=presenter.ConnectVerifiedAsync(credentials,lifetime.Token);credentials=null;Next(2);return;
                }
                if(stage==3)
                {
                    if(presenter.Session.Timeline.Current.t!=clipStart||!presenter.Session.Scene.MatchesCursor("log_time",clipStart))return;
                    phases.Add(Proof(false,"host_seek_exact"));operation=presenter.Session.SetSpeedAsync(1,lifetime.Token);Next(4);return;
                }
                if(stage==4)
                {
                    if(Math.Abs(presenter.Session.Timeline.Current.speed-1)>.0001)return;
                    presenter.ConnectionWizard.CloseMenu();cameras.Clear();playUploads=0;playCursor=clipStart;uploadPrevious=presenter.images.CompletedUploadCount;playStarted=now;
                    operation=presenter.Session.SetPlayingAsync(true,lifetime.Token);Next(5);return;
                }
                if(stage==6)
                {
                    if(presenter.Session.Timeline.Current.mode!="paused")return;phases.Add(Proof(false,"host_paused"));
                    operation=OpenLocalSource();Next(7);return;
                }
                if(stage==7)
                {
                    phases.Add(Proof(true,"local_return"));presenter.ShowMainMenu();Need(presenter.ConnectionWizard.Page=="home"&&presenter.ConnectionWizard.Interactive,"Home navigation unavailable after local return");
                    finished=true;Write("passed");Debug.Log("RERUN_XR_HOST_REPLAY_SMOKE_PASS local_host_play_local_home");enabled=false;
                }
            }
            catch(Exception error)
            {
                finished=true;lifetime?.Cancel();try{Write("failed",error);}finally{Debug.LogError("RERUN_XR_HOST_REPLAY_SMOKE_FAILED stage="+stage);enabled=false;}
            }
        }
        async Task OpenLocalSource()
        {
            await presenter.OpenBundledRecordingAsync(go2,lifetime.Token);
            presenter.CancelOpeningAutoplay();presenter.DiscardMenuPlaybackResume();presenter.Onboarding?.CancelSampleIntroduction();
            await presenter.Session.SetPlayingAsync(false,lifetime.Token);
            var timeline=presenter.Session.ActiveTimeline;
            await presenter.Session.SeekAsync(timeline.name,timeline.Bounds.AtFraction(.03),lifetime.Token,false);
        }
        void OnDestroy(){credentials=null;lifetime?.Cancel();lifetime?.Dispose();}
#endif
    }
}
