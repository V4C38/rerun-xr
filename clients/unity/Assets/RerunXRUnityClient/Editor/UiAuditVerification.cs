#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor {
 public static class UiAuditVerification {
  static void HideWindowControls(){foreach(var canvas in Resources.FindObjectsOfTypeAll<Canvas>())if(canvas.gameObject.scene.IsValid()&&canvas.name=="Window controls"){canvas.enabled=false;canvas.gameObject.SetActive(false);}}
  static void Layer(Transform root,int layer){foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=layer;}
  public static void Run(){
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
   var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit");Directory.CreateDirectory(output);
   var theme=ScriptableObject.CreateInstance<RerunTheme>();var cameraObject=new GameObject("UI audit camera",typeof(Camera));cameraObject.tag="MainCamera";
   var root=new GameObject("UI audit",typeof(RectTransform));var target=new RenderTexture(1400,1200,24);var pixels=new Texture2D(1400,1200,TextureFormat.RGBA32,false);
   try{
    var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<29;camera.orthographic=true;camera.orthographicSize=.36f;camera.aspect=1400f/1200;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.14f,.16f);camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.targetTexture=target;target.Create();
    var wizard=root.AddComponent<ConnectWizard>();wizard.Initialize(theme,(credentials,cancellation)=>Task.CompletedTask);root.transform.position=Vector3.forward*.7f;
    BundledRecordingInfo Example(string id,string title){var value=new BundledRecordingInfo();typeof(BundledRecordingInfo).GetProperty("Id").SetValue(value,id);typeof(BundledRecordingInfo).GetProperty("Title").SetValue(value,title);return value;}
    var examples=new[]{Example("mri","MRI volume"),Example("urdf","URDF robot"),Example("go2","Go2 movement"),Example("arkit","ARKitScenes")};
    wizard.ConfigureBundledExamples(()=>examples,(_,__)=>Task.CompletedTask);
    var show=typeof(ConnectWizard).GetMethod("Show",BindingFlags.Instance|BindingFlags.NonPublic);var report=new JArray();
    foreach(var page in new[]{"home","connect","pin-hosts","manual","scan","local-library","settings","recent-hosts","panels","resource-cache","recording-catalogue","recordings","compare","recovery"}){
     HideWindowControls();if(page=="recovery")wizard.ShowRecovery(RerunXR.Client.RecoveryPhase.RetryRequired,"Connection interrupted. Retry or return Home.");else show.Invoke(wizard,new object[]{page});Canvas.ForceUpdateCanvases();
     foreach(var window in PanelWindowController.Windows.ToArray())if(window!=null){var widgets=(GameObject)typeof(PanelWindowController).GetField("widgets",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window);if(widgets!=null){widgets.SetActive(window.isActiveAndEnabled);Layer(widgets.transform,window.isActiveAndEnabled?29:0);}if(window.isActiveAndEnabled)window.SendMessage("LateUpdate",SendMessageOptions.DontRequireReceiver);}
     Layer(root.transform,29);Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,page+".png"),pixels.EncodeToPNG());
     var texts=root.GetComponentsInChildren<Text>().Where(t=>t.gameObject.activeInHierarchy&&!string.IsNullOrWhiteSpace(t.text)).ToArray();
     report.Add(new JObject{["page"]=page,["text_count"]=texts.Length,["labels"]=new JArray(texts.Select(t=>t.text))});
     if(page=="home"&&!texts.Any(t=>t.text=="Connect to Rerun Desktop"))throw new Exception("Home connection label missing");
     if(page=="local-library"&&wizard.ShowExampleContent&&(!wizard.TryControlRect("example-open-arkit",out var arkit)||!wizard.TryControlRect("example-open-go2",out var go2)||arkit.y<=go2.y))throw new Exception("ARKitScenes and Go2 must share page one in that order");
     if(page=="scan"&&wizard.TryControlRect("scan-hosts",out _))throw new Exception("Redundant scan route remains");
    }

    root.SetActive(false);
    foreach(var type in new[]{typeof(TablePanelRenderer),typeof(GraphPanelRenderer),typeof(BarChartPanelRenderer),typeof(StateTimelinePanelRenderer),typeof(RecordedTextPanelRenderer),typeof(AudioPanelRenderer),typeof(SeriesPanelRenderer),typeof(ReplayWorkspacePanels),typeof(TensorPanelRenderer),typeof(PlaybackLinkPanel)}){
     HideWindowControls();var panelObject=new GameObject(type.Name,typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
     try{
      panelObject.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
      var panel=panelObject.AddComponent(type);var initialize=type.GetMethod("Initialize");
      var arguments=initialize.GetParameters().Select(parameter=>parameter.ParameterType==typeof(MotionSystem)?(object)panelObject.AddComponent<MotionSystem>():parameter.ParameterType==typeof(RerunTheme)?(object)theme:parameter.ParameterType==typeof(TMPro.TMP_FontAsset)?TMPro.TMP_Settings.defaultFontAsset:parameter.ParameterType==typeof(string)?"Recorded panel — long source title":parameter.ParameterType==typeof(uint)?(object)0u:parameter.ParameterType==typeof(ulong)?(object)0UL:parameter.ParameterType==typeof(long)?(object)0L:parameter.ParameterType==typeof(bool)?(object)false:parameter.ParameterType==typeof(Action<long,long>)?(object)(Action<long,long>)((a,b)=>{}):parameter.HasDefaultValue?parameter.DefaultValue:null).ToArray();
      initialize.Invoke(panel,arguments);if(panel is ReplayWorkspacePanels browser)browser.SetFilter("");foreach(var window in PanelWindowController.Windows.ToArray())if(window!=null){var widgets=(GameObject)typeof(PanelWindowController).GetField("widgets",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(window);if(widgets!=null){widgets.SetActive(false);Layer(widgets.transform,0);}}panelObject.transform.position=Vector3.forward*.7f;panelObject.transform.localScale=Vector3.one*.0006f;Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
      var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,type.Name+"-empty.png"),pixels.EncodeToPNG());
     }finally{UnityEngine.Object.DestroyImmediate(panelObject);}
    }

    var presenterObject=new GameObject("Timeline audit owner");
    try{
     var presenter=presenterObject.AddComponent<WorkspacePresenter>();presenter.theme=theme;presenter.view=camera;
     foreach(bool wrist in new[]{false,true}){
      HideWindowControls();var panelObject=new GameObject("Timeline audit",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
      try{
       panelObject.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var panel=panelObject.AddComponent<TimelinePanel>();panel.CompactWrist=wrist;panel.Initialize(presenter,panelObject.GetComponent<CanvasGroup>());panelObject.transform.position=Vector3.forward*.7f;panelObject.transform.localScale=Vector3.one*(wrist?.00024f:.0006f);Layer(panelObject.transform,29);Canvas.ForceUpdateCanvases();camera.Render();
       var previous=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1400,1200),0,0);pixels.Apply();RenderTexture.active=previous;File.WriteAllBytes(Path.Combine(output,wrist?"wrist-timeline.png":"timeline.png"),pixels.EncodeToPNG());
      }finally{UnityEngine.Object.DestroyImmediate(panelObject);}
     }
    }finally{UnityEngine.Object.DestroyImmediate(presenterObject);}
    File.WriteAllText(Path.Combine(output,"renders.json"),report.ToString());
    foreach(var pair in TimelinePanel.ControlBounds)if(pair.Value.width>0&&pair.Value.x<1000&&!TimelinePanel.PanelRect.Contains(pair.Value.center))throw new Exception("Timeline control outside panel: "+pair.Key);
    HandOcclusionVerification.Check();UiHandDragVerification.Check();
    RerunXR.Presentation.Editor.RecordedPanelRenderingVerification.Verify(Path.Combine(output,"recorded-plot.png"));
    File.WriteAllText(Path.Combine(output,"verification.json"),"{\"result\":\"passed\"}");Debug.Log("RERUN_XR_UI_AUDIT_PASS");EditorApplication.Exit(0);
   }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
  }
 }
}
#endif
