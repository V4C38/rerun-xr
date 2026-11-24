#if UNITY_EDITOR
using System;using UnityEngine;using UnityEngine.UI;
namespace RerunXR.Presentation.Editor {
 public static class WristOverlayVerification {
  public static void Check(){var root=new GameObject("Wrist overlay camera",typeof(Camera));var camera=root.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<29;camera.orthographic=true;camera.orthographicSize=1;camera.transform.position=new Vector3(0,0,-2);camera.backgroundColor=Color.black;camera.clearFlags=CameraClearFlags.SolidColor;var target=new RenderTexture(128,128,24);target.Create();camera.targetTexture=target;var read=new Texture2D(128,128,TextureFormat.RGBA32,false);var prior=RenderTexture.active;var theme=ScriptableObject.CreateInstance<RerunTheme>();
   var opaque=new Material(Shader.Find("Universal Render Pipeline/Unlit"));opaque.SetColor("_BaseColor",Color.black);var background=GameObject.CreatePrimitive(PrimitiveType.Quad);background.layer=29;background.transform.localScale=Vector3.one*2;background.GetComponent<Renderer>().sharedMaterial=opaque;
   var wrist=new GameObject("Actual wrist Canvas",typeof(RectTransform),typeof(Canvas));var canvas=wrist.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.worldCamera=camera;canvas.overrideSorting=true;canvas.sortingOrder=32760;wrist.transform.position=new Vector3(0,0,.5f);wrist.transform.localScale=Vector3.one*.001f;wrist.GetComponent<RectTransform>().sizeDelta=Vector2.one*1000;
   RerunPanelChrome.Surface(wrist.transform,"Wrist surface",new Rect(-250,-250,500,500),new Color(.1f,.2f,.7f,1),20);var text=RerunPanelChrome.Label(wrist.transform,"UI",new Rect(-150,40,300,180),theme,140);text.alignment=TextAnchor.MiddleCenter;text.color=Color.white;foreach(var child in wrist.GetComponentsInChildren<Transform>())child.gameObject.layer=29;WristOverlay.Apply(wrist.transform);
   try{Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;read.ReadPixels(new Rect(0,0,128,128),0,0);read.Apply();var center=read.GetPixel(64,60);int white=0;for(int y=48;y<80;y++)for(int x=48;x<80;x++){var p=read.GetPixel(x,y);if(p.r>.8f&&p.g>.8f&&p.b>.8f)white++;}if(center.b<.6f||center.a<.99f||white<3)throw new InvalidOperationException("Canvas wrist overlay failed: "+center+" font pixels "+white);Debug.Log("RERUN_XR_WRIST_OVERLAY_GPU_PASS actual sorted Canvas and text above nearer opaque world");}
   finally{RenderTexture.active=prior;camera.targetTexture=null;foreach(var value in new UnityEngine.Object[]{root,background,wrist,opaque,theme,read,target})UnityEngine.Object.DestroyImmediate(value);}
  }
 }
}
#endif
