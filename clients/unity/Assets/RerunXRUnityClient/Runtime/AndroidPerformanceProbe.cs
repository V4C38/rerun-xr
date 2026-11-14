using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Explicit development-only benchmark; never enabled by normal launches.</summary>
    public sealed class AndroidPerformanceProbe : MonoBehaviour
    {
        public string Phase {get;private set;}="initializing";
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        WorkspacePresenter owner;
        string onlyRecording;int phaseSeconds=60;bool isolate;
        CancellationTokenSource lifetime=new CancellationTokenSource();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_performance",false))return;
            var owner=FindFirstObjectByType<WorkspacePresenter>();
            if(owner!=null){var probe=owner.gameObject.AddComponent<AndroidPerformanceProbe>();probe.isolate=intent.Call<bool>("getBooleanExtra","rerun_xr_performance_isolate",false);probe.onlyRecording=intent.Call<string>("getStringExtra","rerun_xr_performance_recording");probe.phaseSeconds=Mathf.Clamp(intent.Call<int>("getIntExtra","rerun_xr_performance_seconds",60),10,120);}
        }
        IEnumerator Start()
        {
            owner=GetComponent<WorkspacePresenter>();
            while(owner.ConnectionWizard==null||owner.points?.Residency==null)yield return null;
            yield return new WaitForSecondsRealtime(5);
            owner.Onboarding?.Skip();
            while(owner.Onboarding?.Closing==true)yield return null;
            if(!string.IsNullOrEmpty(onlyRecording)&&!SixRecordingRuntimeProof.Ids.Contains(onlyRecording)){Phase="failed:unknown-recording";yield break;}
            if(isolate&&!string.IsNullOrEmpty(onlyRecording)&&onlyRecording!="openneuro-mri"){Phase="failed:isolation-requires-mri";yield break;}
            foreach(var id in string.IsNullOrEmpty(onlyRecording)?SixRecordingRuntimeProof.Ids.Concat(new[]{SixRecordingRuntimeProof.Ids[0]}):new[]{onlyRecording})
            {
                if(isolate&&id!="openneuro-mri")continue;
                Phase="loading:"+id;
                var entry=owner.BundledRecordings.Single(value=>value.Id==id);
                var task=owner.OpenBundledRecordingAsync(entry,lifetime.Token);
                while(!task.IsCompleted)yield return null;
                if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:"+task.Exception.GetBaseException().GetType().Name;Debug.LogException(task.Exception);yield break;}
                if(task.IsCanceled)yield break;
                double deadline=Time.realtimeSinceStartupAsDouble+180;
                while(!owner.Ready||!owner.motion.ContentReady||owner.Loading){if(Time.realtimeSinceStartupAsDouble>deadline){Phase="failed:readiness:"+id;yield break;}yield return null;}
                owner.CancelOpeningAutoplay();owner.DiscardMenuPlaybackResume();
                owner.Onboarding?.CancelSampleIntroduction();
                while(owner.Onboarding?.Closing==true)yield return null;
                owner.ConnectionWizard.CloseMenu();
                while(owner.ConnectionWizard.PresentationOpen)yield return null;
                yield return null;yield return null;
                task=owner.Session.SetPlayingAsync(false,lifetime.Token);while(!task.IsCompleted)yield return null;
                if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:pause:"+id;yield break;}
                if(!owner.Session.ActiveTimeline.IsNavigation){task=owner.Session.SeekAsync(owner.Session.ActiveTimeline.name,owner.Session.ActiveTimeline.Bounds.AtFraction(.03),lifetime.Token,false);while(!task.IsCompleted)yield return null;if(task.IsFaulted){Phase="failed:initial-seek:"+id;yield break;}while(owner.Loading||!owner.Session.LocalPresentationCoversCursor)yield return null;}
                bool sourceProofPassed=true;try{SixRecordingRuntimeProof.RequirePresentation(owner,id);}catch(Exception error){Debug.LogException(error);Phase="failed:source-proof:"+id;sourceProofPassed=false;}if(!sourceProofPassed)yield break;
                // The startup/tutorial owns normal interaction; explicitly end it for this opt-in benchmark.
                Phase="warmup:"+id;yield return new WaitForSecondsRealtime(15);
                Phase="paused:"+id;yield return new WaitForSecondsRealtime(15);
                if(isolate){
                    Phase="isolation:no-volume";owner.volumes.enabled=false;yield return new WaitForSecondsRealtime(15);
                    owner.volumes.enabled=true;AdaptiveVolumeFeature.DiagnosticSkipComposite=true;Phase="isolation:ray-only";yield return new WaitForSecondsRealtime(15);
                    AdaptiveVolumeFeature.DiagnosticSkipComposite=false;AdaptiveVolumeFeature.DiagnosticSkipRaymarch=true;Phase="isolation:composite-only";yield return new WaitForSecondsRealtime(15);
                    AdaptiveVolumeFeature.DiagnosticSkipRaymarch=false;
                    var panels=owner.TensorPanels.ToArray();foreach(var panel in panels)panel.gameObject.SetActive(false);
                    Phase="isolation:no-tensor";yield return new WaitForSecondsRealtime(15);
                    owner.volumes.enabled=false;Phase="isolation:ui-only";yield return new WaitForSecondsRealtime(15);
                    owner.volumes.enabled=true;foreach(var panel in panels)panel.gameObject.SetActive(true);
                    Phase="completed";yield break;
                }
                var timeline=owner.Session.ActiveTimeline;bool canPlay=!timeline.IsNavigation&&timeline.Bounds.End>timeline.Bounds.Start;
                if(canPlay)
                {
                    task=owner.Session.SetPlayingAsync(true,lifetime.Token);
                    while(!task.IsCompleted)yield return null;
                    if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:play:"+id;yield break;}
                }
                bool soak=id=="go2-moving"&&completedExamples==SixRecordingRuntimeProof.Ids.Length;
                double[] rates=soak?new[]{3d}:!canPlay?new[]{1d}:new[]{1d,3d,5d,10d};
                foreach(double rate in rates){
                if(canPlay){task=owner.Session.SetSpeedAsync(rate,lifetime.Token);while(!task.IsCompleted)yield return null;if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:speed:"+id;yield break;}}
                Phase=(soak?"soak:":!canPlay?"static:":"playback:")+id+":"+rate;
                double end=Time.realtimeSinceStartupAsDouble+(soak?600:phaseSeconds);
                while(Time.realtimeSinceStartupAsDouble<end)
                {
                    if(owner.ActiveExampleId!=id||owner.LocalPackageIdentity!=entry.ManifestIdentity){Phase="failed:source-changed:"+id;yield break;}
                    if(!owner.Loading&&owner.Session.LocalPresentationCoversCursor&&owner.Session.Timeline.Current.mode=="paused"&&canPlay)
                    {
                        task=owner.Session.SeekAsync(timeline.name,timeline.Bounds.Start,lifetime.Token,false);
                        while(!task.IsCompleted)yield return null;
                        if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:seek:"+id;yield break;}
                        task=owner.Session.SetPlayingAsync(true,lifetime.Token);
                        while(!task.IsCompleted)yield return null;
                        if(task.IsFaulted){Debug.LogException(task.Exception);Phase="failed:restart:"+id;yield break;}
                    }
                    yield return null;
                }
                AndroidIntegrationDiagnostics.ExportTrace("performance-trace-"+id+"-"+rate);
                }
                completedExamples++;
            }
            Phase="completed";
        }
        int completedExamples;
        void OnDestroy(){AdaptiveVolumeFeature.DiagnosticSkipComposite=AdaptiveVolumeFeature.DiagnosticSkipRaymarch=false;lifetime.Cancel();lifetime.Dispose();}
#endif
    }
}
