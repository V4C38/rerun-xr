using System;
using System.IO;
using System.Reflection;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>SDK source bytes are independently asserted by the server test. This
    /// supplement exercises actual skeleton-kind renderer routing, pixels and PickPass.</summary>
    [InitializeOnLoad] public static class SkeletonPickVerification
    {
        const string Active="rerunxr.skeleton.pick.active";
        static EditorApplication.CallbackFunction tick;
        static SkeletonPickVerification(){EditorApplication.update+=Begin;}
        public static void VerifyAndExit(){UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;}
        static void Begin(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;SessionState.SetBool(Active,false);Run(()=>EditorApplication.Exit(0),error=>{Debug.LogException(error);EditorApplication.Exit(1);});}
        static void Require(bool value,string reason){if(!value)throw new InvalidOperationException("Skeleton GPU: "+reason);}
        static void Set(object owner,string name,object value)=>owner.GetType().GetField(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance).SetValue(owner,value);
        static byte[] Frame(){using(var stream=new MemoryStream()){using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)){
            writer.Write(System.Text.Encoding.ASCII.GetBytes("LINE"));writer.Write((ushort)0);writer.Write((ushort)0);writer.Write(9ul);writer.Write(9u);writer.Write(52);
            writer.Write(1u);writer.Write(2u);writer.Write(4u);writer.Write(1.5f);writer.Write(0u);writer.Write(2u);
            foreach(float value in new[]{-.5f,0,2,.5f,0,2})writer.Write(value);writer.Write(0xff0000ffu);
        }return stream.ToArray();}}
        public static void Run(Action success,Action<Exception> failure)
        {
            GameObject root=null,cameraRoot=null;GpuResidency residency=null;GraphicsBuffer args=null;RenderTexture target=null;Texture2D pixels=null;Material material=null;RerunTheme theme=null;PickPass pass=null;PointRenderer points=null;
            Action cleanup=()=>{if(tick!=null){EditorApplication.update-=tick;tick=null;}pass?.Dispose();AsyncGPUReadback.WaitAllRequests();residency?.Dispose();if(points!=null){typeof(PointRenderer).GetProperty("Residency").SetValue(points,null);points.PoseResources?.Dispose();typeof(PointRenderer).GetProperty("PoseResources").SetValue(points,null);Set(points,"args",null);}args?.Dispose();if(root!=null)UnityEngine.Object.DestroyImmediate(root);if(cameraRoot!=null)UnityEngine.Object.DestroyImmediate(cameraRoot);if(target!=null)RenderTexture.ReleaseTemporary(target);if(pixels!=null)UnityEngine.Object.DestroyImmediate(pixels);if(material!=null)UnityEngine.Object.DestroyImmediate(material);if(theme!=null)UnityEngine.Object.DestroyImmediate(theme);};
            try{
                root=new GameObject("Skeleton presentation proof");root.SetActive(false);cameraRoot=new GameObject("Skeleton isolated camera");var camera=cameraRoot.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=1;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.allowHDR=false;camera.allowMSAA=false;camera.cullingMask=1<<29;
                target=RenderTexture.GetTemporary(128,128,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);camera.targetTexture=target;
                points=root.AddComponent<PointRenderer>();var motion=root.AddComponent<MotionSystem>();theme=ScriptableObject.CreateInstance<RerunTheme>();motion.theme=theme;motion.requested=true;motion.reducedMotion=true;double now=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)motion.EvaluateAt(now+i*.1);points.motion=motion;points.view=camera;points.RenderLayer=29;
                residency=new GpuResidency(GpuResidency.SlotBytes);typeof(PointRenderer).GetProperty("Residency").SetValue(points,residency);typeof(PointRenderer).GetProperty("PoseResources").SetValue(points,new InstancePoseResources());args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,1,16);args.SetData(new[]{0u,1u,0u,0u});Set(points,"args",args);
                var bytes=Frame();var cache=new BlobCache(4096);cache.Add(9,bytes);while(!residency.ApplyLines(new[]{9ul},cache,65536)){}
                var line=root.AddComponent<RoboticsLineRenderer>();material=new Material(Shader.Find("RerunXR/Lines")){enableInstancing=true};line.material=material;line.points=points;line.motion=motion;line.Visible.Add(9);
                var entity=new SceneEntity{kind="skeleton",entity_idx=9,view_id=0,blob_ids=new[]{9ul},resource_blob_ids=Array.Empty<ulong>(),SelectionOffer=71,SelectionTime=0,Parameters=new JObject{{"entity_path","/world/person"},{"role","keypoint_skeleton"},{"view_origin","/"},{"view_coordinates","RDF"}}};
                line.SetScene(new[]{entity});Require(line.PickDraws(0).Count()==1,"skeleton LINE uploaded but omitted from presentation");Require(!line.PickDraws(1).Any(),"skeleton leaked to independent view");
                pixels=new Texture2D(128,128,TextureFormat.RGBA32,false,true);pass=root.AddComponent<PickPass>();pass.points=points;pass.lines=line;pass.shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/Pick.compute");pass.Initialize();
                bool completed=false;string error=null;pass.Completed+=hit=>{try{Require(hit.Kind==PickPrimitiveKind.Line&&hit.Key.EntityIndex==9&&hit.PrimitiveIndex==0&&hit.BlobId==9&&hit.OfferId==71&&hit.SampleTime==0,"source skeleton identity/line index provenance changed");Require(Math.Abs(hit.Position[0])<1e-5&&Math.Abs(hit.Position[1])<1e-5&&Math.Abs(hit.Position[2]-2)<1e-5,"source skeleton coordinate mismatch");completed=true;}catch(Exception e){error=e.Message;}};pass.Failed+=reason=>error=reason;pass.Missed+=_=>error="skeleton production pick missed";
                pass.RequestPick(0,"/",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),0,()=>true,171,0,71);
                int frames=0,stage=0;double deadline=EditorApplication.timeSinceStartup+10;
                tick=()=>{try{
                    if(error!=null)throw new InvalidOperationException(error);if(EditorApplication.timeSinceStartup>deadline)throw new TimeoutException("Skeleton GPU production proof timed out");
                    line.RenderPass();camera.Render();pass.RenderPreparedView(0,camera);frames++;
                    if(stage==0&&completed&&frames>=3){var previous=RenderTexture.active;try{RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();}finally{RenderTexture.active=previous;}int red=0;foreach(var pixel in pixels.GetPixels32())if(pixel.r>200&&pixel.g<20&&pixel.b<20)red++;Require(red>=50,"actual skeleton renderer produced no red connection pixels: "+red);
                        line.Visible.Clear();Require(!line.PickDraws(0).Any(),"hidden skeleton remained pickable");stage=1;frames=0;
                    }else if(stage==1&&frames>=2){var previous=RenderTexture.active;try{RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();}finally{RenderTexture.active=previous;}Require(pixels.GetPixels32().All(pixel=>pixel.r<20&&pixel.g<20&&pixel.b<20),"hidden skeleton still renders");line.Visible.Add(9);Require(line.PickDraws(0).Single().BlobId==9,"reopen failed immutable skeleton resource reuse");Require(!pass.RetainedBlobIds.Any(),"completed skeleton pick retained resource loans");cleanup();Debug.Log("RERUN_XR_SKELETON_PICK_GPU_PASS productionPixels=true hidden=true immutableReuse=true");success();}
                }catch(Exception e){cleanup();failure(e);}};EditorApplication.update+=tick;
            }catch(Exception error){cleanup();failure(error);}
        }
    }
}
