#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Real production local-query, visibility, highlight and authored-speech routes.
    /// No model/provider request, emulator, synthetic recording or physical-headset claim.</summary>
    [InitializeOnLoad] public static class AssistantSourceExplorationVerification
    {
        const string Key="rerunxr.assistant.source.exploration";
        const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
        static Task operation;static PreferenceVerificationScope preferences;static AssistantSourceAudioPump audioPump;
        static readonly JArray results=new JArray();static string current;static JArray admissionTransitions=new JArray();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"assistant-exploration");
        static AssistantSourceExplorationVerification(){EditorApplication.update+=Update;}
        public static void Run(){
            Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");
            preferences=new PreferenceVerificationScope();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(18).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Update(){
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Key+"deadline","0")),"qualification deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.AssistantNarrator==null)return;
                if(operation==null)operation=Qualify(p);if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["scope"]="Production Unity source-bound tool and renderer/speech routes across six genuine local recordings",["recordings"]=results,["model_calls"]=0,["cloud_speech_calls"]=0,["offline_dsp_frames"]=audioPump?.RenderedFrames,["offline_dsp_maximum_sample"]=audioPump?.MaximumSample,["hardware_verified"]=false}.ToString());
                SessionState.SetBool(Key,false);preferences?.Dispose();audioPump?.StopCapture();Debug.Log("RERUN_XR_ASSISTANT_SOURCE_EXPLORATION_PASS "+Output);EditorApplication.Exit(0);
            }catch(Exception error){
                SessionState.SetBool(Key,false);preferences?.Dispose();audioPump?.StopCapture();File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["recording"]=current,["completed_recordings"]=results,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
        static JObject Readiness(WorkspacePresenter p){
            var bridge=p.GetComponent<AssistantAgentBridge>();var narrator=p.AssistantNarrator;var state=narrator?.Coordinator.State;
            var local=bridge==null?null:typeof(AssistantAgentBridge).GetField("localQueries",Fields).GetValue(bridge) as AssistantLocalQueryClient;
            var facts=typeof(WorkspacePresenter).GetMethod("AssistantCurrentRecordingFacts",Fields).Invoke(p,null) as AssistantRecordingFacts;
            bool matched=local!=null&&local.TryResolve(facts,out _);
            object Property(string name)=>typeof(WorkspacePresenter).GetProperty(name,Fields)?.GetValue(p);
            return new JObject{["recording"]=current,["ready"]=p.Ready,["loading"]=p.Loading,["opening_complete"]=p.OpeningComplete,["opening_surfaces_ready"]=Property("OpeningSurfacesReady") as bool?,["timeline_reveal_complete"]=Property("TimelineRevealComplete") as bool?,["opening_stable_seconds"]=typeof(WorkspacePresenter).GetField("openingStableSeconds",Fields)?.GetValue(p) as float?,
                ["motion_requested"]=p.motion.requested,["motion_content_ready"]=p.motion.ContentReady,["motion_opening_held"]=p.motion.OpeningHeld,["motion_panels_ready"]=p.motion.PanelsReady,["menu_suspended"]=p.motion.MenuSuspended,["menu_visibility"]=p.motion.MenuVisibility,["workspace_visibility"]=p.motion.Visibility.ToString(),["tutorial_running"]=p.Onboarding.Running,["tutorial_closing"]=p.Onboarding.Closing,["tutorial_step"]=p.Onboarding.Step.ToString(),
                ["bridge_present"]=bridge!=null,["recording_ready"]=bridge?.RecordingReady??false,["tools_present"]=bridge!=null&&Tools(p)!=null,["local_queries_present"]=local!=null,["local_registry_matches_actual_source"]=matched,["actual_recording_facts"]=facts?.ToJson(),["coordinator_recording"]=state?.Recording?.ToJson(),["coordinator_phase"]=narrator?.Coordinator.Phase.ToString(),["admission_transitions"]=admissionTransitions.DeepClone(),["active_speech_id"]=state?.ActiveSpeech?.Id,["active_speech_source"]=state?.ActiveSpeech?.Source.ToString(),["model_pending"]=state?.ModelPending??false,["last_error"]=state?.LastError,
                ["windows"]=new JArray(PanelWindowController.Windows.Where(window=>window!=null&&window.Target!=null&&window.Target.gameObject.activeInHierarchy).Select(window=>new JObject{["title"]=window.Title,["closed"]=window.Closed,["minimized"]=window.Minimized,["visibility"]=window.Target.GetComponent<MotionSystem>()?.Visibility.ToString(),["requested"]=window.Target.GetComponent<MotionSystem>()?.requested}))};
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async Task Until(Func<bool> ready,string reason,int seconds=60,Func<JObject> diagnostics=null){var end=DateTime.UtcNow.AddSeconds(seconds);var next=DateTime.MinValue;while(!ready()){if(diagnostics!=null&&DateTime.UtcNow>=next){File.WriteAllText(Path.Combine(Output,"readiness.json"),diagnostics().ToString());next=DateTime.UtcNow.AddSeconds(1);}Need(DateTime.UtcNow<end,reason+(diagnostics==null?"":"; see readiness.json"));await Task.Delay(20);}}
        static AssistantToolCatalog Tools(WorkspacePresenter p)=>typeof(AssistantAgentBridge).GetField("tools",Fields).GetValue(p.GetComponent<AssistantAgentBridge>()) as AssistantToolCatalog;
        static bool Presented(WorkspacePresenter p,uint entity){var args=new object[]{entity,default(Bounds),null};return (bool)typeof(WorkspacePresenter).GetMethod("TryAssistantPresentedSource",Fields).Invoke(p,args);}
        static bool SpatialPresented(WorkspacePresenter p)=>(bool)typeof(WorkspacePresenter).GetProperty("AssistantHasPresentedSpatialContent",Fields).GetValue(p);
        static async Task<JObject> Tool(WorkspacePresenter p,string name,JObject arguments,bool success=true){
            var result=await Tools(p).ExecuteAsync(p.AssistantNarrator.Coordinator,p.AssistantNarrator.Coordinator.Stamp,name,arguments,CancellationToken.None);
            Need(result.Succeeded==success,name+" unexpected result: "+result.Content);return (JObject)result.Content;
        }
        static void Capture(WorkspacePresenter p,string filename){
            var camera=p.view;var previous=camera.targetTexture;var active=RenderTexture.active;var target=new RenderTexture(960,640,24);var image=new Texture2D(960,640,TextureFormat.RGB24,false);
            try{camera.targetTexture=target;p.RenderForReview();camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,960,640),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,filename),image.EncodeToPNG());}
            finally{camera.targetTexture=previous;RenderTexture.active=active;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(image);}
        }
        static async Task Qualify(WorkspacePresenter p){
            audioPump=p.gameObject.AddComponent<AssistantSourceAudioPump>();audioPump.StartCapture();
            if(p.Onboarding.Running)p.Onboarding.Skip();await Until(()=>!p.Onboarding.Running&&!p.Onboarding.Closing,"tutorial did not close");
            p.AssistantNarrator.Coordinator.Changed+=snapshot=>{
                if(admissionTransitions.Count>=64||snapshot.Recording?.SemanticReady==true)return;
                string store=(string)p.Session?.Recording?["store_id"];bool clock=!string.IsNullOrEmpty(p.Session?.Timeline.Current.timeline);
                admissionTransitions.Add(new JObject{["recording"]=current,["provider_generation"]=p.Session?.SourceGeneration,["assistant_generation"]=snapshot.Stamp.SourceGeneration,["store_available"]=!string.IsNullOrEmpty(store),["clock_available"]=clock,["coordinator_recording_available"]=snapshot.Recording!=null,["phase"]=p.AssistantNarrator.Coordinator.Phase.ToString()});
            };
            var entries=new[]{("go2-moving","/world/prior_map"),("ur5-hanoi","/world/cameras/side/depth"),("nuscenes","/world/lidar/static"),("hocap","/world/workbench/annotations/hands/right/joints"),("openneuro-mri","/mri/t1"),("mast3r-slam","/world/keyframes/keyframe-0/pointcloud")};
            foreach(var entry in entries){
                current=entry.Item1;admissionTransitions=new JArray();var example=p.BundledRecordings.Single(row=>row.Id==current);await p.OpenBundledRecordingAsync(example,CancellationToken.None);
                await Until(()=>p.Ready&&p.motion.ContentReady,"source did not become resident");p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();p.Show();p.ConnectionWizard.CloseMenu();
                await p.Session.SetPlayingAsync(false,CancellationToken.None);p.AssistantNarrator.UserInteraction();
                await Until(()=>p.OpeningComplete&&!p.motion.MenuSuspended&&p.motion.MenuVisibility>=.999f,"source surfaces did not settle",diagnostics:()=>Readiness(p));
                await Until(()=>p.GetComponent<AssistantAgentBridge>()?.RecordingReady==true&&Tools(p)!=null,"assistant local source binding did not settle",diagnostics:()=>Readiness(p));
                var admitted=p.AssistantNarrator.Coordinator.State.Recording;
                Need(admitted!=null&&admitted.SemanticReady&&admitted.StoreId==(string)p.Session.Recording["store_id"],"local source admission did not bind actual available recording facts");
                var delayed=admissionTransitions.OfType<JObject>().FirstOrDefault(row=>(bool?)row["store_available"]==true&&(bool?)row["clock_available"]==false&&(bool?)row["coordinator_recording_available"]==false&&(long?)row["provider_generation"]==p.Session.SourceGeneration);
                if(delayed!=null)Need(p.AssistantNarrator.Coordinator.Stamp.SourceGeneration>(long)delayed["assistant_generation"],"facts arriving after the initial source clock did not pass the narrator-owned source admission fence");
                var guide=await Tool(p,"xr_recording_guide",new JObject());
                Need((string)guide["example_id"]==current&&((JArray)guide["topics"]).Count>=2,"source guide missing");
                var catalogue=await Tool(p,"xr_catalog",new JObject());var source=((JArray)catalogue["entities"]).OfType<JObject>().Single(row=>(string)row["path"]==entry.Item2);string reference=(string)source["ref"];uint entity=(uint)source["entity_idx"];
                if(current=="go2-moving"){
                    var live=((JArray)catalogue["entities"]).OfType<JObject>().Single(row=>(string)row["path"]=="/world/instantaneous_lidar");
                    var runtime=((JArray)guide["topics"]).OfType<JObject>().SelectMany(topic=>(JArray)topic["runtime_sources"]).FirstOrDefault(row=>(string)row["ref"]==(string)live["ref"]);
                    Need(runtime!=null&&(bool?)runtime["state"]?["actionable"]==true,"later temporal LiDAR was omitted by initial-snapshot guide discovery");
                }
                var show=await Tool(p,"xr_set_source_visibility",new JObject{["ref"]=reference,["visible"]=true});
                await Until(()=>Presented(p,entity),"real source had no completed visible renderer witness");
                var highlight=await Tool(p,"xr_highlight_source",new JObject{["ref"]=reference});Need((bool?)highlight["presented"]==true,"highlight lacked actual presentation receipt");
                Capture(p,current+"-shown.png");
                p.AssistantNarrator.UserInteraction();await Task.Delay(350);
                long speechBefore=p.AssistantNarrator.AgentResponseCompletionReceipt;
                var narration=await Tool(p,"xr_narrate_focus",new JObject{["ref"]=reference,["text"]=AuthoredNarrationCatalogue.Current.Get("example.local.title").Text});
                Need((bool?)narration["completed"]==true&&p.AssistantNarrator.AgentResponseCompletionReceipt>speechBefore,"real authored narration did not finish after source focus");
                var hide=await Tool(p,"xr_set_source_visibility",new JObject{["ref"]=reference,["visible"]=false});Need((bool?)hide["presented"]==true&&!Presented(p,entity),"hide receipt preceded actual source retirement");
                Capture(p,current+"-hidden.png");
                var restore=await Tool(p,"xr_set_source_visibility",new JObject{["ref"]=reference,["visible"]=true});Need((bool?)restore["presented"]==true&&(bool?)restore["evidence"]?["source_content_presented"]==true,"restore did not confirm actual source rendering");
                var spatial=p.SpatialPresentation;var offset=spatial.ContentOffset;float yaw=spatial.ContentYaw;bool pinned=spatial.SubjectPinned;bool reduced=p.motion.reducedMotion;
                spatial.SetSubjectPin(false);p.motion.SetReducedMotion(true);spatial.SetContentPose(new Vector3(10000,0,10000),yaw);await Task.Delay(250);
                Need(!Presented(p,entity)&&!SpatialPresented(p),"fully cylinder-clipped data was treated as presented because unrelated panels were visible");
                var clipped=await Tool(p,"xr_set_source_visibility",new JObject{["ref"]=reference,["visible"]=true});Need((string)clipped["status"]=="Applied"&&(bool?)clipped["presented"]==false,"clipped source falsely reported Presented");
                await Tool(p,"xr_narrate_focus",new JObject{["ref"]=reference,["text"]=AuthoredNarrationCatalogue.Current.Get("example.local.title").Text},false);
                spatial.SetContentPose(offset,yaw);spatial.SetSubjectPin(pinned);p.motion.SetReducedMotion(reduced);await Until(()=>Presented(p,entity),"source did not restore after clipped-data probe");
                p.ConnectionWizard.ShowSettings();await Until(()=>p.motion.MenuSuspended&&p.motion.MenuVisibility<.1f,"menu did not suspend content");
                var menu=await Tool(p,"xr_set_source_visibility",new JObject{["ref"]=reference,["visible"]=true});Need((string)menu["status"]=="Applied"&&!Presented(p,entity),"menu suspension falsely proved source rendering");
                p.ConnectionWizard.CloseMenu();await Until(()=>!p.motion.MenuSuspended&&p.motion.MenuVisibility>=.999f&&Presented(p,entity),"source did not restore after menu cycle");
                Capture(p,current+"-restored.png");
                results.Add(new JObject{["id"]=current,["manifest_sha256"]=p.LocalPackageIdentity,["source_ref"]=reference,["guide_topics"]=((JArray)guide["topics"]).Count,["late_clock_admission_observed"]=delayed!=null,["admission_transitions"]=admissionTransitions.DeepClone(),["admitted_recording_facts"]=admitted.ToJson(),["initial_show_receipt"]=show,["highlight_receipt"]=highlight,["authored_narration_receipt"]=narration,["hide_receipt"]=hide,["restore_receipt"]=restore,["clipped_receipt"]=clipped,["menu_receipt"]=menu,["physical_headset_verified"]=false});
            }
            Need(audioPump.RenderedFrames>0&&audioPump.MaximumSample>0,"source narration produced no actual offline DSP samples");
        }
    }
    // Unity batch mode has no hardware audio callback. Drive the real offline DSP,
    // as in AuthoredNarrationVerification; never synthesize player receipts or PCM progress.
    [DefaultExecutionOrder(32500)] public sealed class AssistantSourceAudioPump:MonoBehaviour
    {
        bool started;float previousCaptureDelta;
        public long RenderedFrames{get;private set;}public float MaximumSample{get;private set;}
        public void StartCapture(){previousCaptureDelta=Time.captureDeltaTime;Time.captureDeltaTime=1f/30;started=AudioRenderer.Start();if(!started)throw new InvalidOperationException("Actual Unity offline DSP did not start");}
        void LateUpdate(){if(!started)return;int count=AudioRenderer.GetSampleCountForCaptureFrame();if(count<=0||count>AudioSettings.outputSampleRate)throw new InvalidOperationException("Unbounded offline DSP capture frame");using(var samples=new NativeArray<float>(count*2,Allocator.Temp)){if(!AudioRenderer.Render(samples))throw new InvalidOperationException("Actual Unity offline DSP frame failed");foreach(float sample in samples){if(float.IsNaN(sample)||float.IsInfinity(sample))throw new InvalidOperationException("Nonfinite offline DSP sample");MaximumSample=Mathf.Max(MaximumSample,Mathf.Abs(sample));}}RenderedFrames++;}
        public void StopCapture(){if(!started)return;started=false;AudioRenderer.Stop();Time.captureDeltaTime=previousCaptureDelta;}
        void OnDisable()=>StopCapture();void OnDestroy()=>StopCapture();
    }
}
#endif
