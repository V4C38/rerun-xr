using System;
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
    /// <summary>Two unchanged pinned-SDK authored recordings, original IDs, actual WS/pointer/source lifecycle.</summary>
    [InitializeOnLoad] public static class RecordingBrowserReplayVerification
    {
        const string Active="rerunxr.recordings.proof",Deadline="rerunxr.recordings.deadline";
        static RerunXRSession session;
        static double subscriptionFenceStarted;
        static bool initialCanceled;
        static int stage,stable,pointerCases,sourceObservations;static Task request;static string first,second;static long sceneRevision;static uint hidden;static JObject reference;
        static string Root=>Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS required");
        static string Output=>Path.Combine(Root,"recording-browser");
        static RecordingBrowserReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Recording browser: "+message);}
        public static void Run(){Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(7).Ticks.ToString());SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;}
        static void Click(WorkspacePresenter p,string control)
        {
            var wizard=p.ConnectionWizard;Need(wizard!=null&&wizard.Interactive&&wizard.TryControlRect(control,out _),"Missing actual XR control "+control);wizard.TryControlRect(control,out var rect);
            var point=wizard.transform.TransformPoint(new Vector3(rect.center.x,rect.center.y,-100));var ray=new Ray(point,wizard.transform.forward);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"Production pointer dispatcher missing");
            input.SubmitRay(ray,true,2);input.SubmitRay(ray,false,2);pointerCases++;
        }
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.Session.SceneRevision>sceneRevision;
        static void VerifySource(WorkspacePresenter p,string store)
        {
            Need((string)p.Session.Recording["store_id"]==store&&p.RecordingBrowser.CurrentStore==store&&p.RecordingBrowser.Presentable,"Presented source differs from chosen original StoreID");
            var expected=reference["switch_reverse_reopen"].First(v=>(string)v["store_id"]==store)["paths"].Values<string>().ToHashSet();
            var delivered=p.Session.Recording["entities"].Select(v=>(string)v["path"]).ToHashSet();Need(expected.SetEquals(delivered),"Original source identity catalog changed or old source paths leaked");
            Need(p.Session.Scene.Representations.All(v=>expected.Contains((string)v.Parameters["entity_path"])||v.kind=="states"||v.kind=="bars"||v.kind=="series"||v.kind=="unsupported"),"Old recording representation leaked");
            Need(p.SelectedEntity==null,"Source switch retained selection");Need(!p.RecordingBrowser.Pending,"Source completion left transaction pending");sourceObservations++;
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"Timeout stage "+stage);
                if(reference==null)reference=StrictJson.ControlObject(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_RECORDING_REFERENCE")??Path.Combine(Root,"recording-browser-next/source/wire.json")));
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Session==null)return;
                Need(p.PresentationError==null,p.PresentationError??"Presentation error");Need(p.RecordingCommandCount<=2,"Unbounded source request queue");
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                if(stage==-2){Need(!p.Ready&&!p.motion.ContentReady&&p.RecordingBrowser.CurrentStore==null,"Initial cancel presented pending source");if(!p.ConnectionWizard.TryControlRect("recording-close",out _))return;Click(p,"recording-close");Need(p.ConnectionWizard.Interactive&&p.ConnectionWizard.Page=="home","Initial cancel left no XR navigation route");stage=-1;stable=0;return;}
                if(stage==-1){Need(!p.Ready&&!p.motion.ContentReady&&p.RecordingBrowser.CurrentStore==null,"Canceled initial source became visible asynchronously");if(++stable<8)return;Click(p,"recordings");Need(p.ConnectionWizard.Page=="recordings","XR catalog could not reopen after initial cancellation");stage=0;stable=0;return;}
                if(stage==0)
                {
                    if(p.RecordingBrowser?.Choices.Count!=2||p.ConnectionWizard?.Page!="recordings"||!p.ConnectionWizard.Interactive)return;
                    if(!initialCanceled){Need(!p.Ready&&p.Session.Scene.Representations.Count==0,"Multiple recordings auto-opened without explicit choice");Click(p,"recording-0");Click(p,"recording-cancel");initialCanceled=true;stage=-2;stable=0;return;}
                    Need(!p.Ready&&!p.RecordingBrowser.Presentable,"Canceled source was presented before re-selection");
                    session=p.Session;first=p.RecordingBrowser.Choices[0].StoreId;second=p.RecordingBrowser.Choices[1].StoreId;ScreenCapture.CaptureScreenshot(Path.Combine(Output,"xr-recording-catalog.png"));
                    sceneRevision=p.Session.SceneRevision;Click(p,"recording-0");stage=1;return;
                }
                if(stage==1){if(!Settled(p)||++stable<3)return;VerifySource(p,first);sceneRevision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="time_request",timeline="frame",t=19L,mode="paused"},CancellationToken.None);stage=2;stable=0;return;}
                if(stage==2)
                {
                    if(!Settled(p)||p.Session.Scene.Cursor!=19||++stable<3)return;
                    hidden=p.WorkspacePanels.VisibleViews.First();p.WorkspacePanels.SetViewVisible(hidden,false);stage=3;return;
                }
                if(stage==3)
                {
                    if(p.Session.SubscribedViews.Contains(hidden))return;
                    var source=p.Session.Scene.Representations.FirstOrDefault();if(source!=null)p.SetSelection(source.Key);
                    p.ShowRecordings();sceneRevision=p.Session.SceneRevision;Click(p,"recording-1");Need(!p.Ready&&!p.motion.ContentReady&&p.SelectedEntity==null,"Switch did not clear source presentation/input immediately");
                    Click(p,"recording-cancel");Need(!p.Ready,"Cancel admitted an intermediate source");stage=4;stable=0;return;
                }
                if(stage==4)
                {
                    if(!Settled(p)||p.Session.Scene.Cursor!=19||++stable<3)return;
                    VerifySource(p,first);
                    var visible=p.WorkspacePanels.VisibleViews.Contains(hidden);var acknowledged=p.Session.SubscribedViews.Contains(hidden);
                    if(subscriptionFenceStarted==0)subscriptionFenceStarted=EditorApplication.timeSinceStartup;
                    object Field(string name)=>typeof(WorkspacePresenter).GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(p);
                    File.WriteAllText(Path.Combine(Output,"subscription-fence.json"),JsonConvert.SerializeObject(new{stage,hidden,local_visible=visible,acknowledged,local_views=p.WorkspacePanels.VisibleViews,subscribed_views=p.Session.SubscribedViews,subscription_pending=Field("subscriptionPending"),subscription_sending=Field("subscriptionSending"),subscription_requested=Field("subscriptionRequested"),subscription_signature=Field("subscriptionSignature"),scene_revision=p.Session.SceneRevision,scene_cursor=p.Session.Scene.Cursor,desired_store=p.RecordingBrowser.DesiredStore,observed_store=p.RecordingBrowser.ObservedStore,elapsed=EditorApplication.timeSinceStartup-subscriptionFenceStarted},Formatting.Indented));
                    Need(visible,"Canceled source did not restore local view visibility");
                    if(!acknowledged&&EditorApplication.timeSinceStartup-subscriptionFenceStarted<8)return;
                    Need(acknowledged,"Restored local view did not receive subscription ACK within8 seconds");
                    p.ShowRecordings();sceneRevision=p.Session.SceneRevision;Click(p,"recording-1");stage=5;stable=0;return;
                }
                if(stage==5)
                {
                    if(!Settled(p)||++stable<3)return;VerifySource(p,second);Need(!p.ConnectionWizard.Interactive,"Completed open left blocking chooser");ScreenCapture.CaptureScreenshot(Path.Combine(Output,"second-recording.png"));p.ShowRecordings();sceneRevision=p.Session.SceneRevision;Click(p,"recording-1");stage=6;stable=0;return;
                }
                if(stage==6)
                {
                    if(!Settled(p)||++stable<3)return;VerifySource(p,second);p.ShowRecordings();sceneRevision=p.Session.SceneRevision;Click(p,"recording-0");stage=7;stable=0;return;
                }
                if(stage==7)
                {
                    if(!Settled(p)||++stable<3)return;VerifySource(p,first);Need(ReferenceEquals(p.Session,session)&&p.RecordingBrowser.Choices.Count==2,"Source switching accumulated sessions/catalogs");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",pointer_dispatches=pointerCases,source_observations=sourceObservations,original_store_ids=new[]{first,second},initial_explicit_choice=true,initial_cancel_navigation_reopen=true,switch_reverse_reopen=true,cancel_restores_captured_cursor_paused=true,cancel_cursor=19,source_selection_cleared=true,subscription_reset=true,authored_sdk_regression=true,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_RECORDING_BROWSER_REPLAY_PASS");EditorApplication.Exit(0);
                }
            }
            catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString()},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
