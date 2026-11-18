#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class UiExamplesReplayVerification
    {
        const string Active="rerunxr.ui.examples.active",Deadline="rerunxr.ui.examples.deadline";
        static readonly double[] Fractions={.03,.5,1,.03};
        static readonly int[] Cameras={1,2,3,3,0,2};
        static readonly JArray results=new JArray();
        static int source,stage,seek,stable;static Task operation;static double playingAt;
        static DateTime labelDeadline;
        static JObject qualifiedMapCapabilities;static int qualifiedMapSeek=-1;
        static long playingCursor;static bool advanced;static string firstCamera,firstPose,firstDepthGeometry;static JArray samples;
        static string Root=>Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT");
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit","examples");
        static UiExamplesReplayVerification(){EditorApplication.update+=Update;}
        public static void Run(){Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(15).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Six source replay proof: "+reason);}
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.OpeningComplete&&p.Session?.PresentedRevision==p.Session?.SceneRevision&&!p.depths.PendingDepthBlobIds.Any();
        static Task Seek(WorkspacePresenter p)=>p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.AtFraction(Fractions[seek]),CancellationToken.None,false);
        static async Task Wait(Func<bool> ready,string reason){var end=DateTime.UtcNow.AddSeconds(20);while(!ready()){Need(DateTime.UtcNow<end,reason);await Task.Delay(20);}}
        static async Task VerifyMainMenuRoundTrip(WorkspacePresenter p,bool wasPlaying)
        {
            var wizard=p.ConnectionWizard;
            var timeline=p.Timeline;
            var input=p.GetComponent<TimelinePointerInput>();
            bool wasEnabled=input.enabled;
            input.enabled=false;
            try
            {
                await Wait(()=>timeline.Interactive&&!wizard.PresentationOpen,"recording toolbar did not become interactive");
                Need(p.TimelinePlayingIntent==wasPlaying,"unexpected playback state before opening Main menu");
                var session=p.Session;
                long sourceGeneration=session.SourceGeneration;
                var package=p.LocalPackageIdentity;
                long cursor=session.Timeline.Current.t;
                long[] Layers()=>p.TensorPanels.OrderBy(panel=>panel.ViewId).Select(panel=>panel.LayerIndex).ToArray();
                var layers=Layers();
                bool SameSource()=>p.Session==session&&p.Session.SourceGeneration==sourceGeneration&&p.LocalPackageIdentity==package;
                Need(timeline.LayerNavigation==!wasPlaying,"incorrect recording toolbar variant for this verification");

                timeline.Refresh();
                var button=timeline.transform.Find("Main menu").GetComponent<UnityEngine.UI.Graphic>();
                Need(button.isActiveAndEnabled&&button.GetComponent<ButtonActivationGuard>()!=null,"Main menu button is missing shared admission");
                Ray ToolbarRay()=>timeline.RayAt(TimelinePanel.MainMenuRect.center);
                var ray=ToolbarRay();
                input.SubmitRay(ray,false);
                ButtonActivationGuard.Rearm(button);
                input.SubmitRay(ray,true);
                Need(input.WaitingForInputRelease&&!wizard.PresentationOpen,"early Main menu press was accepted");
                await Wait(()=>!ButtonActivationGuard.Blocks(ToolbarRay(),input.NearestUiDistance(ToolbarRay())),"Main menu button never became ready");
                input.SubmitRay(ToolbarRay(),true);
                Need(!wizard.PresentationOpen,"holding an early press opened Main menu");
                input.SubmitRay(ToolbarRay(),false);

                if(wasPlaying)
                {
                    // Emulate a menu that was grabbed and left behind the current head pose.
                    var anchor=wizard.GetComponent<PanelGrabAnchor>();
                    typeof(PanelGrabAnchor).GetField("sessionManualPlacement",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(anchor,true);
                    wizard.transform.position=p.view.transform.position-p.view.transform.forward;
                    Need(p.view.WorldToViewportPoint(wizard.transform.position).z<0,"offscreen menu fixture remained in front of the viewer");
                }
                ray=ToolbarRay();
                input.SubmitRay(ray,true);
                Need(wizard.PresentationOpen&&wizard.Page=="home","Main menu toolbar press did not open Home");
                input.SubmitRay(ray,false);
                await Wait(()=>wizard.Interactive&&!p.TimelinePlayingIntent,"Main menu did not pause the current recording");
                Need(SameSource(),"opening Main menu changed the active recording");
                var viewport=p.view.WorldToViewportPoint(wizard.transform.position);
                Need(viewport.z>0&&viewport.x>0&&viewport.x<1&&viewport.y>0&&viewport.y<1,"reopened Main menu is outside the current view");
                if(!wasPlaying)Need(Layers().SequenceEqual(layers)&&session.Timeline.Current.t==cursor,"Main menu changed the paused MRI slices or cursor");
                Go2ReplayVerification.Capture(p,Path.Combine(Output,wasPlaying?"go2-main-menu-from-recording.png":"mri-main-menu-from-recording.png"));

                var window=PanelWindowController.Windows.Single(candidate=>candidate.Standalone&&candidate.Target==wizard.transform);
                Ray CloseRay()
                {
                    var frame=window.ControlFrame;
                    return new Ray(frame.TransformPoint(window.CloseRect.center)-frame.forward*.2f,frame.forward);
                }
                await Wait(()=>{
                    var hoverRay=CloseRay();
                    input.SubmitRay(hoverRay,false);
                    return window.ControlsOpacity>=.99f&&!ButtonActivationGuard.Blocks(hoverRay,input.NearestUiDistance(hoverRay));
                },"Main menu close control did not become interactive");
                ray=CloseRay();
                input.SubmitRay(ray,true);
                input.SubmitRay(ray,false);
                await Wait(()=>!wizard.PresentationOpen&&timeline.Interactive&&p.TimelinePlayingIntent==wasPlaying,"closing Home failed to restore the recording toolbar or playback state");
                Need(SameSource(),"closing Main menu changed the active recording");
                if(!wasPlaying)Need(Layers().SequenceEqual(layers)&&session.Timeline.Current.t==cursor,"returning from Main menu changed the paused MRI slices or cursor");
            }
            finally
            {
                input.CancelCapturedInput();
                input.enabled=wasEnabled;
            }
        }
        static async Task SetPriorThroughBrowser(WorkspacePresenter p,bool visible){
            var end=DateTime.UtcNow.AddSeconds(8);
            while(true){
                Need(p.WorkspacePanels.TutorialSourceControl("/world/prior_map",out var frame,out var bounds,out var entity),"prior-map browser row missing");
                if(p.WorkspacePanels.SourceVisible(entity)==visible)return;
                Need(DateTime.UtcNow<end,"prior-map browser row did not admit a released fresh press");
                var center=frame.TransformPoint(bounds.center);var ray=new Ray(center-frame.forward*.3f,frame.forward);
                p.WorkspacePanels.Pointer(ray,true,true);p.WorkspacePanels.Pointer(ray,false,false);
                await Task.Delay(60); // Rejected early presses are physically released before retry.
            }
        }
        static bool PriorDrawn(WorkspacePresenter p){p.RenderForReview();return p.Session.Layout.Views.Keys.SelectMany(view=>p.points.PickDraws(view)).Any(draw=>(string)draw.Entity.Parameters["entity_path"]=="/world/prior_map"&&draw.Count>0&&draw.Buffer!=null&&draw.Buffer.IsValid());}
        static async Task QualifyPriorCycle(WorkspacePresenter p){
            var map=p.Session.Scene.Representations.First(entity=>(string)entity.Parameters["entity_path"]=="/world/prior_map");
            Need(!p.WorkspacePanels.SourceVisible(map.entity_idx),"prior map must remain default off before explicit browser admission");
            await Wait(()=>!PriorDrawn(p),"default-off prior map retained GPU draw membership");
            Go2ReplayVerification.Capture(p,Path.Combine(Output,"go2-prior-off-"+seek+".png"));
            await SetPriorThroughBrowser(p,true);await Wait(()=>Settled(p)&&PriorDrawn(p),"enabled prior map did not reach actual GPU draw membership");
            qualifiedMapCapabilities=SixRecordingRuntimeProof.RequirePresentation(p,"go2-moving");
            Go2ReplayVerification.Capture(p,Path.Combine(Output,"go2-prior-enabled-"+seek+".png"));
            await SetPriorThroughBrowser(p,false);await Wait(()=>!PriorDrawn(p),"restored-off prior map retained GPU draw membership");
            Need(!p.WorkspacePanels.SourceVisible(map.entity_idx),"prior map choice was not restored off");
            qualifiedMapCapabilities["prior_map_visibility_cycle"]=new JObject{["default_off_verified"]=true,["enabled_through_production_browser"]=true,["strict_both_source_gpu_proof_while_enabled"]=true,["restored_off_verified"]=true,["off_screenshot"]="go2-prior-off-"+seek+".png",["enabled_screenshot"]="go2-prior-enabled-"+seek+".png"};qualifiedMapSeek=seek;
        }
        static object Field(object target,string name)=>target?.GetType().GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(target);
        static JObject LabelDiagnostics(WorkspacePresenter p)=>new JObject{
            ["source_generation"]=p.Session?.SourceGeneration,["manifest_sha256"]=p.LocalPackageIdentity,["ready"]=p.Ready,["opening_complete"]=p.motion!=null&&p.OpeningComplete,["opening_held"]=p.motion?.OpeningHeld,["requested"]=p.motion?.requested,["menu_suspended"]=p.motion?.MenuSuspended,["menu_visibility"]=p.motion?.MenuVisibility,["tutorial_running"]=p.Onboarding?.Running,
            ["components"]=new JArray(p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Select(annotation=>new JObject{
                ["is_for_current_source"]=annotation.IsFor(p),["visible"]=annotation.Visible,["active"]=annotation.gameObject.activeInHierarchy,["owner_matches"]=ReferenceEquals(Field(annotation,"owner"),p),["source_reference_matches"]=ReferenceEquals(Field(annotation,"source"),p.Session?.Recording),["generation"]=Convert.ToString(Field(annotation,"generation")),["manifest"]=Convert.ToString(Field(annotation,"manifest")),
                ["features"]=new JArray(annotation.GetComponentsInChildren<FeatureAnnotation>(true).Select(feature=>new JObject{["title"]=feature.Title,["presented"]=feature.IsPresented,["active"]=feature.gameObject.activeInHierarchy,["alpha"]=feature.GetComponentInChildren<CanvasGroup>(true)?.alpha,["canvas_enabled"]=feature.GetComponentInChildren<Canvas>(true)?.enabled}))}))};
        static bool Go2LabelPresented(WorkspacePresenter p)=>p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Where(annotation=>annotation.IsFor(p)).SelectMany(annotation=>annotation.GetComponentsInChildren<FeatureAnnotation>(true)).Any(feature=>feature.Title==(UiLocalization.SpeechLanguage=="zh"?"宇树 Go2":"Unitree Go2")&&feature.IsPresented);
        static RecordedLabelTarget[] AvailableLabelTargets(WorkspacePresenter p){
            var method=typeof(WorkspacePresenter).GetMethod("TryRecordedLabelAnchor",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
            Need(method!=null,"actual source label anchor resolver is unavailable");
            return p.RecordedLabels.Take(3).Where(target=>(bool)method.Invoke(p,new object[]{target,Vector3.zero,(uint)0})).ToArray();
        }
        static FeatureAnnotation[] PresentedLabels(WorkspacePresenter p)=>p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Where(annotation=>annotation.IsFor(p)).SelectMany(annotation=>annotation.GetComponentsInChildren<FeatureAnnotation>(true)).Where(feature=>feature.IsPresented&&feature.gameObject.activeInHierarchy).ToArray();
        static bool AllAvailableLabelsPresented(WorkspacePresenter p,RecordedLabelTarget[] targets)=>targets.All(target=>PresentedLabels(p).Any(feature=>feature.Title==target.Text));
        static string[] PresentedCameraTitles(WorkspacePresenter p)=>p.GetComponentsInChildren<RerunPanelChrome>(true).Where(chrome=>chrome.name=="Recorded pixel canvas"&&chrome.TitleVisible&&chrome.Title!=null&&chrome.Title.isActiveAndEnabled&&chrome.GetComponent<Canvas>().enabled&&chrome.GetComponent<CanvasGroup>().alpha>=.99f).Select(chrome=>chrome.Title.text).OrderBy(title=>title,StringComparer.Ordinal).ToArray();
        static bool ManipulationCameraTitlesPresented(WorkspacePresenter p)=>PresentedCameraTitles(p).Length==2&&PresentedCameraTitles(p).All(title=>!string.IsNullOrWhiteSpace(title))&&PresentedCameraTitles(p).Distinct().Count()==2;
        static JObject LabelReceipt(WorkspacePresenter p,RecordedLabelTarget[] targets)=>new JObject{
            ["source_bound"]=true,["source_sha256"]=(string)typeof(WorkspacePresenter).GetProperty("RecordedSourceIdentity",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(p),["manifest_sha256"]=p.LocalPackageIdentity,["source_generation"]=p.Session.SourceGeneration,
            ["metric_labels_expected"]=p.RecordedLabels.Count>0,["available_anchor_paths"]=new JArray(targets.Select(target=>target.Path)),
            ["expected_titles"]=new JArray(targets.Select(target=>target.Text)),["presented_titles"]=new JArray(PresentedLabels(p).Select(feature=>feature.Title)),
            ["presented_count"]=PresentedLabels(p).Length,["camera_panel_titles_instead_of_metric_labels"]=p.ActiveExampleId=="ur5-hanoi"&&p.RecordedLabels.Count==0,["presented_camera_panel_titles"]=p.ActiveExampleId=="ur5-hanoi"?new JArray(PresentedCameraTitles(p)):new JArray()};
        static JObject LayoutReceipt(WorkspacePresenter p){
            var windows=PanelWindowController.Windows.Where(w=>w!=null&&!w.Standalone&&w.Target!=null&&w.Target.gameObject.activeInHierarchy&&w.Target.GetComponent<Canvas>()?.enabled==true&&w.Target.GetComponent<MotionSystem>()?.requested==true&&w.Target.GetComponent<PanelGrabAnchor>()?.PreferenceApplication==PanelMotion.PersistenceScope).ToArray();
            var primary=windows.Where(w=>w.Target.GetComponent<PanelGrabAnchor>().Seat==PanelSeat.PrimaryImage).ToArray();var overview=windows.Where(w=>w.Target.GetComponent<PanelGrabAnchor>().Seat==PanelSeat.Overview).ToArray();
            Need(primary.Length==1&&overview.Length==1,"recording must have exactly one primary image and README central window");
            var facing=Quaternion.Inverse(primary[0].Target.GetComponent<MotionSystem>().targetRotation);var entries=new JArray();
            foreach(var window in windows){var seat=window.Target.GetComponent<PanelGrabAnchor>().Seat;var local=facing*(window.Target.GetComponent<MotionSystem>().targetPosition-p.motion.PanelOrigin);
                if(seat==PanelSeat.PrimaryImage||seat==PanelSeat.Overview)Need(Mathf.Abs(local.x)<.01f,"central window moved out of center");
                else if(seat==PanelSeat.Entities)Need(local.x<-.1f,"entity browser is not left");else Need(local.x>.1f,"auxiliary window is not right");
                entries.Add(new JObject{["title"]=window.Title,["seat"]=seat.ToString(),["local_x"]=local.x,["local_y"]=local.y});
            }
            Need(overview[0].Target.GetComponent<MotionSystem>().targetPosition.y>primary[0].Target.GetComponent<MotionSystem>().targetPosition.y,"README is not above primary image");
            return new JObject{["primary_view_id"]=p.BundledRecordings.Single(e=>e.Id==p.ActiveExampleId).PrimaryViewId,["center_window_count"]=2,["windows"]=entries};
        }
        static string CameraSignature(WorkspacePresenter p)=>string.Join(";",p.Session.Scene.Representations.Where(e=>e.kind=="image").Select(e=>string.Join(",",e.blob_ids)));
        static string RobotPose(WorkspacePresenter p)=>JsonConvert.SerializeObject(p.Session.Scene.Representations.Where(e=>(string)e.Parameters["entity_path"]=="/world/go2/body_axes").Select(e=>new{e.pos,e.quat,e.Parameters}));
        static void Update(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;try{
            Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline");
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.NavigationMenu==null||p.AssistantNarrator==null||p.motion==null||p.MapBase==null)return;
            if(stage==4&&p.Session!=null)advanced|=p.Session.Timeline.Current.t>playingCursor;
            if(operation!=null){if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();operation=null;}
            Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
            if(stage==0){if(p.Onboarding.Running){p.Onboarding.Skip();return;}if(p.Onboarding.Closing)return;operation=p.OpenBundledRecordingAsync(p.BundledRecordings.Single(e=>e.Id==SixRecordingProof.Ids[source]),CancellationToken.None);stage=1;return;}
            if(stage==1){if(!p.Ready||!p.motion.ContentReady)return;qualifiedMapSeek=-1;qualifiedMapCapabilities=null;p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();p.ConnectionWizard.CloseMenu();operation=p.Session.SetPlayingAsync(false,CancellationToken.None);seek=0;samples=new JArray();stage=2;return;}
            if(stage==2){if(!Settled(p))return;operation=Seek(p);stable=0;labelDeadline=DateTime.UtcNow.AddSeconds(15);stage=3;return;}
            if(stage==3){if(!Settled(p)||++stable<6)return;SixRecordingProof.RequireBound(p,SixRecordingProof.Ids[source]);
                Need(p.Session.IsLocal&&p.Session.Hello==null,"recording opened a socket");Need(p.RecordedCanvases.CanvasCount==Cameras[source],"wrong camera panel count: "+SixRecordingProof.Ids[source]);
                Need(p.WorkspacePanels.BrowserVisible,"entity browser missing");
                if(source==0){Need(p.TryRecordedSubjectHighlight(out _),"recorded Go2 pose missing");Need(p.Session.Scene.Representations.Any(e=>(string)e.Parameters["entity_path"]=="/world/prior_map"),"mature map missing");if(!Go2LabelPresented(p)){File.WriteAllText(Path.Combine(Output,"recorded-label-state.json"),LabelDiagnostics(p).ToString());Need(DateTime.UtcNow<labelDeadline,"persistent Go2 label did not become presented within15seconds; see recorded-label-state.json");return;}}
                if(source==3)Need(p.Session.Scene.Representations.Count(e=>((string)e.Parameters["entity_path"]??"").Contains("/hands/"))>=2,"published hand geometry missing");
                if(source==4)Need(p.TensorPanels.Count()==3&&p.volumes.Visible.Count()==1,"MRI needs one volume and three independent slices");
                var labelTargets=AvailableLabelTargets(p);Need(p.RecordedLabels.Count<=3,"recorded labels exceeded the three-label cap");
                if(p.RecordedLabels.Count>0)Need(labelTargets.Length>0,"no verified source label anchor is available for "+SixRecordingProof.Ids[source]);
                if(seek<2&&(!AllAvailableLabelsPresented(p,labelTargets)||source==1&&!ManipulationCameraTitlesPresented(p))){
                    File.WriteAllText(Path.Combine(Output,SixRecordingProof.Ids[source]+"-label-state.json"),LabelDiagnostics(p).ToString());
                    Need(DateTime.UtcNow<labelDeadline,"source-bound labels did not become presented within15seconds for "+SixRecordingProof.Ids[source]+"; see label-state diagnostics");return;}
                if(seek==0)RecordedLabelsVerification.VerifyRuntimePinControls(p);
                if(source==1&&seek==0){
                    var imageOnly=p.Session.Scene.Representations.Single(entity=>(string)entity.Parameters["entity_path"]=="/world/cameras/side/rgb");
                    Need(imageOnly.Parameters["image_plane"] is JArray&&(bool?)imageOnly.Parameters["plane_visible"]==false,"UR5 source must exercise the retained hidden image-plane descriptor");
                    var previousSelection=p.SelectedEntity;p.SetSelection(imageOnly.Key);p.SendMessage("UpdatePresentation");p.selection.RenderPass();
                    Need(!p.selection.Visible,"selecting a panel-only Workbench camera generated a floating world-space box");
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"ur5-hanoi-camera-selected-no-world-box.png"));
                    p.SetSelection(previousSelection);p.SendMessage("UpdatePresentation");p.selection.RenderPass();
                }
                if(source==0&&qualifiedMapSeek!=seek){operation=QualifyPriorCycle(p);return;}
                var capabilities=source==0?qualifiedMapCapabilities:SixRecordingRuntimeProof.RequirePresentation(p,SixRecordingProof.Ids[source]);
                string depthGeometry=(string)capabilities["depth_geometry_signature"];
                string camera=CameraSignature(p),pose=RobotPose(p);
                if(seek==0){firstCamera=camera;firstPose=pose;firstDepthGeometry=depthGeometry;}else if(seek==1){if(source!=4)Need(camera!=firstCamera,"camera pixels did not change at middle cursor");if(source==0)Need(pose!=firstPose,"recorded Go2 pose did not move");if(source==1||source==3)Need(depthGeometry!=firstDepthGeometry,"actual registered depth geometry did not change at middle cursor");}
                var captureDrawPairs=Go2ReplayVerification.Capture(p,Path.Combine(Output,SixRecordingProof.Ids[source]+"-"+seek+".png"));
                if(source==0||source==2||source==5)Need(captureDrawPairs>0,"capture submitted no point draws for "+SixRecordingProof.Ids[source]);
                samples.Add(new JObject{["fraction"]=Fractions[seek],["cursor"]=p.Session.Timeline.Current.t.ToString(),["manifest_sha256"]=p.LocalPackageIdentity,["camera_signature"]=camera,["robot_pose"]=source==0?pose:null,["capture_point_draw_pairs"]=captureDrawPairs,["capture_production_passes_resubmitted"]=true,["source_capabilities"]=capabilities,["recorded_labels"]=LabelReceipt(p,labelTargets),["layout"]=LayoutReceipt(p)});
                if(++seek<Fractions.Length){stage=2;return;}
                if(source==4){operation=VerifyMainMenuRoundTrip(p,false);stage=6;return;}
                playingCursor=p.Session.Timeline.Current.t;advanced=false;operation=p.Session.SetPlayingAsync(true,CancellationToken.None);playingAt=EditorApplication.timeSinceStartup;stage=4;return;
            }
            if(stage==4){
                if(EditorApplication.timeSinceStartup-playingAt<1.5)return;Need(advanced,"playback clock did not advance");
                if(source==0){operation=VerifyMainMenuRoundTrip(p,true);stage=41;return;}
                stage=41;
            }
            if(stage==41){operation=p.Session.SetPlayingAsync(false,CancellationToken.None);stage=6;return;}
            if(stage==6){results.Add(new JObject{["id"]=SixRecordingProof.Ids[source],["manifest_sha256"]=p.LocalPackageIdentity,["source_cursors"]=samples,["playback_advanced"]=source==4?(JToken)JValue.CreateNull():advanced,["camera_panels"]=p.RecordedCanvases.CanvasCount,["main_menu_round_trip"]=source==0||source==4,["labels_after_skipped_intro"]=source==0?(JToken)LabelDiagnostics(p):JValue.CreateNull()});
                if(++source<SixRecordingProof.Ids.Length){stage=0;stable=0;return;}operation=RecordingCancellationVerification.Check(p,Root,Output);stage=7;return;}
            if(stage==7){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["sources"]=results,["hardware_verified"]=false}.ToString());EditorApplication.Exit(0);}
        }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["source_index"]=source,["stage"]=stage,["error"]=error.ToString(),["labels"]=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>() is WorkspacePresenter failedPresenter?LabelDiagnostics(failedPresenter):null}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}}
    }
}
#endif
