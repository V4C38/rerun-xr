#if UNITY_EDITOR
using System.IO;using System.Linq;using RerunXR.Presentation;using UnityEngine;
namespace RerunXR.Spikes.Editor {
 public static class DocumentationCapture {
  public static void Capture(WorkspacePresenter presenter,string path){
   var overlays=UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(canvas=>canvas.name=="Tracking notification"||canvas.name=="Screen menu").Select(canvas=>(Canvas:canvas,Enabled:canvas.enabled)).ToArray();
   var target=new RenderTexture(1600,1200,24);var image=new Texture2D(1600,1200,TextureFormat.RGB24,false);var camera=presenter.view;var oldTarget=camera.targetTexture;var oldRotation=camera.transform.rotation;float oldFov=camera.fieldOfView;var oldActive=RenderTexture.active;
   try{
    foreach(var overlay in overlays)overlay.Canvas.enabled=false;
    presenter.points.SendMessage("LateUpdate");presenter.lines.SendMessage("LateUpdate");presenter.meshes.SendMessage("LateUpdate");presenter.instances.SendMessage("LateUpdate");
    camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,1600,1200),0,0);image.Apply();Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllBytes(path,image.EncodeToJPG(88));
   }finally{foreach(var overlay in overlays)if(overlay.Canvas!=null)overlay.Canvas.enabled=overlay.Enabled;camera.targetTexture=oldTarget;camera.transform.rotation=oldRotation;camera.fieldOfView=oldFov;RenderTexture.active=oldActive;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(image);}
  }
 }
}
#endif
