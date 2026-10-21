using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual source replay plus isolated real PlayerPrefs and production panel/settings controls.</summary>
    [InitializeOnLoad]
    public static class PreferenceReplayVerification
    {
        const string Active="rerunxr.settings.verify",Prefix="rerunxr.settings.verify.prefix",Deadline="rerunxr.settings.verify.deadline";
        static readonly List<IDisposable> overrides=new List<IDisposable>();
        static UnityWorkspacePreferenceStore store;static WorkspacePreferences settings;
        static int stage,stable;static bool requesting,installed;
        static string timeline,scope,panelKey,sourceStore;static long target,revision;
        static float savedScale;static Vector2 savedOffset;static Vector3 displacedPosition;
        static int oldPanel;static RerunXRSession originalSession;
        static bool hadMotion,hadHand;static int originalMotion,originalHand;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_SETTINGS_EVIDENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS required"),"preferences");
        static PreferenceReplayVerification(){if(SessionState.GetBool(Active,false))Install();EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
            SessionState.SetString(Prefix,"rerunxr.preference-proof."+Guid.NewGuid().ToString("N")+".");SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString());
            SessionState.SetBool(Active,true);Install();WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);EditorApplication.isPlaying=true;
        }
        static void Install()
        {
            if(installed)return;installed=true;store=new UnityWorkspacePreferenceStore(SessionState.GetString(Prefix,""));settings=new WorkspacePreferences(store);settings.ResetPresentation();overrides.Add(UnityWorkspacePreferences.OverrideForVerification(settings));
            hadMotion=PlayerPrefs.HasKey("rerunxr.reducedMotion");hadHand=PlayerPrefs.HasKey("rerunxr.dominantRight");originalMotion=PlayerPrefs.GetInt("rerunxr.reducedMotion",0);originalHand=PlayerPrefs.GetInt("rerunxr.dominantRight",1);
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static async void Update()
        {
            if(!SessionState.GetBool(Active,false)||requesting||!EditorApplication.isPlaying)return;
            try
            {
                Install();if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Preference replay verification timed out");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;if(p.PresentationError!=null)throw new InvalidOperationException(p.PresentationError);
                if(!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(stage==2){if(ReferenceEquals(p.Session,originalSession))return;stage=3;stable=0;}
                if(stage==0||stage==3)
                {
                    var clock=p.Session.Timelines.FirstOrDefault(t=>t.name=="log_time")??p.Session.ActiveTimeline;timeline=clock.name;target=Math.Max(clock.range[0],clock.range[1]-Math.Min(2_000_000_000L,Math.Max(0,clock.range[1]-clock.range[0])));
                    revision=p.Session.SceneRevision;requesting=true;await p.Session.SendAsync(new{type="time_request",timeline,t=target,mode="paused"},CancellationToken.None);requesting=false;stage++;stable=0;return;
                }
                if(p.Session.Timeline.Current.t!=target||p.Session.SceneRevision<=revision||p.Loading||p.motion.Opacity<.999f)return;if(++stable<15)return;
                if(stage==1)
                {
                    var anchor=FindPanel(p);Need(anchor!=null,"Open the authentic Go2 recording with a visible plot/image panel");scope=PanelMotion.PersistenceScope;panelKey=anchor.PreferenceIdentity;oldPanel=anchor.GetInstanceID();originalSession=p.Session;sourceStore=(string)p.Session.Recording["store_id"];
                    savedScale=Mathf.Min(p.motion.theme.grabMaxScale,p.motion.targetScale*1.2f);p.motion.SetInitialScale(savedScale);p.SaveMapPresentationScale();Need(settings.TryMapScale(scope,out var storedScale)&&storedScale==savedScale,"Production scale save callback failed");
                    var chrome=anchor.GetComponent<RerunPanelChrome>();var center=anchor.transform.TransformPoint(chrome.TitleRect.center);var yaw=Quaternion.Euler(0,p.motion.targetYaw,0);var delta=yaw*Vector3.right*.12f+Vector3.up*.07f;
                    anchor.BeginGrab(center);anchor.UpdateGrab(new Ray(center+delta-anchor.transform.forward*.5f,anchor.transform.forward));anchor.EndGrab();savedOffset=anchor.ArcOffset;Need(savedOffset.sqrMagnitude>.001f,"Production title grab did not move the panel");Need(settings.TryPanelOffset(scope,panelKey,out var stored)&&Math.Abs(stored.X-savedOffset.x)<1e-5&&Math.Abs(stored.Y-savedOffset.y)<1e-5,"Production title release did not persist");
                    var encoded=(store.Read("rerunxr.settings.v1.a")??"")+(store.Read("rerunxr.settings.v1.b")??"");Need(!string.IsNullOrEmpty(encoded)&&!string.IsNullOrEmpty(p.token)&&!encoded.Contains(p.endpoint)&&!encoded.Contains(p.token),"Settings stored connection credentials");
                    // New repository reads actual flushed PlayerPrefs; no in-memory source/panel state is reused.
                    settings=new WorkspacePreferences(store);overrides.Add(UnityWorkspacePreferences.OverrideForVerification(settings));displacedPosition=p.motion.targetPosition+Vector3.right*2;p.motion.SetFullPose(displacedPosition,Quaternion.Euler(0,p.motion.targetYaw,0),savedScale);
                    p.Connect();stage=2;stable=0;return;
                }
                if(stage==4)
                {
                    var anchor=p.GetComponentsInChildren<PanelGrabAnchor>(true).FirstOrDefault(a=>a.PreferenceApplication==scope&&a.PreferenceIdentity==panelKey&&a.GetInstanceID()!=oldPanel);Need(anchor!=null,"Reopened recording did not recreate its source panel");Need(Vector2.Distance(anchor.ArcOffset,savedOffset)<1e-5,"New panel failed real PlayerPrefs restore");Need(Math.Abs(p.motion.targetScale-savedScale)<1e-5,"Recording reopen failed stored map scale");Need(Vector3.Distance(p.motion.targetPosition,displacedPosition)>.5f,"Workspace room position was persisted");Need((string)p.Session.Recording["store_id"]==sourceStore&&p.Session.Timeline.Current.t==target,"Settings changed original source identity/cursor");
                    settings.RememberHost("https://settings-ui.invalid/");p.ShowConnectionWizard();Click(p,"preferences");Need(p.ConnectionWizard.Page=="settings","Settings UI did not open through production pointer");
                    // Local settings must not silently control other linked viewers.
                    requesting=true;
                    Need(p.Session.Links.Available,"XR link capability missing for settings integration");
                    await p.Session.Links.JoinAsync("settings-proof-"+Guid.NewGuid().ToString("N"),false,false,CancellationToken.None);
                    await p.Session.SendAsync(new{type="time_request",speed=.5},CancellationToken.None);
                    var until=DateTime.UtcNow.AddSeconds(30);
                    while(p.Session.Links.Current?.Speed!=.5||p.Session.Timeline.Current.speed!=.5){Need(DateTime.UtcNow<until,"Linked speed did not settle: link="+p.Session.Links.Current?.Speed+", timeline="+p.Session.Timeline.Current.speed+", presentation="+p.PresentationError);await Task.Delay(20);}
                    var linkedRevision=p.Session.Links.Current.Value.Revision;
                    var position=p.motion.targetPosition;Click(p,"reset-current");
                    await Task.Delay(1000);
                    Need(p.Session.Links.Current?.Revision==linkedRevision&&p.Session.Timeline.Current.speed==.5,"Local settings reset rewrote the shared playback clock");
                    requesting=false;Need(Vector3.Distance(position,p.motion.targetPosition)<1e-6,"Reset moved the workspace room position");Need(anchor.ArcOffset==Vector2.zero&&!settings.TryMapScale(scope,out _)&&!settings.CanMigrateLegacy(scope),"Reset resurrected legacy/source settings");
                    bool reduced=p.ReducedMotion;Click(p,"reduced-motion",false);Need(p.ReducedMotion!=reduced&&p.ConnectionWizard.Captured,"Settings page change dropped pointer capture");var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(new Ray(p.ConnectionWizard.transform.position+Vector3.right*10,Vector3.forward),true);Need(p.ConnectionWizard.Captured,"Held settings pointer escaped modal capture");input.SubmitRay(new Ray(p.ConnectionWizard.transform.position+Vector3.right*10,Vector3.forward),false);Need(!p.ConnectionWizard.Captured,"Settings pointer did not release");
                    Click(p,"forget-all");Need(settings.RecentHosts.Length==0&&new WorkspacePreferences(store).RecentHosts.Length==0,"Forget origins failed persistent storage");Need(p.Session.Timeline.Current.t==target&&(string)p.Session.Recording["store_id"]==sourceStore,"Settings controls fabricated source rows");Capture(p);Finish(p);return;
                }
            }
            catch(Exception error){Cleanup();SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static PanelGrabAnchor FindPanel(WorkspacePresenter p)=>p.PlotPanels.Select(panel=>panel.GetComponent<PanelGrabAnchor>()).FirstOrDefault(a=>a!=null&&a.Interactive)??p.GetComponentsInChildren<PanelGrabAnchor>(true).FirstOrDefault(a=>a.Interactive&&(a.PreferenceIdentity.StartsWith("image:")||a.PreferenceIdentity.StartsWith("canvas2d:")));
        static void Click(WorkspacePresenter p,string control,bool release=true)
        {
            var wizard=p.ConnectionWizard;Need(wizard.TryControlRect(control,out var rect),"Missing settings control "+control);var point=wizard.transform.TransformPoint(rect.center);var ray=new Ray(point-wizard.transform.forward*.4f,wizard.transform.forward);var input=p.GetComponent<TimelinePointerInput>();input.SubmitRay(ray,true);Need(wizard.Captured,"Production pointer did not capture settings");if(release){input.SubmitRay(ray,false);Need(!wizard.Captured,"Production pointer did not release settings");}
        }
        static void Capture(WorkspacePresenter p)
        {
            Canvas.ForceUpdateCanvases();var camera=p.view;var previous=camera.targetTexture;var target=new RenderTexture(1280,720,24);Texture2D pixels=null;
            try{camera.targetTexture=target;camera.Render();RenderTexture.active=target;pixels=new Texture2D(1280,720,TextureFormat.RGB24,false);pixels.ReadPixels(new Rect(0,0,1280,720),0,0);pixels.Apply();File.WriteAllBytes(Path.Combine(Output,"settings.png"),pixels.EncodeToPNG());}
            finally{camera.targetTexture=previous;RenderTexture.active=null;if(pixels!=null)UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
        static void Finish(WorkspacePresenter p)
        {
            File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",original_source_store=sourceStore,application_hash=WorkspacePreferences.Identity(scope),real_playerprefs_reload=true,production_title_grab_save=true,new_panel_after_reconnect=true,map_scale_restored=true,room_position_not_persisted=true,pointer20_capture=true,reset_and_forget_controls=true,linked_reset_did_not_write_time=true,synthetic_recent_origin_ui_fixture=true,source_cursor_unchanged=true,physical_input_verified=false,hardware_verified=false},Formatting.Indented));Cleanup();SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_PREFERENCES_REPLAY_PASS actual_source_playerprefs_reopen_offsets_scale_origin_only_pointer_reset");EditorApplication.Exit(0);
        }
        static void Cleanup()
        {
            for(int i=overrides.Count-1;i>=0;i--)overrides[i].Dispose();overrides.Clear();var prefix=SessionState.GetString(Prefix,"");if(prefix.Length>0){PlayerPrefs.DeleteKey(prefix+"rerunxr.settings.v1.a");PlayerPrefs.DeleteKey(prefix+"rerunxr.settings.v1.b");}
            if(installed){if(hadMotion)PlayerPrefs.SetInt("rerunxr.reducedMotion",originalMotion);else PlayerPrefs.DeleteKey("rerunxr.reducedMotion");if(hadHand)PlayerPrefs.SetInt("rerunxr.dominantRight",originalHand);else PlayerPrefs.DeleteKey("rerunxr.dominantRight");PlayerPrefs.Save();}
        }
    }
}
