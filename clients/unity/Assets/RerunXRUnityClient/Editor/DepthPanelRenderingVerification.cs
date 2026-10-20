#if UNITY_EDITOR
using System;
using System.IO;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production uGUI vertex/fragment path, independent analytical grayscale pixels.</summary>
    public static class DepthPanelRenderingVerification
    {
        public static void VerifyAndExit()
        {
            try{Verify();UnityEditor.EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}
        }
        public static void Verify()
        {
            // Two source rows, native U16 values 0,250,500,1000. The 2D zero is visible black.
            byte[] bytes;
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(new byte[]{68,80,84,72});writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(991UL);writer.Write(1u);writer.Write(20u);
                writer.Write((ushort)2);writer.Write((ushort)2);writer.Write(1u);writer.Write(1000f);foreach(var value in new ushort[]{0,250,500,1000})writer.Write(value);bytes=stream.ToArray();
            }
            var tile=new DepthTile(bytes);var cache=new BlobCache(4096);cache.Add(tile.Header.BlobId,bytes);
            var root=new GameObject("Depth UI render proof",typeof(Canvas));var cameraRoot=new GameObject("Depth UI proof camera",typeof(Camera));Material material=null;RenderTexture target=null;Texture2D capture=null;
            try
            {
                root.layer=31;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;var rectangle=root.GetComponent<RectTransform>();rectangle.sizeDelta=new Vector2(512,384);root.transform.localScale=Vector3.one/512;root.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var child=new GameObject("Scalar pixels",typeof(RectTransform),typeof(CanvasRenderer),typeof(DepthPanelGraphic));child.layer=31;child.transform.SetParent(root.transform,false);var graphic=child.GetComponent<DepthPanelGraphic>();graphic.rectTransform.sizeDelta=new Vector2(512,384);graphic.raycastTarget=false;
                material=new Material(Shader.Find("RerunXR/DepthPanel"));graphic.material=material;
                var parameters=new DepthPanelParameters{source_resolution=new[]{2,2},image_from_pixel=new float[]{1,0,0,1,0,0}};graphic.SetGeometry(parameters,new Rect(-256,-192,512,384));
                using(var residency=new GpuResidency(GpuResidency.SlotBytes))
                {
                    while(!residency.ApplyDepth(new[]{tile.Header.BlobId},cache,64)){}
                    DepthGpu.Bind(material,residency.Depth(tile.Header.BlobId));material.SetInteger("_ScalarExponent",0);material.SetVector("_DepthRange",new Vector4(0,1000,0,0));material.SetInteger("_Colormap",1);material.SetInteger("_Filter",1);graphic.SetMaterialDirty();
                    var camera=cameraRoot.GetComponent<Camera>();camera.cullingMask=1<<31;camera.orthographic=true;camera.orthographicSize=.375f;camera.aspect=4f/3;camera.transform.position=new Vector3(0,0,-2);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.123f,.456f,.789f,1);canvas.worldCamera=camera;camera.nearClipPlane=.1f;camera.farClipPlane=4;
                    target=new RenderTexture(512,384,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Canvas.ForceUpdateCanvases();
                    var mesh=graphic.canvasRenderer.GetMesh();Debug.Log($"DEPTH_UI_DIAGNOSTIC verts={mesh.vertexCount} bounds={mesh.bounds} culled={graphic.canvasRenderer.cull} materials={graphic.canvasRenderer.materialCount} map={material.GetInteger("_Colormap")} dtype={material.GetInteger("_DepthDataType")} graphicRect={graphic.rectTransform.rect} canvasScale={root.transform.lossyScale}");camera.Render();
                    var previous=RenderTexture.active;try{RenderTexture.active=target;capture=new Texture2D(512,384,TextureFormat.RGBAFloat,false,true);capture.ReadPixels(new Rect(0,0,512,384),0,0);capture.Apply();}finally{RenderTexture.active=previous;}
                    var raw=new[]{0f,.25f,.5f,1f};var locations=new[]{new Vector2Int(128,288),new Vector2Int(384,288),new Vector2Int(128,96),new Vector2Int(384,96)};
                    for(var i=0;i<4;i++){var srgb=raw[i];var expected=srgb<=.04045f?srgb/12.92f:Mathf.Pow((srgb+.055f)/1.055f,2.4f);var actual=capture.GetPixel(locations[i].x,locations[i].y);Require(Mathf.Abs(actual.r-expected)<.002f&&Mathf.Abs(actual.g-expected)<.002f&&Mathf.Abs(actual.b-expected)<.002f,$"uGUI quadrant{i}: expected{expected:R} actual{actual}");}
                    Debug.Log("RERUN_XR_DEPTH_UI_PIXELS_PASS quadrants=4 zero_visible=true shared_DPTH=true shader=production_uGUI");
                }
            }
            finally{if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}if(capture!=null)UnityEngine.Object.DestroyImmediate(capture);if(material!=null)UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraRoot);}
        }
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Depth panel pixels: "+message);}
    }
}
#endif
