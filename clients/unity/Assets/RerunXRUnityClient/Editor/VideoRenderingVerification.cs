#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    public static class VideoRenderingVerification
    {
        public static void VerifyAndExit(){try{Verify();UnityEditor.EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}}
        public static void Verify()
        {
            var root=new GameObject("Video graphics proof",typeof(Canvas));var cameraRoot=new GameObject("Video proof camera",typeof(Camera));Texture2D y=null,uv=null,capture=null;Material material=null;RenderTexture target=null;
            try
            {
                root.layer=31;var canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.GetComponent<RectTransform>().sizeDelta=new Vector2(128,128);root.transform.localScale=Vector3.one/128;root.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var child=new GameObject("Production YUV pixels",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));child.layer=31;child.transform.SetParent(root.transform,false);var image=child.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(128,128);
                y=new Texture2D(2,2,TextureFormat.R8,false,true){filterMode=FilterMode.Point};uv=new Texture2D(2,2,TextureFormat.RG16,false,true){filterMode=FilterMode.Point};byte[] luma={16,81,145,235},chroma={128,128,90,240,54,34,128,128};y.LoadRawTextureData(luma);uv.LoadRawTextureData(chroma);y.Apply();uv.Apply();
                material=new Material(Shader.Find("RerunXR/VideoYuv"));image.texture=y;image.material=material;material.SetTexture("_UvTex",uv);
                var camera=cameraRoot.GetComponent<Camera>();camera.cullingMask=1<<31;camera.orthographic=true;camera.orthographicSize=.5f;camera.aspect=1;camera.transform.position=new Vector3(0,0,-2);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;camera.nearClipPlane=.1f;camera.farClipPlane=4;canvas.worldCamera=camera;
                target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;capture=new Texture2D(128,128,TextureFormat.RGBAFloat,false,true);
                var golden=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/video-yuv/pinned-wgsl.json"))))["linear_rgba"];
                float worst=0;for(int matrix=1;matrix<=2;matrix++)for(int range=0;range<=1;range++)
                {
                    material.SetInteger("_Matrix",matrix);material.SetInteger("_FullRange",range);image.SetMaterialDirty();Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();}finally{RenderTexture.active=previous;}
                    for(int i=0;i<4;i++){var yy=(luma[i]-(range==0?16f:0))/(range==0?219:255);var u=(chroma[i*2]-128f)/(range==0?224:255);var v=(chroma[i*2+1]-128f)/(range==0?224:255);var expected=matrix==2?new Vector3(yy+1.575f*v,yy-.187f*u-.468f*v,yy+1.856f*u):new Vector3(yy+1.402f*v,yy-.344f*u-.714f*v,yy+1.772f*u);for(int c=0;c<3;c++)expected[c]=Mathf.GammaToLinearSpace(Mathf.Clamp01(expected[c]));var oracleIndex=((matrix-1)*2+range)*8*4+new[]{0,2,3,1}[i]*4;expected=new Vector3(golden[oracleIndex].Value<float>(),golden[oracleIndex+1].Value<float>(),golden[oracleIndex+2].Value<float>());var actual=capture.GetPixel(i%2*64+32,i/2*64+32);var delta=Mathf.Max(Mathf.Abs(actual.r-expected.x),Mathf.Abs(actual.g-expected.y),Mathf.Abs(actual.b-expected.z));worst=Mathf.Max(worst,delta);if(delta>.003f)throw new InvalidOperationException($"Video production YUV matrix{matrix} range{range} quadrant{i}: expected{expected} actual{actual} delta{delta}");}
                }
                Debug.Log($"RERUN_XR_VIDEO_GRAPHICS_PASS standards=4 quadrants=16 worst_delta={worst:R} shader=production_uGUI integer_uniforms=true");
            }
            finally{if(target!=null){target.Release();UnityEngine.Object.DestroyImmediate(target);}foreach(var item in new UnityEngine.Object[]{capture,y,uv,material,root,cameraRoot})if(item!=null)UnityEngine.Object.DestroyImmediate(item);}
        }
    }
}
#endif
