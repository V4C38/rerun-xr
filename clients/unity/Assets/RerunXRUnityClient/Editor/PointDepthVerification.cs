using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad] public static class PointDepthVerification
    {
        const string Active="rerunxr.point-depth.active";
        static PointDepthVerification(){EditorApplication.update+=Enter;}
        public static void Run(){UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;}
        static void Enter(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;SessionState.SetBool(Active,false);Verify();}
        static byte[] Frame(ulong id,float x,uint color)
        {
            using var memory=new MemoryStream();using(var w=new BinaryWriter(memory,System.Text.Encoding.UTF8,true)){
                w.Write(System.Text.Encoding.ASCII.GetBytes("PNTS"));w.Write((ushort)1);w.Write((ushort)0);w.Write(id);w.Write((uint)id);w.Write(60);
                foreach(float f in new[]{x,0f,2f,x,0f,2f,0f,0f,0f})w.Write(f);
                w.Write(1u);w.Write(1u);w.Write(.2f);for(int i=0;i<4;i++)w.Write((ushort)0);w.Write(color);
            }return memory.ToArray();
        }
        static SceneEntity Entity(uint id)=>new SceneEntity{view_id=0,entity_idx=id,kind="points",blob_ids=new[]{(ulong)id},resource_blob_ids=Array.Empty<ulong>(),Parameters=new JObject()};
        static void Verify()
        {
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"point-depth");Directory.CreateDirectory(output);
            try{
                var cameraRoot=new GameObject("Point overlap verification camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.5f;camera.aspect=1;camera.nearClipPlane=.05f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
                var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var pixels=new Texture2D(128,128,TextureFormat.RGBA32,false,true);
                var root=new GameObject("Production overlapping points");root.SetActive(false);var theme=ScriptableObject.CreateInstance<RerunTheme>();var motion=root.AddComponent<MotionSystem>();motion.theme=theme;motion.requested=true;motion.reducedMotion=true;
                var points=root.AddComponent<PointRenderer>();points.motion=motion;points.view=camera;points.RenderLayer=29;points.lod=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/PointLod.compute");var material=new Material(Shader.Find("RerunXR/Points"));points.material=material;root.SetActive(true);points.enabled=false;
                double now=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)motion.EvaluateAt(now+i*.1);motion.ContentReady=true;
                var cache=new BlobCache(4096);cache.Add(1,Frame(1,-.08f,0xff0000ff));cache.Add(2,Frame(2,.08f,0xffff0000));int checks=0;
                for(int eye=-1;eye<=1;eye++)for(int order=0;order<2;order++){
                    camera.transform.position=new Vector3(eye*.032f,0,0);camera.transform.LookAt(new Vector3(0,0,2));
                    points.SetScene(order==0?new[]{Entity(1),Entity(2)}:new[]{Entity(2),Entity(1)});while(!points.Apply(new[]{1ul,2ul},cache,4096)){}
                    points.RenderPass();camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();RenderTexture.active=prior;
                    File.WriteAllBytes(Path.Combine(output,"overlap-eye"+eye+"-order"+order+".png"),pixels.EncodeToPNG());
                    var left=pixels.GetPixel(54,64);var right=pixels.GetPixel(74,64);
                    if(left.r<.6f||left.b>.05f||right.b<.6f||right.r>.05f)throw new InvalidOperationException("Overlapping sphere surface depends on draw order: eye="+eye+" order="+order+" left="+left+" right="+right);
                    checks+=2;
                }
                camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(root);target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(theme);
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="passed",["pixel_checks"]=checks,["production_shader"]=true,["eyes_and_reversed_draw_order"]=true,["hardware_verified"]=false}.ToString());EditorApplication.Exit(0);
            }catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="failed",["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
