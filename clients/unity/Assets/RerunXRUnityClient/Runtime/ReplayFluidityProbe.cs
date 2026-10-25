using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in development verification using production source/control/render paths.</summary>
    [DefaultExecutionOrder(10000)]
    public sealed class ReplayFluidityProbe : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        WorkspacePresenter presenter;
        public string PackagePath, Output, HostCode;
        long rangeStart,rangeEnd;long[] sourceBoundaries=Array.Empty<long>();bool stopRequested;
        public bool Finished {get;private set;}
        public Exception Failure {get;private set;}
        Task work;
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        readonly JArray phases=new JArray(), frames=new JArray();
        readonly HashSet<ulong> cameras=new HashSet<ulong>();
        double[] rates={1,1,1,1,.5,2,3,5,10};
        Dictionary<string,int> fixedClassRates;
        bool configured,profileUnchanged=true;long observedRevision=-1,coalescedStart;ulong observedImage;double pauseLatency;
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
            double.TryParse(intent.Call<string>("getStringExtra","rerun_xr_fluidity_rate"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var selected);
            var p=FindFirstObjectByType<WorkspacePresenter>();
            if(p!=null){var probe=p.gameObject.AddComponent<ReplayFluidityProbe>();probe.Output=Path.Combine(Application.persistentDataPath,"replay-fluidity.json");probe.HostCode=intent.Call<string>("getStringExtra","rerun_xr_fluidity_host_code");if(PlaybackRates.IsSupported(selected)){probe.rates=new[]{1d,selected};probe.configured=true;}}
#endif
        }
        sealed class ProbeFailure:Exception{public ProbeFailure(string reason):base(reason){}}
        void Need(bool value,string reason){if(!value)throw new ProbeFailure(reason);}
        void Write(string result)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Output));
            File.WriteAllText(Output,new JObject{["result"]=result,["phase"]=phase,["stage"]=stage,["phases"]=phases,
                ["schema"]=3,["observation_phase"]="LateUpdate after renderer presentation",["backend"]=string.IsNullOrEmpty(HostCode)?"local":"host",["correctness_result"]=result=="completed"?"passed":result,["performance_result"]="pending_source_comparison",["pause_latency_ms"]=pauseLatency,["error"]=Failure==null?null:Failure is ProbeFailure?Failure.Message:Failure.GetType().Name,["local"]=presenter?.Session?.LocalReplayDiagnostics,
                ["cursor"]=presenter?.Session?.Timeline.Current.t.ToString(),["scene_cursor"]=presenter?.Session?.Scene.Cursor?.ToString(),["loading"]=presenter?.Loading,["status"]=presenter?.Status,["hardware_verified"]=false,["class_rates"]=fixedClassRates==null?null:JObject.FromObject(fixedClassRates),["profile_unchanged"]=profileUnchanged}.ToString());
        }
        bool CoversCursor()=>presenter.Session.IsLocal?presenter.Session.LocalPresentationCoversCursor:presenter.TimelinePresentedCursor==presenter.Session.Timeline.Current.t&&presenter.Session.PresentedRevision==presenter.Session.SceneRevision;
        bool Settled()=>presenter.Ready&&!presenter.Loading&&presenter.Session!=null&&CoversCursor();
        bool FrontLagging()
        {
            var session=presenter.Session;
            if(session.IsLocal)return !session.LocalPresentationCoversCursor;
            if(!presenter.TimelinePresentedCursor.HasValue)return true;
            var camera=session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/color_image");
            if(camera!=null&&(!presenter.images.TryPresented(camera.Key,out var image,out _,out _)||!camera.blob_ids.Contains(image)))return true;
            long front=presenter.TimelinePresentedCursor.Value;
            int next=Array.BinarySearch(sourceBoundaries,front);next=next>=0?next+1:~next;
            return next<sourceBoundaries.Length&&session.Timeline.Current.t>=sourceBoundaries[next];
        }
        async Task OpenSource()
        {
            if(string.IsNullOrEmpty(PackagePath))await presenter.OpenBundledRecordingAsync(presenter.BundledRecordings.Single(e=>e.Id=="go2-moving"),lifetime.Token);
            else await presenter.OpenLocalPackageAsync(PackagePath,lifetime.Token,true);
            var bounds=presenter.Session.Timelines.Single(t=>t.name=="log_time").Bounds;rangeStart=bounds.Start;rangeEnd=bounds.End;
            var path=string.IsNullOrEmpty(PackagePath)?Path.Combine(Application.persistentDataPath,"BundledRecordings","go2-moving",presenter.LocalPackageIdentity):PackagePath;
            byte[] manifestBytes=File.ReadAllBytes(Path.Combine(path,"manifest.json"));var json=JObject.Parse(System.Text.Encoding.UTF8.GetString(manifestBytes));
            var manifest=new PackageManifest(manifestBytes,new HashSet<string>(((JArray)json["required_features"]).Values<string>()));
            using(var store=new LocalPackageStore(path,manifest))
            {
                var directory=manifest.Files.Values.Single(f=>f.Path=="timelines/0000/directory.json");
                var reader=await PackageTimelineReader.OpenAsync(store,directory.Id,lifetime.Token);
                var times=new List<long>();long cursor=rangeStart;
                while(true){var next=await reader.NextTransitionAsync(cursor,lifetime.Token);if(!next.HasValue)break;Need(next.Value>cursor&&times.Count<65536,"Invalid source cadence index");cursor=next.Value;times.Add(cursor);}
                sourceBoundaries=times.ToArray();
            }
            if(!string.IsNullOrEmpty(HostCode))await presenter.ConnectVerifiedAsync(ConnectionCredentials.Parse(HostCode),lifetime.Token);
        }
        void LateUpdate()
        {
            if(Finished)return;
            if(!configured)
            {
                configured=true;
                if(double.TryParse(Environment.GetEnvironmentVariable("RERUN_XR_FLUIDITY_RATE"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var onlyRate)&&PlaybackRates.IsSupported(onlyRate))rates=new[]{1d,onlyRate};
                else if(Environment.GetEnvironmentVariable("RERUN_XR_FLUIDITY_ONLY")=="1")rates=new[]{1d,1d};
            }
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
                    work=OpenSource();
                    stage=1;return;
                }
                if(stage==1)
                {
                    if(!Settled()||++stable<3)return;
                    presenter.ConnectionWizard.CloseMenu();
                    first=rangeStart;end=rangeEnd;
                    work=presenter.Session.SeekAsync(presenter.Session.ActiveTimeline.name,first,lifetime.Token,false);stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    if(!Settled()||++stable<3)return;
                    if(presenter.Session.Scene.Cursor!=first||presenter.Session.Timeline.Current.t!=first)return;
                    work=presenter.Session.SetSpeedAsync(rates[phase],lifetime.Token);stage=3;return;
                }
                if(stage==3)
                {
                    fixedClassRates??=presenter.Session.Scene.ClassRates.ToDictionary(pair=>pair.Key,pair=>pair.Value);
                    began=sampled=Time.realtimeSinceStartupAsDouble;buffered=clockEnded=0;maxFuture=0;
                    deadline=began+(end-first)/1e9/rates[phase]+90;
                    uploadStart=presenter.images.CompletedUploadCount;uploads=0;cameras.Clear();frames.Clear();sawPlaying=false;stopRequested=false;observedRevision=-1;observedImage=0;coalescedStart=presenter.Session.LocalReplayDiagnostics.Value<long>("coalesced_presentations");
                    ReplayTrace.Enable(true);work=presenter.Session.SetPlayingAsync(true,lifetime.Token);stage=4;Write("running");return;
                }
                if(stage==4)
                {
                    var session=presenter.Session;double now=Time.realtimeSinceStartupAsDouble;
                    profileUnchanged=session.Scene.ClassRates.Count==fixedClassRates.Count&&fixedClassRates.All(pair=>session.Scene.ClassRates.TryGetValue(pair.Key,out var value)&&value==pair.Value);
                    Need(profileUnchanged,"Replay profile rates changed during measurement");
                    if(FrontLagging())buffered+=now-sampled;sampled=now;
                    if(session.Timeline.Current.mode=="playing")sawPlaying=true;
                    maxFuture=Math.Max(maxFuture,session.LocalReplayDiagnostics.Value<int>("future_states"));
                    Need(maxFuture<=2&&session.Blobs.Bytes<=session.BlobBudgetBytes&&presenter.images.StagingBytes<=16L*1024*1024,"Replay queue or memory bound exceeded");
                    var camera=session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/color_image");
                    if(camera!=null&&presenter.images.TryPresented(camera.Key,out var id,out var resource,out var shown)&&resource.Texture.IsCreated()&&presenter.images.PlaneVisible(shown)&&((string)shown.Parameters["entity_path"])=="/world/color_image"&&(!session.IsLocal||camera.blob_ids.Contains(id))&&(observedRevision!=session.PresentedRevision||observedImage!=id))
                        {observedRevision=session.PresentedRevision;observedImage=id;cameras.Add(id);Need(frames.Count<10000,"Presentation trace exceeded its bounded phase allowance");
                        frames.Add(new JObject{["wall_seconds"]=now-began,["clock_cursor"]=session.Timeline.Current.t.ToString(),["presented_scene_cursor"]=(session.IsLocal?session.Scene.Cursor:presenter.TimelinePresentedCursor)?.ToString(),["camera_query_sample_time"]=shown.Parameters["sample_time"]?.ToString(),["blob"]=id.ToString()});}
                    uploads=presenter.images.CompletedUploadCount-uploadStart;
                    if(session.Timeline.Current.t>=end&&clockEnded==0)clockEnded=now-began;
                    Need(string.IsNullOrEmpty(session.PlaybackDiagnostic),"Host paused: "+session.PlaybackDiagnostic);
                    if(!session.IsLocal&&session.Timeline.Current.t>=end&&!stopRequested){stopRequested=true;work=session.SeekAsync("log_time",end,lifetime.Token,false);return;}
                    if(session.Timeline.Current.t<end||!CoversCursor()||presenter.Loading)return;
                    Need(sawPlaying&&(!session.IsLocal||!session.LocalPlayingIntent)&&session.Timeline.Current.mode=="paused","Finite playback did not settle paused");
                    phases.Add(new JObject{["label"]=phase==0?"warmup":"full_interval",["warmup"]=phase==0,["requested_speed"]=rates[phase],["start_cursor"]=first.ToString(),["end_cursor"]=end.ToString(),["source_seconds"]=(end-first)/1e9,
                        ["clock_wall_seconds"]=clockEnded,["wall_seconds"]=now-began,["buffering_seconds"]=buffered,["presented_camera_identities"]=cameras.Count,["completed_image_uploads"]=uploads,
                        ["max_future_states"]=maxFuture,["coalesced_presentations"]=session.LocalReplayDiagnostics.Value<long>("coalesced_presentations")-coalescedStart,["frames"]=frames.DeepClone()});
                    Write("running");phase++;stable=0;
                    if(phase<rates.Length){stage=1;deadline=now+90;return;}
                    stage=5;deadline=now+60;work=PauseSeekAndRestart();return;
                }
                if(stage==5)
                {
                    if(!Settled())return;
                    Need(presenter.Session.Scene.Cursor==rangeStart&&(!presenter.Session.IsLocal||!presenter.Session.LocalPlayingIntent),"Exact reset retained obsolete future work");
                    Finished=true;Write("completed");
                }
            }
            catch(Exception error){Failure=error;Finished=true;lifetime.Cancel();Write("failed");Debug.LogException(error);}
        }
        async Task PauseSeekAndRestart()
        {
            await presenter.Session.SetPlayingAsync(true,lifetime.Token);
            double restartDeadline=Time.realtimeSinceStartupAsDouble+10;
            while(presenter.Session.Timeline.Current.mode!="playing")
            {Need(Time.realtimeSinceStartupAsDouble<restartDeadline,"Restart failed to admit its first coherent front");await Task.Delay(10,lifetime.Token);}
            await Task.Delay(150,lifetime.Token);
            double pauseStarted=Time.realtimeSinceStartupAsDouble;
            await presenter.Session.SetPlayingAsync(false,lifetime.Token);
            pauseLatency=(Time.realtimeSinceStartupAsDouble-pauseStarted)*1000;
            while(presenter.Session.Timeline.Current.mode!="paused")
            {Need(Time.realtimeSinceStartupAsDouble-pauseStarted<2,"Pause acknowledgement deadline");await Task.Delay(5,lifetime.Token);}
            pauseLatency=(Time.realtimeSinceStartupAsDouble-pauseStarted)*1000;
            Need(!presenter.Session.IsLocal||!presenter.Session.LocalPlayingIntent,"Pause did not acknowledge coherent front");
            if(!presenter.Session.IsLocal)
            {
                // Host acknowledgement precedes the final paused scene's GPU readiness.
                // Drain that exact target before checking that obsolete work stays retired.
                double settledDeadline=Time.realtimeSinceStartupAsDouble+30;
                while(!Settled()){Need(Time.realtimeSinceStartupAsDouble<settledDeadline,"Paused host target failed to settle");await Task.Delay(10,lifetime.Token);}
            }
            long pausedRevision=presenter.Session.PresentedRevision;
            await Task.Delay(100,lifetime.Token);
            Need(presenter.Session.PresentedRevision==pausedRevision,"Obsolete future presented after Pause");
            await presenter.Session.SeekAsync(presenter.Session.ActiveTimeline.name,rangeStart,lifetime.Token,false);
        }
        void OnDestroy(){lifetime.Cancel();lifetime.Dispose();}
#endif
    }
}
