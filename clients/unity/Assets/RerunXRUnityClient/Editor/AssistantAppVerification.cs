#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual production app navigation, with scripted tools and no model, microphone or computer.</summary>
    [InitializeOnLoad]public static class AssistantAppVerification
    {
        const string Key="rerunxr.assistant.app.verification";static bool started;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??"/Volumes/M2_EXT_1/Development/Builds/ai-assistant","assistant-qualification/app");
        static AssistantAppVerification(){EditorApplication.update+=Tick;}
        public static void Run(){Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);Directory.CreateDirectory(Output);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();owner.endpoint="ws://127.0.0.1:1/ws";SessionState.SetBool(Key,true);EditorApplication.isPlaying=true;}
        static void Tick(){if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying||started)return;var owner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(owner?.Onboarding==null||owner.AssistantNarrator==null)return;started=true;_=Verify(owner);}
        static void Need(bool value,string description){if(!value)throw new InvalidOperationException(description);}
        static void Capture(Camera camera,string name){var target=new RenderTexture(1440,1080,24);var pixels=new Texture2D(1440,1080,TextureFormat.RGB24,false);var previous=camera.targetTexture;var active=RenderTexture.active;try{camera.targetTexture=target;target.Create();Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1440,1080),0,0);pixels.Apply();File.WriteAllBytes(Path.Combine(Output,name+".png"),pixels.EncodeToPNG());}finally{camera.targetTexture=previous;RenderTexture.active=active;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);}}
        static async Task Verify(WorkspacePresenter owner){
            var report=new JObject{["scope"]="Actual Unity production navigation and render receipts; scripted tool calls, no provider, microphone, paired computer or headset claim"};
            using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try{
                var narrator=owner.AssistantNarrator;
                // Initialization precedes the orb's first rendered entrance frames. Wait
                // for the same readiness gate used by production picking, without bypassing it.
                while(!narrator.SphereInteractionAllowed){cancellation.Token.ThrowIfCancellationRequested();await Task.Yield();}
                Need(!narrator.VoiceActivationAllowed,"Voice activated before tutorial completion");var sphereRay=new Ray(owner.view.transform.position,(narrator.SpherePosition-owner.view.transform.position).normalized);Need(narrator.SphereInteractionAllowed,"Tutorial voice lock incorrectly blocked sphere manipulation");var before=narrator.Coordinator.Stamp;narrator.ActivateVoice();Need(narrator.Coordinator.Stamp.Equals(before)&&!narrator.Coordinator.State.Listening,"Tutorial gate started microphone intent");
                owner.Onboarding.Skip();while(owner.Onboarding.Closing){cancellation.Token.ThrowIfCancellationRequested();await Task.Yield();}Need(narrator.VoiceActivationAllowed,"Skipping tutorial did not unlock voice");
                Need(!owner.Ready&&typeof(WorkspacePresenter).GetProperty("AssistantConnectionTarget",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(owner)==null,"App test accidentally requires a recording or paired computer");
                var type=typeof(WorkspacePresenter).Assembly.GetType("RerunXR.Presentation.AssistantAppActions");var app=(IAssistantAppActions)Activator.CreateInstance(type,owner,narrator);var tools=new AssistantToolCatalog();AssistantAppTools.Register(tools,app);
                var state=app.Information("state");Need((state["actual_state"]?["recordings"] as JArray)?.Count>=4,"App help did not enumerate the bundled examples");
                AssistantStamp Turn(){narrator.InterruptVoice();var stamp=narrator.Coordinator.BeginListening();Need(narrator.Coordinator.TryTranscriptReady(stamp),"Scripted app turn was rejected");return stamp;}
                var recommendation=await tools.ExecuteAsync(narrator.Coordinator,Turn(),"xr_app_recording",new JObject{["action"]="recommend",["recording_id"]=null},cancellation.Token);Need(recommendation.Succeeded&&(bool?)recommendation.Content["opened"]==false&&!owner.Ready,"Suggestion opened a recording");
                type.GetMethod("RememberTurn").Invoke(app,new object[]{"Which example should I try?","The first available example is a suggestion."});narrator.Coordinator.OpenSource(narrator.Coordinator.Stamp.SourceGeneration+1,null);var appContext=(JObject)type.GetMethod("Context").Invoke(app,null);Need((bool?)appContext["active_ui"]?["menu_open"]==owner.ConnectionWizard.PresentationOpen&&(appContext["active_ui"]?["available_recordings"] as JArray)?.Count>=4,"Actual visible menu/catalog missing from model context");Need(appContext["recommended_recording_id"]?.Type==JTokenType.String&&(appContext["conversation"] as JArray)?.Count==1,"Source replacement erased app-level conversation or recommendation context");
                type.GetMethod("BeginTurn").Invoke(app,new object[]{"What is interesting about the current recording?"});var rejected=await tools.ExecuteAsync(narrator.Coordinator,Turn(),"xr_app_recording",new JObject{["action"]="open",["recording_id"]="go2-moving"},cancellation.Token);Need(rejected.Succeeded&&(bool?)rejected.Content["needs_explicit_user_request"]==true&&!owner.Ready,"Model manufactured recording-opening permission");
                var pages=new JArray();foreach(string page in new[]{"home","local-library","settings","connect","close"}){
                    var result=await tools.ExecuteAsync(narrator.Coordinator,Turn(),"xr_app_menu",new JObject{["page"]=page,["host_id"]=null},cancellation.Token);Need(result.Succeeded&&(bool?)result.Content["presented"]==true,"Menu failed actual presentation: "+page);var visibleContext=(JObject)type.GetMethod("Context").Invoke(app,null);Need((bool?)visibleContext["active_ui"]?["menu_open"]==(page!="close"),"Model menu visibility differs from actual UI: "+page);if(page!="close")Need((string)visibleContext["active_ui"]?["menu_page"]==page&&!string.IsNullOrWhiteSpace((string)visibleContext["active_ui"]?["menu_title"]),"Model missed actual menu page/title: "+page);Capture(owner.view,"menu-"+page);pages.Add(page);
                }
                report["result"]="passed";report["menus_presented"]=pages;report["tutorial_gate"]=true;report["recommendation_did_not_open"]=true;report["model_cannot_manufacture_open_intent"]=true;report["without_recording_or_computer"]=true;
            }catch(Exception error){report["result"]="failed";report["error"]=error.ToString();}
            finally{SessionState.SetBool(Key,false);File.WriteAllText(Path.Combine(Output,"verification.json"),report.ToString(Formatting.Indented));EditorApplication.Exit((string)report["result"]=="passed"?0:1);}
        }
    }
}
#endif
