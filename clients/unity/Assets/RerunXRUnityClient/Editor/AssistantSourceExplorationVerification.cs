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
        static Task operation;static PreferenceVerificationScope preferences;
        static readonly JArray results=new JArray();static string current;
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
                File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["scope"]="Production Unity source-bound tool and renderer/speech routes across six genuine local recordings",["recordings"]=results,["model_calls"]=0,["cloud_speech_calls"]=0,["hardware_verified"]=false}.ToString());
                SessionState.SetBool(Key,false);preferences?.Dispose();Debug.Log("RERUN_XR_ASSISTANT_SOURCE_EXPLORATION_PASS "+Output);EditorApplication.Exit(0);
            }catch(Exception error){
                SessionState.SetBool(Key,false);preferences?.Dispose();File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["recording"]=current,["completed_recordings"]=results,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async Task Until(Func<bool> ready,string reason,int seconds=60){var end=DateTime.UtcNow.AddSeconds(seconds);while(!ready()){Need(DateTime.UtcNow<end,reason);await Task.Delay(20);}}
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
            if(p.Onboarding.Running)p.Onboarding.Skip();await Until(()=>!p.Onboarding.Running&&!p.Onboarding.Closing,"tutorial did not close");
            var entries=new[]{("go2-moving","/world/prior_map"),("ur5-hanoi","/world/cameras/side/depth"),("nuscenes","/world/lidar/static"),("hocap","/world/workbench/annotations/hands/right/joints"),("openneuro-mri","/mri/t1"),("mast3r-slam","/world/keyframes/keyframe-0/pointcloud")};
            foreach(var entry in entries){
                current=entry.Item1;var example=p.BundledRecordings.Single(row=>row.Id==current);await p.OpenBundledRecordingAsync(example,CancellationToken.None);
                await Until(()=>p.Ready&&p.motion.ContentReady,"source did not become resident");p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();p.Show();p.ConnectionWizard.CloseMenu();
                await p.Session.SetPlayingAsync(false,CancellationToken.None);p.AssistantNarrator.UserInteraction();
                await Until(()=>p.OpeningComplete&&!p.motion.MenuSuspended&&p.motion.MenuVisibility>=.999f&&p.GetComponent<AssistantAgentBridge>()?.RecordingReady==true&&Tools(p)!=null,"source/assistant did not settle");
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
                results.Add(new JObject{["id"]=current,["manifest_sha256"]=p.LocalPackageIdentity,["source_ref"]=reference,["guide_topics"]=((JArray)guide["topics"]).Count,["initial_show_receipt"]=show,["highlight_receipt"]=highlight,["authored_narration_receipt"]=narration,["hide_receipt"]=hide,["restore_receipt"]=restore,["clipped_receipt"]=clipped,["menu_receipt"]=menu,["physical_headset_verified"]=false});
            }
        }
    }
}
#endif
