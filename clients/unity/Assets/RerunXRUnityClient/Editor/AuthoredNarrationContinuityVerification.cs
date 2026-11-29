#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual bundled PCM/DSP continuity with scripted UI and lifecycle input; no headset claim.</summary>
    [InitializeOnLoad] public static class AuthoredNarrationContinuityVerification
    {
        const string Key="rerunxr.authored.continuity";static bool started;
        const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        static AuthoredNarrationContinuityVerification(){EditorApplication.update+=Tick;}
        public static void Run(){EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);SessionState.SetBool(Key,true);EditorApplication.isPlaying=true;}
        static void Tick(){if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying||started)return;started=true;_=Verify();}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async Task Until(Func<bool> condition,string reason,double seconds=8){double end=EditorApplication.timeSinceStartup+seconds;while(!condition()){if(EditorApplication.timeSinceStartup>end)throw new TimeoutException(reason);await Task.Yield();}}
        static async Task Delay(double seconds){double end=EditorApplication.timeSinceStartup+seconds;while(EditorApplication.timeSinceStartup<end)await Task.Yield();}
        static async Task Verify()
        {
            var report=new JObject{["scope"]="Actual bundled authored AudioSource PCM start/sample progression in Unity play mode, with scripted passive UI/source/lifecycle/retirement; no microphone/provider/headset claim"};
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??"/Volumes/M2_EXT_1/Development/Builds","authored-narration-continuity");Directory.CreateDirectory(output);
            GameObject root=null;
            try{
                root=new GameObject("Authored continuity production owner");var camera=new GameObject("Continuity listener",typeof(Camera),typeof(AudioListener)).GetComponent<Camera>();camera.transform.SetParent(root.transform);camera.enabled=false;
                var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=ScriptableObject.CreateInstance<RerunTheme>();owner.view=camera;
                var narrator=root.AddComponent<NarratorCoordinator>();typeof(WorkspacePresenter).GetProperty("AssistantNarrator").SetValue(owner,narrator);narrator.Initialize(owner);
                var speech=(LocalSpeechClient)typeof(NarratorCoordinator).GetField("speech",Fields).GetValue(narrator);var line=AuthoredNarrationCatalogue.Current.Get("tour.introduction");
                await Delay(.25);typeof(NarratorCoordinator).GetMethod("OnApplicationFocus",Fields).Invoke(narrator,new object[]{true});narrator.BeginTutorialNarrationRun();string cue="guidance:continuity:run1:step1";
                Need(narrator.TryNarrateTutorialAssistant(cue,line.Text),"Initial actual authored cue was rejected");
                await Until(()=>speech.AuthoredColdStartReceipt==1&&speech.PlaybackFrames>1000,"Authored PCM did not actually start");
                var clip=narrator.VoiceAudioSource.clip;int initial=speech.PlaybackFrames;
                for(int i=0;i<8;i++)narrator.UserInteraction();await Until(()=>speech.PlaybackFrames>initial+500,"Passive UI interrupted authored sample progression");
                Need(speech.AuthoredColdStartReceipt==1&&narrator.VoiceAudioSource.clip==clip,"Passive UI cold-started or replaced PCM owner");
                typeof(NarratorCoordinator).GetMethod("OpenNarrationSource",Fields).Invoke(narrator,new object[]{null});int sourceFrame=speech.PlaybackFrames;
                await Until(()=>speech.PlaybackFrames>sourceFrame+500,"Source stamp rebind stopped UI narration");Need(speech.AuthoredColdStartReceipt==1,"Source stamp rebind cold-started narration");
                typeof(NarratorCoordinator).GetMethod("OnApplicationPause",Fields).Invoke(narrator,new object[]{true});int paused=narrator.VoiceAudioSource.timeSamples;
                await Delay(.2);Need(speech.AuthoredPaused&&Math.Abs(narrator.VoiceAudioSource.timeSamples-paused)<64,"Lifecycle pause lost authored sample offset");
                typeof(NarratorCoordinator).GetMethod("OnApplicationPause",Fields).Invoke(narrator,new object[]{false});
                await Until(()=>speech.PlaybackFrames>paused+500,"Lifecycle resume did not continue at retained sample");
                Need(speech.AuthoredColdStartReceipt==1&&speech.AuthoredResumeReceipt==1&&narrator.VoiceAudioSource.clip==clip,"Lifecycle resume restarted authored PCM");
                narrator.RetireAuthoredNarration(cue,0);await Delay(.2);Need(!narrator.TryNarrateTutorialAssistant(cue,line.Text),"Retired cue cold-started again");Need(speech.AuthoredColdStartReceipt==1,"Retired cue emitted another PCM start");
                narrator.BeginTutorialNarrationRun();Need(narrator.TryNarrateTutorialAssistant("guidance:continuity:run2:step1",line.Text),"Deliberate new tour did not permit replay");
                await Until(()=>speech.AuthoredColdStartReceipt==2,"New tour PCM did not start");narrator.RetireAuthoredNarration(fadeSeconds:0);
                var screen=new GameObject("Menu continuity narrative",typeof(RectTransform)).AddComponent<NarrativeScreen>();screen.transform.SetParent(root.transform);screen.Initialize(camera,owner.theme);screen.ShowAuthored("tour.welcome","Continue",()=>{});long revision=screen.NarrationRevision;string identity=screen.NarrationCueId(revision);screen.SuspendForMenu();Need(screen.ResumeFromMenu()&&screen.NarrationRevision==revision&&screen.NarrationCueId(revision)==identity,"Menu return replaced logical screen cue");screen.HideImmediately();
                report["result"]="passed";report["actual_pcm_cold_starts"]=speech.AuthoredColdStartReceipt;report["actual_authored_resumes"]=speech.AuthoredResumeReceipt;report["first_pcm_frame"]=initial;report["paused_sample_offset"]=paused;report["passive_ui_preserved_pcm"]=true;report["source_rebind_preserved_pcm"]=true;report["retired_cue_replay_blocked"]=true;report["new_tour_replay_allowed"]=true;report["menu_kept_screen_revision"]=true;
            }catch(Exception error){report["result"]="failed";report["error"]=error.ToString();}
            finally{SessionState.SetBool(Key,false);File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());EditorApplication.Exit((string)report["result"]=="passed"?0:1);}
        }
    }
}
#endif
