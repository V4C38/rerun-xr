#if UNITY_EDITOR
using System;using UnityEngine;
namespace RerunXR.Presentation.Editor {
 public static class WristOverlayVerification {
  public static void Check(){var root=new GameObject("Wrist overlay camera",typeof(Camera));var camera=root.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<30;camera.orthographic=true;camera.orthographicSize=1;camera.transform.position=new Vector3(0,0,-2);camera.backgroundColor=Color.black;camera.clearFlags=CameraClearFlags.SolidColor;var target=new RenderTexture(64,64,24);target.Create();camera.targetTexture=target;var read=new Texture2D(64,64,TextureFormat.RGBA32,false);var prior=RenderTexture.active;GameObject Quad(string name,float z,float size,Material material){var go=GameObject.CreatePrimitive(PrimitiveType.Quad);go.name=name;go.layer=30;go.transform.position=new Vector3(0,0,z);go.transform.localScale=Vector3.one*size;go.GetComponent<Renderer>().sharedMaterial=material;return go;}
   var opaque=new Material(Shader.Find("Universal Render Pipeline/Unlit"));opaque.SetColor("_BaseColor",Color.black);var mask=new Material(Resources.Load<Shader>("XRHands/HandOcclusion"));var ui=new Material(Resources.Load<Shader>("WristOverlay"));var background=Quad("Opaque world",0,2,opaque);var hand=Quad("Real hand cutout",-.1f,1.5f,mask);var wrist=Quad("Wrist UI behind world",.5f,.5f,ui);
   try{camera.Render();RenderTexture.active=target;read.ReadPixels(new Rect(0,0,64,64),0,0);read.Apply();var center=read.GetPixel(32,32);var cutout=read.GetPixel(18,32);if(center.r<.9f||center.a<.99f||cutout.a>.1f)throw new InvalidOperationException("Wrist over world/hand composite failed: "+center+" / "+cutout);Debug.Log("RERUN_XR_WRIST_OVERLAY_GPU_PASS world and real-hand cutout stay behind opaque wrist UI");}
   finally{RenderTexture.active=prior;camera.targetTexture=null;foreach(var value in new UnityEngine.Object[]{root,background,hand,wrist,opaque,mask,ui,read,target})UnityEngine.Object.DestroyImmediate(value);}
  }
 }
}
#endif
