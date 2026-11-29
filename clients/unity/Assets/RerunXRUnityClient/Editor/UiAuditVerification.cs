#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using InteractionMode = RerunXR.Presentation.InteractionMode;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor {
 public static class UiAuditVerification {
  static void HideWindowControls(){foreach(var canvas in Resources.FindObjectsOfTypeAll<Canvas>())if(canvas.gameObject.scene.IsValid()&&canvas.name=="Window controls"){canvas.enabled=false;canvas.gameObject.SetActive(false);}}
  static void Layer(Transform root,int layer){foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=layer;}
  static void CheckControlRouting(Component panel,RerunTheme theme){
   const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
   MotionSystem Ready(Transform target){var motion=target.GetComponent<MotionSystem>()??target.gameObject.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;motion.reducedMotion=true;motion.requested=true;for(int frame=0;frame<=60;frame++)motion.EvaluateAt(frame*.02);return motion;}
   Ray At(Transform target,Vector2 point)=>new Ray(target.TransformPoint(new Vector3(point.x,point.y,-1)),target.forward);
   if(panel is PlaybackLinkPanel link){
    typeof(PlaybackLinkPanel).GetField("animated",flags).SetValue(link,Ready(link.Panel));link.Open=true;int joins=0,leaves=0;link.JoinRequested+=(group,desktop,authority)=>joins++;link.LeaveRequested+=()=>leaves++;
    link.Pointer(At(link.Panel,PlaybackLinkPanel.JoinRect.center),true,true);link.Pointer(At(link.Panel,PlaybackLinkPanel.LeaveRect.center),true,true);
    if(joins!=1||leaves!=1)throw new Exception("Linked playback join/leave control routing failed");
   }
   if(panel is TeleopPad teleop){
    Ready(teleop.Panel);typeof(TeleopPad).GetField("visible",flags).SetValue(teleop,true);teleop.SetAvailable(true,"Ready");int stops=0,goals=0;teleop.StopRequested+=()=>stops++;teleop.GoalRequested+=()=>goals++;
    teleop.Pointer(At(teleop.Panel,new Vector2(55,20)),true,true);if(!teleop.Captured)throw new Exception("Teleop joystick capture failed");teleop.Release();if(teleop.Captured||stops!=1)throw new Exception("Teleop release did not stop");
    teleop.SetGoal(true,"Send selected goal");teleop.Pointer(At(teleop.Panel,TeleopPad.GoalRect.center),true,true);if(goals!=1)throw new Exception("Teleop goal routing failed");
    var stop=(Rect)typeof(TeleopPad).GetField("EmergencyStop",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);teleop.SetAvailable(false,"Disconnected");teleop.Pointer(At(teleop.Panel,stop.center),true,true);if(stops!=2)throw new Exception("Teleop emergency stop unavailable while disconnected");
   }
  }
  static void CheckCaptionFit(Transform root){
   Canvas.ForceUpdateCanvases();
   foreach(var caption in root.GetComponentsInChildren<UiButtonCaption>()){
    caption.Refresh();var label=caption.GetComponent<Text>();if(label==null||string.IsNullOrEmpty(label.text))continue;
    var bounds=label.rectTransform.rect;var settings=label.GetGenerationSettings(new Vector2(bounds.width,0));
    float height=label.cachedTextGeneratorForLayout.GetPreferredHeight(label.text,settings)/label.pixelsPerUnit;
    if(height>bounds.height+2)throw new Exception("Caption clipped: "+label.text+" requires "+height+" in "+bounds.height);
   }
  }
  public static void Run(){
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
   RerunXR.Spikes.Editor.NarratorCaptionLayoutVerification.Verify();
   var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit");Directory.CreateDirectory(output);
   var theme=ScriptableObject.CreateInstance<RerunTheme>();ButtonActivationVerification.Verify();PanelRevealVerification.Verify(theme);RerunXR.Presentation.Editor.UniformButtonHoverVerification.Verify();var cameraObject=new GameObject("UI audit camera",typeof(Camera));cameraObject.tag="MainCamera";
   var root=new GameObject("UI audit",typeof(RectTransform));var target=new RenderTexture(1400,1200,24);var pixels=new Texture2D(1400,1200,TextureFormat.RGBA32,false);
   try{
    var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<29;camera.orthographic=true;camera.orthographicSize=.36f;camera.aspect=1400f/1200;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.14f,.16f);camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.targetTexture=target;target.Create();
    var wizard=root.AddComponent<ConnectWizard>();wizard.Initialize(theme,(credentials,cancellation)=>Task.CompletedTask);root.transform.position=Vector3.forward*.7f;
    BundledRecordingInfo Example(string id,string title){var value=new BundledRecordingInfo();typeof(BundledRecordingInfo).GetProperty("Id").SetValue(value,id);typeof(BundledRecordingInfo).GetProperty("Title").SetValue(value,title);typeof(BundledRecordingInfo).GetProperty("DurationSeconds").SetValue(value,30d);typeof(BundledRecordingInfo).GetProperty("ThumbnailResource").SetValue(value,"RerunXR/MenuIllustrations/"+id);return value;}
    var examples=new[]{Example("go2-moving","Unitree Go2"),Example("nuscenes","nuScenes · Street sensors"),Example("hocap","Hand-object interaction"),Example("ur5-hanoi","UR5e · RGB-D manipulation"),Example("openneuro-mri","Structural MRI"),Example("mast3r-slam","MASt3R-SLAM")};for(int i=0;i<examples.Length;i++)typeof(BundledRecordingInfo).GetProperty("DisplayOrder").SetValue(examples[i],i);
    wizard.ConfigureBundledExamples(()=>examples,(_,__)=>Task.CompletedTask);
    var show=typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic);var report=new JArray();
    foreach(var page in new[]{"home","connect","pin","manual","scan","local-library","opening","settings","recent-hosts","panels","resource-cache","recordings","connecting","connection-error","recovery"}){
     HideWindowControls();if(page=="recovery")wizard.ShowRecovery(RerunXR.Client.RecoveryPhase.RetryRequired,"Connection interrupted. Retry or return Home.");else if(page=="opening"){
      show.Invoke(wizard,new object[]{"local-library"});var fields=BindingFlags.Instance|BindingFlags.NonPublic;typeof(ConnectWizard).GetField("openingLocal",fields).SetValue(wizard,true);typeof(ConnectWizard).GetField("openingTitle",fields).SetValue(wizard,"Unitree Go2");typeof(ConnectWizard).GetField("openingThumbnail",fields).SetValue(wizard,Resources.Load<Texture2D>("RerunXR/Examples/go2-moving"));show.Invoke(wizard,new object[]{"local-library"});wizard.ReportOpeningProgress(.43f,"Checking recording");typeof(ConnectWizard).GetMethod("UpdateOpening",fields).Invoke(wizard,null);wizard.ReportOpeningProgress(.2f,"Checking recording");if(wizard.OpeningFraction!=.43f)throw new Exception("Opening progress regressed");var bar=root.GetComponentsInChildren<RectTransform>().First(t=>t.name=="Opening progress");if(!wizard.TryControlRect("local-cancel",out var cancel)||Math.Abs(bar.rect.width-cancel.width)>.1f)throw new Exception("Progress bar and Cancel have different widths");typeof(ConnectWizard).GetField("openingLocal",fields).SetValue(wizard,false);
     }else show.Invoke(wizard,new object[]{page});foreach(var caption in root.GetComponentsInChildren<UiButtonCaption>())caption.Refresh();CheckCaptionFit(root.transform);MenuOverlay.Apply(root.transform);if(page=="home"&&root.GetComponentsInChildren<UnityEngine.UI.RawImage>().First(g=>g.name=="Hero readability").material.shader.name!="RerunXR/MenuHeroVeil")throw new Exception("Menu overlay replaced the hero gradient");Canvas.ForceUpdateCanvases();
     if(page=="connection-error"){
      var flags=BindingFlags.Instance|BindingFlags.NonPublic;
      typeof(ConnectWizard).GetMethod("ConnectionFailed",flags).Invoke(wizard,new object[]{(int)typeof(ConnectWizard).GetField("generation",flags).GetValue(wizard),new System.IO.IOException("The computer did not respond. Check its address and Wi-Fi, then retry.")});
      var errorText=(Text)typeof(ConnectWizard).GetField("message",flags).GetValue(wizard);var corners=new Vector3[4];errorText.rectTransform.GetWorldCorners(corners);float bottom=wizard.transform.InverseTransformPoint(corners[0]).y;
      foreach(var name in new[]{"connection-retry","scan-retry","pin-retry"})if(!wizard.TryControlRect(name,out var bounds)||bottom<bounds.yMax+16)throw new Exception("Connection error overlaps retry controls: "+name);
     }
     foreach(var caption in root.GetComponentsInChildren<UiButtonCaption>())caption.Refresh();MenuOverlay.Apply(root.transform);
     foreach(var window in PanelWindowController.Windows.ToArray())if(window!=null){var widgets=(GameObject)typeof(PanelWindowController).GetField("widgets",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window);if(widgets!=null){widgets.SetActive(window.isActiveAndEnabled);Layer(widgets.transform,window.isActiveAndEnabled?29:0);}if(window.isActiveAndEnabled)EditModeLifecycle.Invoke(window,"LateUpdate");}
     Layer(root.transform,29);Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,page+".png"),pixels.EncodeToPNG());
     var texts=root.GetComponentsInChildren<Text>().Where(t=>t.gameObject.activeInHierarchy&&!string.IsNullOrWhiteSpace(t.text)).ToArray();
     report.Add(new JObject{["page"]=page,["text_count"]=texts.Length,["labels"]=new JArray(texts.Select(t=>t.text))});
     if(page=="settings"&&(!wizard.TryControlRect("language",out var language)||language.yMin>=-200))throw new Exception("Language control is not at the bottom of Settings");
     if(page=="settings"){
      if(!wizard.TryControlRect("reset-all",out var reset)||!wizard.TryControlRect("resource-cache",out var cache)||Mathf.Abs(reset.y-cache.y)>.01f||Mathf.Abs(reset.height-cache.height)>.01f||reset.xMax+16>cache.xMin)throw new Exception("Layout reset and resource cache must share one row with a gap");
      if(!texts.Any(t=>t.text==InteractionModeSettings.Caption(InteractionModeSettings.Mode)))throw new Exception("Single interaction button caption differs from the selected mode");
      foreach(var mode in new[]{InteractionMode.Both,InteractionMode.HandControllerOnly,InteractionMode.EyePinchOnly})if(wizard.TryControlRect("interaction-mode-"+(int)mode,out _))throw new Exception("Interaction submenu controls remain");
     }
     if(page=="home"&&!texts.Any(t=>t.text.Contains(UiLocalization.Format("{0} seconds",30))))throw new Exception("Localized recording duration missing");
     if(page=="home"&&!texts.Any(t=>t.text==UiLocalization.Text("Connect to Rerun XR Desktop")))throw new Exception("Home connection label missing");
     if(page=="home"){
      void RequireCaptionPixels(Text label){
       var corners=new Vector3[4];label.rectTransform.GetWorldCorners(corners);var screen=corners.Select(camera.WorldToScreenPoint).ToArray();
       int x0=Mathf.Clamp(Mathf.CeilToInt(screen.Min(v=>v.x)),0,pixels.width-1),x1=Mathf.Clamp(Mathf.FloorToInt(screen.Max(v=>v.x)),0,pixels.width-1);
       int y0=Mathf.Clamp(Mathf.CeilToInt(screen.Min(v=>v.y)),0,pixels.height-1),y1=Mathf.Clamp(Mathf.FloorToInt(screen.Max(v=>v.y)),0,pixels.height-1),ink=0;
       for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++){var c=pixels.GetPixel(x,y);if(Mathf.Min(c.r,Mathf.Min(c.g,c.b))>.35f&&Mathf.Max(c.r,Mathf.Max(c.g,c.b))-Mathf.Min(c.r,Mathf.Min(c.g,c.b))<.15f)ink++;}
       if(ink<24)throw new Exception("Home caption has no readable rendered pixels: "+label.text);
      }
      RequireCaptionPixels(texts.First(t=>t.text==UiLocalization.Text("All replays")));
      RequireCaptionPixels(texts.First(t=>t.text==UiLocalization.Text("Connect to Rerun XR Desktop")));
      RequireCaptionPixels(texts.First(t=>t.text.Contains(UiLocalization.Format("{0} seconds",30))));
     }
     if(page=="local-library"&&wizard.ShowExampleContent&&(!wizard.TryControlRect("example-open-go2-moving",out var go2)||!wizard.TryControlRect("example-open-nuscenes",out var car)||go2.y<=car.y))throw new Exception("Go2 and nuScenes must share page one in that order");
     if(page=="local-library"&&wizard.TryControlRect("browse-examples",out _))throw new Exception("Removed example catalogue route remains");
     if(page=="scan"&&wizard.TryControlRect("scan-hosts",out _))throw new Exception("Redundant scan route remains");
    }

    // Exercise the actual credits routes and pointer actions, including every original notice page.
    void CreditCapture(string name){
     HideWindowControls();CheckCaptionFit(root.transform);MenuOverlay.Apply(root.transform);Layer(root.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
     var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;
     File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());
    }
    void CreditPress(string name){
     if(name=="back"){
      var window=PanelWindowController.Windows.Single(w=>w.Standalone&&w.Target==wizard.transform);EditModeLifecycle.Invoke(window,"LateUpdate");
      var backFrame=window.ControlFrame;var backPoint=backFrame.TransformPoint(window.BackRect.center);var backRay=new Ray(backPoint-backFrame.forward*.2f,backFrame.forward);
      if(!window.Hit(backRay,out var handle,out _)||handle!=PanelWindowController.Handle.Back||!window.Pointer(backRay,true,true))throw new Exception("Credits window Back action missed");window.Release();return;
     }
     if(!wizard.Interactive||!wizard.TryControlRect(name,out var bounds))throw new Exception("Credits control unavailable: "+name);
     var point=wizard.transform.TransformPoint(bounds.center);var ray=new Ray(point-wizard.transform.forward*.2f,wizard.transform.forward);
     if(!wizard.Pointer(ray,true,true))throw new Exception("Credits pointer missed: "+name);wizard.Pointer(ray,false,false);wizard.Release();
    }
    show.Invoke(wizard,new object[]{"local-library"});CreditPress("data-credits");
    if(wizard.Page!="data-credits")throw new Exception("Library credits did not navigate through its production handler");
    var creditsAsset=Resources.Load<TextAsset>("RerunXR/Examples/DataCredits");if(creditsAsset==null)throw new Exception("Dataset credits resource missing");
    var creditCatalogue=JsonUtility.FromJson<DataCreditsCatalogue>(creditsAsset.text);
    if(creditCatalogue.recordings.Length!=6||!creditCatalogue.recordings.Select(c=>c.id).OrderBy(x=>x).SequenceEqual(SixRecordingProof.Ids.OrderBy(x=>x)))throw new Exception("Credits list differs from the replacement catalogue");
    var boundary=UiLocalization.Text("App code: MIT. Recordings retain their own licences.");
    if(!root.GetComponentsInChildren<Text>().Any(t=>t.text==boundary))throw new Exception("App and dataset license boundary missing");
    foreach(var credit in creditCatalogue.recordings)if(!wizard.TryControlRect("data-credit-"+credit.id,out _))throw new Exception("Missing dataset credit: "+credit.id);
    CreditCapture("data-credits");var creditReport=new JArray();
    foreach(var credit in creditCatalogue.recordings){
     CreditPress("data-credit-"+credit.id);if(wizard.Page!="data-credit"||wizard.DataCreditPageIndex!=0||wizard.DataCreditPageCount<1)throw new Exception("Dataset detail did not open: "+credit.id);
     int count=wizard.DataCreditPageCount;string displayed=wizard.DataCreditDisplayedText;
     if(count!=1||wizard.TryControlRect("credit-next",out _)||wizard.TryControlRect("credit-previous",out _))throw new Exception("Recording credit must be one concise page without pagination");
     CreditCapture("data-credit-"+credit.id);
     foreach(var value in new[]{credit.creator,credit.license})if(!string.IsNullOrEmpty(value)&&!displayed.Contains(value))throw new Exception("Dataset attribution omitted: "+credit.id);
     if(credit.asset_credits!=null)foreach(var asset in credit.asset_credits)foreach(var value in new[]{asset.title,asset.creator,asset.license})if(!displayed.Contains(value))throw new Exception("Model attribution omitted: "+credit.id);
     if(string.IsNullOrWhiteSpace(credit.creator)||string.IsNullOrWhiteSpace(credit.license)||string.IsNullOrWhiteSpace(credit.changes))throw new Exception("Full retained attribution fields absent: "+credit.id);
     if(credit.license.Trim()=="MIT")throw new Exception("Dataset incorrectly presented as app MIT code: "+credit.id);
     bool pending=credit.rights?.distribution_cleared!=true;
     if(pending&&!displayed.Contains(UiLocalization.Text("Recording permission is pending.")))throw new Exception("Pending recording permission hidden: "+credit.id);
     if(DataCreditsText.WebLink(credit.source_url)!=wizard.TryControlRect("credit-source",out _)||DataCreditsText.WebLink(credit.license_url)!=wizard.TryControlRect("credit-licence",out _))throw new Exception("Credits source/licence links differ from safe declared links");
     if((credit.id=="go2-moving"||credit.id=="nuscenes")&&string.IsNullOrWhiteSpace(credit.original_notice_text))throw new Exception("Full original recording notice missing: "+credit.id);
     creditReport.Add(new JObject{["id"]=credit.id,["pages"]=count,["exact_original_notice_retained_separately"]=!string.IsNullOrEmpty(credit.original_notice_text),["pending_permission_visible"]=pending,["concise_creator_license_and_model_attribution"]=true});
     CreditPress("back");if(wizard.Page!="data-credits")throw new Exception("Credits Back lost the dataset list");
    }
    CreditPress("back");if(wizard.Page!="local-library")throw new Exception("Credits Back did not return to the local library");
    report.Add(new JObject{["page"]="data-credits-production",["dataset_code_licence_boundary"]=true,["source_and_licence_buttons_inspected_without_browser_launch"]=true,["recordings"]=creditReport});

    root.SetActive(false);
    foreach(var type in new[]{typeof(TablePanelRenderer),typeof(GraphPanelRenderer),typeof(BarChartPanelRenderer),typeof(StateTimelinePanelRenderer),typeof(RecordedTextPanelRenderer),typeof(AudioPanelRenderer),typeof(SeriesPanelRenderer),typeof(ReplayWorkspacePanels),typeof(TensorPanelRenderer),typeof(PlaybackLinkPanel),typeof(GeoMapPanelRenderer),typeof(SelectionPanelRenderer),typeof(TeleopPad)}){
     HideWindowControls();var panelObject=type==typeof(SelectionPanelRenderer)?new GameObject(type.Name,typeof(RectTransform)):new GameObject(type.Name,typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
     try{
      if(panelObject.GetComponent<Canvas>()!=null)panelObject.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
      var panel=panelObject.AddComponent(type);var initialize=type.GetMethod("Initialize");
      MotionSystem Workspace(){var value=panelObject.GetComponent<MotionSystem>()??panelObject.AddComponent<MotionSystem>();value.enabled=false;value.theme=theme;value.SetReducedMotion(true);return value;}
      var arguments=initialize.GetParameters().Select(parameter=>parameter.ParameterType==typeof(Camera)?(object)camera:parameter.ParameterType==typeof(Transform)?(object)camera.transform:parameter.ParameterType==typeof(Shader)?(object)Shader.Find("RerunXR/GeoFeatures"):parameter.ParameterType==typeof(Func<ulong,Texture>)?(object)(Func<ulong,Texture>)(_=>Texture2D.blackTexture):parameter.ParameterType==typeof(MotionSystem)?(object)Workspace():parameter.ParameterType==typeof(RerunTheme)?(object)theme:parameter.ParameterType==typeof(TMPro.TMP_FontAsset)?TMPro.TMP_Settings.defaultFontAsset:parameter.ParameterType==typeof(string)?"Recorded panel — long source title":parameter.ParameterType==typeof(uint)?(object)0u:parameter.ParameterType==typeof(ulong)?(object)0UL:parameter.ParameterType==typeof(long)?(object)0L:parameter.ParameterType==typeof(bool)?(object)false:parameter.ParameterType==typeof(Action<long,long>)?(object)(Action<long,long>)((a,b)=>{}):parameter.HasDefaultValue?parameter.DefaultValue:null).ToArray();
      initialize.Invoke(panel,arguments);foreach(var canvas in panelObject.GetComponentsInChildren<Canvas>()){canvas.enabled=true;var group=canvas.GetComponent<CanvasGroup>();if(group!=null)group.alpha=1;}if(panel is PlaybackLinkPanel)((Canvas)type.GetField("chipCanvas",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(panel)).enabled=false;if(panel is TeleopPad) ((Canvas)type.GetField("collapsedCanvas",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(panel)).enabled=false;CheckControlRouting(panel,theme);foreach(var caption in panelObject.GetComponentsInChildren<UiButtonCaption>())caption.Refresh();foreach(var window in PanelWindowController.Windows.ToArray())if(window!=null){var widgets=(GameObject)typeof(PanelWindowController).GetField("widgets",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window);if(widgets!=null){widgets.SetActive(false);Layer(widgets.transform,0);}}panelObject.transform.position=Vector3.forward*.7f;panelObject.transform.localScale=Vector3.one*.0006f;Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
      var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,type.Name+"-empty.png"),pixels.EncodeToPNG());
      if(panel is ReplayWorkspacePanels entities){
       var catalog=new JObject{["store_id"]="ui-populated",["entities"]=new JArray(Enumerable.Range(1,32).Select(i=>new JObject{["entity_idx"]=i,["path"]="/world/navigation/recorded_source_"+i,["source"]="recording"}))};
       var layout=JObject.Parse("{\"source\":\"recording\",\"root_container\":99,\"views\":[{\"view_id\":0,\"class\":\"Spatial3D\",\"name\":\"Spatial scene\"},{\"view_id\":1,\"class\":\"EntityTree\",\"name\":\"Entities\"},{\"view_id\":2,\"class\":\"Spatial2D\",\"name\":\"Color image\"},{\"view_id\":3,\"class\":\"TimeSeries\",\"name\":\"Commanded motion\"}],\"containers\":[{\"container_id\":99,\"kind\":\"Horizontal\",\"children\":[{\"view_id\":0,\"share\":1},{\"view_id\":1,\"share\":1},{\"view_id\":2,\"share\":1},{\"view_id\":3,\"share\":1}]}]}");
       entities.Apply(layout,catalog,Enumerable.Range(1,32).Where(i=>i%2==1).Select(i=>new RerunXR.Client.SceneEntity{entity_idx=(uint)i,view_id=0,kind="points"}));if(entities.CatalogEntryCount!=16||entities.VisibleSourceIds.Any(id=>id%2==0))throw new Exception("Entity screenshot includes rows without visibility controls");entities.CameraAvailable=key=>key.EntityIndex==1;entities.SetSelected(new RerunXR.Client.PresentationKey(0,1));entities.SetQualityControls(10,true);
       foreach(bool quality in new[]{false,true}){entities.SetSplatControls(1000000,2,quality);Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,quality?"entities-quality.png":"entities-populated.png"),pixels.EncodeToPNG());}
      }
      if(panel is PlaybackLinkPanel link){
       typeof(PlaybackLinkPanel).GetMethod("EditGroup",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(link,null);Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
       previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,"linked-keyboard.png"),pixels.EncodeToPNG());
       foreach(var key in link.KeyboardControlBounds)if(key.width<60||key.height<60||!PlaybackLinkPanel.PanelRect.Contains(key.center))throw new Exception("Linked keyboard control undersized or clipped");
      }
      if(panel is RecordedTextPanelRenderer documentPanel){
       documentPanel.Apply(RerunXR.Client.RecordedDocument.Read(new JObject{["entity_idx"]=1,["entity_path"]="/README",["text"]="# Example recording\n\nExplore the recorded scene. Use the timeline to play, seek and inspect samples.\n\n![Preview](resource:RerunXR/Brand/AppIcon)",["media_type"]="text/markdown",["truncated"]=false}));
       if(panelObject.GetComponentInChildren<IllustratedDocument>().ImageCount!=1)throw new Exception("Illustrated README lost its embedded image");Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
       previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,"readme.png"),pixels.EncodeToPNG());
       var ordinary=new JObject{["entity_idx"]=1,["entity_path"]="/document",["text"]=string.Join("\n",Enumerable.Repeat("A normal document row",14)),["media_type"]="text/markdown",["truncated"]=false};
       documentPanel.Apply(RerunXR.Client.RecordedDocument.Read(ordinary));
       if(documentPanel.IsReadme||documentPanel.VisibleRows!=10||documentPanel.GraphicAt(7).fontSize!=22||documentPanel.GraphicAt(7).rectTransform.anchoredPosition.y!=-79)throw new Exception("README to document transition retained the excerpt layout");
       foreach(var image in panelObject.GetComponentsInChildren<RawImage>(true))if(image.gameObject.activeInHierarchy)throw new Exception("README media leaked into an ordinary document");
       ordinary["entity_path"]="/README";documentPanel.Apply(RerunXR.Client.RecordedDocument.Read(ordinary));ordinary["entity_path"]="/document";documentPanel.Apply(RerunXR.Client.RecordedDocument.Read(ordinary));
       if(documentPanel.IsReadme||documentPanel.VisibleRows!=10)throw new Exception("Equal-text entity switch did not restore ordinary document rows");
      }
     }finally{UnityEngine.Object.DestroyImmediate(panelObject);}
    }

    var presenterObject=new GameObject("Timeline audit owner");
    try{
     var presenter=presenterObject.AddComponent<WorkspacePresenter>();presenter.theme=theme;presenter.view=camera;
     foreach(bool wrist in new[]{false,true}){
      HideWindowControls();var panelObject=new GameObject("Timeline audit",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
      try{
       if(panelObject.GetComponent<Canvas>()!=null)panelObject.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var panel=panelObject.AddComponent<TimelinePanel>();panel.CompactWrist=wrist;panel.Initialize(presenter,panelObject.GetComponent<CanvasGroup>());panelObject.transform.position=Vector3.forward*.7f;panelObject.transform.localScale=Vector3.one*(wrist?.00024f:.0006f);Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
       var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,wrist?"wrist-timeline.png":"timeline.png"),pixels.EncodeToPNG());
      }finally{UnityEngine.Object.DestroyImmediate(panelObject);}
     }
    }finally{UnityEngine.Object.DestroyImmediate(presenterObject);}
    File.WriteAllText(Path.Combine(output,"renders.json"),report.ToString());
    foreach(var pair in TimelinePanel.ControlBounds)if(pair.Value.width>0&&pair.Value.x<1000&&!TimelinePanel.PanelRect.Contains(pair.Value.center))throw new Exception("Timeline control outside panel: "+pair.Key);
    UiSurfaceOrientationVerification.Check();MultiPointerVerification.Check();HandOcclusionVerification.Check();UiHandDragVerification.Check();ExamplePresentationVerification.Verify(camera,theme);MenuSpatialImageVerification.Check(Path.Combine(output,"menu-spatial"));
    RerunXR.Presentation.Editor.RecordedPanelRenderingVerification.Verify(Path.Combine(output,"recorded-plot.png"));
    File.WriteAllText(Path.Combine(output,"verification.json"),"{\"result\":\"passed\"}");Debug.Log("RERUN_XR_UI_AUDIT_PASS");UiSynchronousVerificationBatch.Exit(0);
   }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
  }
 }
}
#endif
