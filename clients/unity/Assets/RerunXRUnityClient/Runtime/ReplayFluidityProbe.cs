using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in development verification using production source/control/render paths.</summary>
    public sealed class ReplayFluidityProbe : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        WorkspacePresenter presenter;
        public string PackagePath, Output;
        public bool Finished {get;private set;}
        public Exception Failure {get;private set;}
        Task work;
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        readonly JArray phases=new JArray(), frames=new JArray();
        readonly HashSet<ulong> cameras=new HashSet<ulong>();
        readonly double[] rates={1,1,.5,2,3,5,10};
        int stage,phase,stable,maxFuture;
        double began,sampled,buffered,deadline,clockEnded,nextReport;
        long first,end,uploads,uploadStart;
        bool sawPlaying;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_verify_fluidity",false))return;
            var p=FindFirstObjectByType<WorkspacePresenter>();
            if(p!=null)p.gameObject.AddComponent<ReplayFluidityProbe>().Output=Path.Combine(Application.persistentDataPath,"replay-fluidity.json");
#endif
        }
        void Need(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        void Write(string result)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Output));
            File.WriteAllText(Output,new JObject{["result"]=result,["phase"]=phase,["stage"]=stage,["phases"]=phases,
                ["error"]=Failure?.ToString(),["local"]=presenter?.Session?.LocalReplayDiagnostics,
                ["cursor"]=presenter?.Session?.Timeline.Current.t.ToString(),["scene_cursor"]=presenter?.Session?.Scene.Cursor?.ToString(),["loading"]=presenter?.Loading,["status"]=presenter?.Status,["hardware_verified"]=false,["profile_unchanged"]=true}.ToString());
        }
        bool Settled()=>presenter.Ready&&!presenter.Loading&&presenter.Session?.IsLocal==true&&presenter.Session.LocalPresentationCoversCursor;
        void Update()
        {
            if(Finished)return;
            if(stage==0&&phase==0&&double.TryParse(Environment.GetEnvironmentVariable("RERUN_XR_FLUIDITY_RATE"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var onlyRate))
            {var index=Array.IndexOf(rates,onlyRate,1);if(index>=1)phase=index;}
            try
            {
                presenter??=GetComponent<WorkspacePresenter>();
                if(presenter?.ConnectionWizard==null||presenter.points?.Residency==null)return;
                Need(string.IsNullOrEmpty(presenter.PresentationError),presenter.PresentationError);
                if(stage!=0)Need(Time.realtimeSinceStartupAsDouble<deadline,"Fluidity verification deadline at stage "+stage);
                if(stage>0&&Time.realtimeSinceStartupAsDouble>=nextReport){nextReport=Time.realtimeSinceStartupAsDouble+2;Write("running");}
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                if(stage==0)
                {
                    deadline=Time.realtimeSinceStartupAsDouble+180;
                    work=string.IsNullOrEmpty(PackagePath)?presenter.OpenBundledRecordingAsync(presenter.BundledRecordings.Single(e=>e.Id=="go2-moving"),lifetime.Token):presenter.OpenLocalPackageAsync(PackagePath,lifetime.Token,true);
                    stage=1;return;
                }
                if(stage==1)
                {
                    if(!Settled()||++stable<3)return;
                    presenter.ConnectionWizard.CloseMenu();
                    var bounds=presenter.Session.ActiveTimeline.Bounds;
                    first=phase==0?bounds.Start+(bounds.End-bounds.Start)/2:bounds.Start;end=bounds.End;
                    work=presenter.Session.SeekAsync(presenter.Session.ActiveTimeline.name,first,lifetime.Token,false);stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    if(!Settled()||++stable<3)return;
                    Need(presenter.Session.Scene.Cursor==first,"Exact pre-play seek differs");
                    work=presenter.Session.SetSpeedAsync(rates[phase],lifetime.Token);stage=3;return;
                }
                if(stage==3)
                {
                    began=sampled=Time.realtimeSinceStartupAsDouble;buffered=clockEnded=0;maxFuture=0;
                    deadline=began+(end-first)/1e9/rates[phase]+90;
                    uploadStart=presenter.images.CompletedUploadCount;uploads=0;cameras.Clear();frames.Clear();sawPlaying=false;
                    ReplayTrace.Enable(true);work=presenter.Session.SetPlayingAsync(true,lifetime.Token);stage=4;Write("running");return;
                }
                if(stage==4)
                {
                    var session=presenter.Session;double now=Time.realtimeSinceStartupAsDouble;
                    if(session.LocalBuffering)buffered+=now-sampled;sampled=now;
                    if(session.Timeline.Current.mode=="playing")sawPlaying=true;
                    maxFuture=Math.Max(maxFuture,session.LocalReplayDiagnostics.Value<int>("future_states"));
                    Need(maxFuture<=2&&session.Blobs.Bytes<=session.BlobBudgetBytes&&presenter.images.StagingBytes<=16L*1024*1024,"Replay queue or memory bound exceeded");
                    var camera=session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/color_image");
                    if(camera!=null&&presenter.images.TryPresented(camera.Key,out var id,out var resource,out var shown)&&resource.Texture.IsCreated()&&presenter.images.PlaneVisible(shown)&&cameras.Add(id))
                        frames.Add(new JObject{["wall_seconds"]=now-began,["clock_cursor"]=session.Timeline.Current.t.ToString(),["source_cursor"]=shown.Parameters["sample_time"]?.ToString(),["blob"]=id.ToString()});
                    uploads=presenter.images.CompletedUploadCount-uploadStart;
                    if(session.Timeline.Current.t>=end&&clockEnded==0)clockEnded=now-began;
                    if(session.Timeline.Current.t<end||!session.LocalPresentationCoversCursor||presenter.Loading)return;
                    Need(sawPlaying&&!session.LocalPlayingIntent&&session.Timeline.Current.mode=="paused","Finite playback did not settle paused");
                    phases.Add(new JObject{["label"]=phase==0?"comparable_last_15_seconds":"full_interval",["requested_speed"]=rates[phase],["start_cursor"]=first.ToString(),["end_cursor"]=end.ToString(),["source_seconds"]=(end-first)/1e9,
                        ["clock_wall_seconds"]=clockEnded,["wall_seconds"]=now-began,["buffering_seconds"]=buffered,["presented_camera_identities"]=cameras.Count,["completed_image_uploads"]=uploads,
                        ["max_future_states"]=maxFuture,["coalesced_presentations"]=session.LocalReplayDiagnostics["coalesced_presentations"],["frames"]=frames.DeepClone()});
                    Write("running");phase++;stable=0;
                    if(phase<rates.Length&&Environment.GetEnvironmentVariable("RERUN_XR_FLUIDITY_ONLY")!="1"){stage=1;deadline=now+90;return;}
                    stage=5;deadline=now+60;work=PauseSeekAndRestart();return;
                }
                if(stage==5)
                {
                    if(!Settled())return;
                    Need(presenter.Session.Scene.Cursor==presenter.Session.ActiveTimeline.Bounds.Start&&!presenter.Session.LocalPlayingIntent,"Exact reset retained obsolete future work");
                    Finished=true;Write("passed");
                }
            }
            catch(Exception error){Failure=error;Finished=true;lifetime.Cancel();Write("failed");Debug.LogException(error);}
        }
        async Task PauseSeekAndRestart()
        {
            await presenter.Session.SetPlayingAsync(false,lifetime.Token);
            await presenter.Session.SeekAsync(presenter.Session.ActiveTimeline.name,presenter.Session.ActiveTimeline.Bounds.Start,lifetime.Token,false);
        }
        void OnDestroy(){lifetime.Cancel();lifetime.Dispose();}
#endif
    }
}
