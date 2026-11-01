using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor
{
    public static class HandOcclusionVerification
    {
        public static void Check()
        {
            var cameraObject=new GameObject("Hand occlusion test camera",typeof(Camera));var canvasObject=new GameObject("Hand occlusion UI",typeof(RectTransform),typeof(Canvas));
            var sphere=GameObject.CreatePrimitive(PrimitiveType.Sphere);var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32);var pixels=new Texture2D(128,128,TextureFormat.RGBA32,false);
            var material=new Material(Resources.Load<Shader>("XRHands/HandOcclusion"));
            try
            {
                target.antiAliasing=4;target.Create();var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.5f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.clear;camera.allowHDR=false;camera.allowMSAA=true;camera.cullingMask=1<<29;camera.targetTexture=target;
                var canvas=canvasObject.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.worldCamera=camera;canvasObject.transform.position=Vector3.forward;canvasObject.layer=29;
                var graphic=RerunPanelChrome.Surface(canvasObject.transform,"Occluded UI",new Rect(-.4f,-.4f,.8f,.8f),Color.blue,0);graphic.gameObject.layer=29;
                sphere.layer=29;sphere.transform.position=new Vector3(0,0,.5f);sphere.transform.localScale=Vector3.one*.2f;sphere.GetComponent<Renderer>().sharedMaterial=material;
                Color32[] Read(){Canvas.ForceUpdateCanvases();camera.Render();var old=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();RenderTexture.active=old;return pixels.GetPixels32();}
                sphere.SetActive(false);var reference=Read();sphere.SetActive(true);var masked=Read();
                if(reference[64*128+64].a<240)throw new InvalidOperationException("UI alpha reference was not opaque");
                if(masked[64*128+64].a>16||masked[64*128+16].a<240)throw new InvalidOperationException("Hand depth does not reveal passthrough through UI");
                if(System.Linq.Enumerable.Count(System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(masked,p=>p.a)))<8)throw new InvalidOperationException("Hand edge has no fractional MSAA coverage");
                var output=Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT");if(output!=null){Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,"hand-depth-mask.png"),pixels.EncodeToPNG());}
                WristOverlay.Apply(canvasObject.transform);
                var overlay=Read();if(overlay[64*128+64].a<240||overlay[64*128+64].b<200)throw new InvalidOperationException("Wrist controls were erased by the hand cutout");
                Debug.Log("RERUN_XR_HAND_DEPTH_PASS UI is masked without painting a virtual hand");
            }
            finally{UnityEngine.Object.DestroyImmediate(sphere);UnityEngine.Object.DestroyImmediate(canvasObject);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
    }
}
