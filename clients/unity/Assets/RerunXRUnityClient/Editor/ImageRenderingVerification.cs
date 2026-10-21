#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Actual production uGUI batching, material/stencil/filter metadata,
    /// linear alpha blending and recycled overlay meshes. Analytic pixels are
    /// independent of the conversion implementation and texture sampler.</summary>
    public static class ImageRenderingVerification
    {
        public static void VerifyAndExit(){try{Verify();UnityEditor.EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);UnityEditor.EditorApplication.Exit(1);}}
        static void Require(bool condition,string detail){if(!condition)throw new InvalidOperationException("Image graphics: "+detail);}
        static float Linear(float s)=>s<=.04045f?s/12.92f:Mathf.Pow((s+.055f)/1.055f,2.4f);
        static void Equal(Color a,Color e,string detail,float tolerance=.012f){Require(Mathf.Abs(a.r-e.r)<tolerance&&Mathf.Abs(a.g-e.g)<tolerance&&Mathf.Abs(a.b-e.b)<tolerance,detail+" expected="+e+" actual="+a);}
        public static void Verify()
        {
            var root=new GameObject("Image production UI proof",typeof(Canvas));var cameraRoot=new GameObject("Image UI isolated camera",typeof(Camera));var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,false);Material material=null;RenderTexture target=null;Texture2D capture=null;
            try
            {
                root.layer=31;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;var rectangle=root.GetComponent<RectTransform>();rectangle.sizeDelta=new Vector2(256,256);root.transform.localScale=Vector3.one/256;
                var clipRoot=new GameObject("Actual RectMask2D",typeof(RectTransform),typeof(RectMask2D));clipRoot.layer=31;clipRoot.transform.SetParent(root.transform,false);clipRoot.GetComponent<RectTransform>().sizeDelta=new Vector2(256,256);
                var child=new GameObject("Filtered immutable image",typeof(RectTransform),typeof(CanvasRenderer),typeof(FilteredImageGraphic));child.layer=31;child.transform.SetParent(clipRoot.transform,false);var graphic=child.GetComponent<FilteredImageGraphic>();graphic.rectTransform.sizeDelta=new Vector2(256,256);material=new Material(Shader.Find("RerunXR/ImagePanel"));graphic.Initialize(material);graphic.SetFilters(1,2);graphic.texture=texture;
                texture.LoadRawTextureData(new byte[]{255,0,0,255,0,255,0,128,0,0,255,255,128,128,128,64});texture.Apply();
                var camera=cameraRoot.GetComponent<Camera>();camera.cullingMask=1<<31;camera.orthographic=true;camera.orthographicSize=.5f;camera.aspect=1;camera.transform.position=new Vector3(0,0,-2);camera.clearFlags=CameraClearFlags.SolidColor;var background=new Color(.12f,.23f,.34f,1);camera.backgroundColor=background;background=QualitySettings.activeColorSpace==ColorSpace.Linear?background.linear:background;camera.nearClipPlane=.1f;camera.farClipPlane=4;canvas.worldCamera=camera;
                target=new RenderTexture(256,256,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;capture=new Texture2D(256,256,TextureFormat.RGBAFloat,false,true);
                void Render(){Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,256,256),0,0);capture.Apply();}finally{RenderTexture.active=previous;}var output=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");if(!string.IsNullOrEmpty(output)){var folder=Path.Combine(output,"images");Directory.CreateDirectory(folder);var png=new Texture2D(256,256,TextureFormat.RGBA32,false,false);try{png.SetPixels(capture.GetPixels().Select(color=>color.gamma).ToArray());png.Apply();File.WriteAllBytes(Path.Combine(folder,"image-graphics.png"),png.EncodeToPNG());}finally{UnityEngine.Object.DestroyImmediate(png);}}}
                Render();var alpha=128f/255;var grayAlpha=64f/255;var gray=Linear(128f/255);var expected=new[]{new Color(1,0,0,1),new Color(background.r*(1-alpha),alpha+background.g*(1-alpha),background.b*(1-alpha),1),new Color(0,0,1,1),new Color(gray*grayAlpha+background.r*(1-grayAlpha),gray*grayAlpha+background.g*(1-grayAlpha),gray*grayAlpha+background.b*(1-grayAlpha),1)};
                var locations=new[]{new Vector2Int(64,192),new Vector2Int(192,192),new Vector2Int(64,64),new Vector2Int(192,64)};for(int i=0;i<4;i++)Equal(capture.GetPixel(locations[i].x,locations[i].y),expected[i],"nearest source row+alpha quadrant"+i);
                graphic.SetFilters(2,2);Render();var fx=(128.5f/256*2-.5f);var fy=((1-128.5f/256)*2-.5f);var color00=new Color(1,0,0,1);var color10=new Color(0,alpha,0,alpha);var color01=new Color(0,0,1,1);var color11=new Color(gray*grayAlpha,gray*grayAlpha,gray*grayAlpha,grayAlpha);var premult=Color.Lerp(Color.Lerp(color00,color10,fx),Color.Lerp(color01,color11,fx),fy);Equal(capture.GetPixel(128,128),new Color(premult.r+background.r*(1-premult.a),premult.g+background.g*(1-premult.a),premult.b+background.b*(1-premult.a),1),"premultiplied linear interpolation");
                // A single shared material serves graphics with independent UV1
                // filters. Mutating one graphic must never mutate the other's.
                graphic.SetFilters(3,2);Render();Require(graphic.canvasRenderer.GetMesh().uv2[0].x==3,"bicubic filter was lost in Canvas batching metadata");
                // For a2x2 image with clamped edges the four Catmull-Rom
                // coefficients collapse independently to w(t)=.5t+1.5t²−t³.
                // This analytic expectation imports no production sampler.
                float Cubic(float t)=>.5f*t+1.5f*t*t-t*t*t;
                var bx=96.5f/256*2-.5f;var by=(1-160.5f/256)*2-.5f;
                var cubic=Color.Lerp(Color.Lerp(color00,color10,Cubic(bx)),Color.Lerp(color01,color11,Cubic(bx)),Cubic(by));
                Equal(capture.GetPixel(96,160),new Color(cubic.r+background.r*(1-cubic.a),cubic.g+background.g*(1-cubic.a),cubic.b+background.b*(1-cubic.a),1),"production bicubic premultiplied Catmull-Rom pixel");
                var overlayRoot=new GameObject("Source 2D geometry",typeof(RectTransform),typeof(CanvasRenderer),typeof(ImageOverlayGraphic));overlayRoot.layer=31;overlayRoot.transform.SetParent(clipRoot.transform,false);var overlay=overlayRoot.GetComponent<ImageOverlayGraphic>();overlay.rectTransform.sizeDelta=new Vector2(256,256);overlay.raycastTarget=false;
                var primitives=new[]{new ImageOverlayGraphic.Primitive{Kind="point",Positions=new[]{Vector2.zero},Color=new Color32(255,255,0,255),Radius=12},new ImageOverlayGraphic.Primitive{Kind="path",Positions=new[]{new Vector2(-120,-70),new Vector2(120,-70)},Color=new Color32(0,255,255,255),Radius=4},new ImageOverlayGraphic.Primitive{Kind="arrow",Positions=new[]{new Vector2(-70,60),new Vector2(70,60)},Color=new Color32(255,0,255,255),Radius=4}};
                overlay.SetCanvasPrimitives(primitives);Render();Equal(capture.GetPixel(128,128),new Color(1,1,0,1),"point center");Equal(capture.GetPixel(128,58),new Color(0,1,1,1),"strip body");Equal(capture.GetPixel(128,188),new Color(1,0,1,1),"arrow shaft");Require(overlay.GeometryVertices==59&&overlay.ReducedPrimitives==0,"whole overlay primitive vertex accounting");
                clipRoot.GetComponent<RectTransform>().sizeDelta=new Vector2(128,128);Render();Equal(capture.GetPixel(16,128),background,"actual RectMask2D clips image and overlays");
                overlay.SetCanvasPrimitives(Array.Empty<ImageOverlayGraphic.Primitive>());Require(overlay.GeometryVertices==0,"cleared overlay retained vertices");
                Debug.Log("RERUN_XR_IMAGE_GRAPHICS_PASS source_alpha=4 linear_filter=true bicubic_pixel=true overlays=3 clipped=true clear=true");
            }
            finally{if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}foreach(var item in new UnityEngine.Object[]{capture,material,texture,root,cameraRoot})if(item!=null)UnityEngine.Object.DestroyImmediate(item);}
        }
    }
}
#endif
