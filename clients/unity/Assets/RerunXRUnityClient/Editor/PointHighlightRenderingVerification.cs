using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad] public static class PointHighlightRenderingVerification
    {
        const string Active="rerunxr.point-highlight.active",Deadline="rerunxr.point-highlight.deadline";static EditorApplication.CallbackFunction tick;
        static PointHighlightRenderingVerification(){EditorApplication.update+=Enter;}
        public static void Run(){UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(3).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Enter(){if(!SessionState.GetBool(Active,false))return;if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0"))){SessionState.SetBool(Active,false);EditorApplication.Exit(1);return;}if(!EditorApplication.isPlaying)return;SessionState.SetBool(Active,false);Begin();}
        static byte[] Frame(ulong id,uint owner)
        {
            using var memory=new MemoryStream();using(var w=new BinaryWriter(memory,System.Text.Encoding.UTF8,true)){
                w.Write(System.Text.Encoding.ASCII.GetBytes("PNTS"));w.Write((ushort)1);w.Write((ushort)0);w.Write(id);w.Write(owner);w.Write(60);
                foreach(var value in new[]{0f,0f,2f,0f,0f,2f,0f,0f,0f})w.Write(value);w.Write(1u);w.Write(1u);w.Write(.2f);for(int i=0;i<4;i++)w.Write((ushort)0);w.Write(0xffffffffu);
            }return memory.ToArray();
        }
        static byte[] PoseFrame()
        {
            using var memory=new MemoryStream();using(var w=new BinaryWriter(memory,System.Text.Encoding.UTF8,true)){
                w.Write(System.Text.Encoding.ASCII.GetBytes("POSE"));w.Write((ushort)1);w.Write((ushort)0);w.Write(3ul);w.Write(42u);w.Write(56);w.Write(0x80000001u);w.Write(1u);
                foreach(var value in new[]{-1f,0,0,0,1,0,.25f,0,1,-.5f,0,0})w.Write(value);
            }return memory.ToArray();
        }
        static SceneEntity Entity(uint view,uint owner,ulong blob,float x)=>new SceneEntity{view_id=view,entity_idx=owner,kind="points",blob_ids=new[]{blob},resource_blob_ids=Array.Empty<ulong>(),Parameters=new JObject{{"entity_path","/source/"+owner},{"root_from_geometry",new JArray(1,0,0,0,1,0,0,0,1,x,0,0)},{"view_origin","/"},{"view_coordinates","RDF"},{"view_from_root",new JArray(1,0,0,0,1,0,0,0,1,0,0,0)}}};
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Point highlight GPU: "+reason);}
        static void WriteResult(object value){var root=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");if(root==null)return;var path=Path.Combine(root,"point-highlight");Directory.CreateDirectory(path);File.WriteAllText(Path.Combine(path,"verification.json"),Newtonsoft.Json.JsonConvert.SerializeObject(value,Newtonsoft.Json.Formatting.Indented));}
        static void Begin()
        {
            var root=new GameObject("Production point highlight proof");root.SetActive(false);var cameraRoot=new GameObject("Point highlight camera");var camera=cameraRoot.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=1.2f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.allowMSAA=false;
            var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var pixels=new Texture2D(128,128,TextureFormat.RGBAFloat,false,true);
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var motion=root.AddComponent<MotionSystem>();motion.theme=theme;motion.requested=true;motion.reducedMotion=true;
            var point=root.AddComponent<PointRenderer>();point.motion=motion;point.view=camera;point.lod=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/PointLod.compute");var material=new Material(Shader.Find("RerunXR/Points"));point.material=material;
            root.SetActive(true);var now=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)motion.EvaluateAt(now+i*.1);motion.ContentReady=true;
            var original=new[]{Entity(0,42,1,-.6f),Entity(7,42,1,0),Entity(0,99,2,.6f)};point.SetScene(original);var cache=new BlobCache(4096);cache.Add(1,Frame(1,42));cache.Add(2,Frame(2,99));while(!point.Apply(new[]{1ul,2ul},cache,4096)){}
            var pick=root.AddComponent<PickPass>();pick.shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/Pick.compute");pick.points=point;pick.Initialize();int hover=0,click=0,stage=0,stable=0,proofs=0;double end=EditorApplication.timeSinceStartup+30;string error=null;
            pick.Completed+=_=>click++;pick.HoverCompleted+=hit=>{try{Need(hit.Key.Equals(original[0].Key)&&hit.Kind==PickPrimitiveKind.Point,"Hover resolved wrong original source/view");point.SetHovered(hit.Key);hover++;}catch(Exception e){error=e.ToString();}};pick.Failed+=reason=>error=reason;
            Action cleanup=()=>{EditorApplication.update-=tick;pick.Dispose();AsyncGPUReadback.WaitAllRequests();UnityEngine.Object.DestroyImmediate(root);camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(theme);};
            tick=()=>{try{
                Need(EditorApplication.timeSinceStartup<end,"Timed out stage "+stage);if(error!=null)throw new InvalidOperationException(error);if(stage==1&&hover==1)point.SetHovered(original[0].Key);point.RenderPass();pick.RenderPreparedView(0,camera);camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();RenderTexture.active=prior;
                Color Rim(int center)=>pixels.GetPixel(center+9,64);var blue=new Color32(24,106,221,255);var expected=((Color)blue).linear;
                void Selected(Color value){Need(Mathf.Abs(value.r-expected.r)<.02f&&Mathf.Abs(value.g-expected.g)<.02f&&Mathf.Abs(value.b-expected.b)<.02f,"Selected rim differs from Blue.500: "+value);proofs++;}
                if(++stable<3)return;stable=0;
                if(stage==0){Need(Rim(32).r>.5&&Rim(64).r>.5&&Rim(96).r>.5,"Unselected source pixels missing");proofs+=3;pick.RequestHover(0,"/",Matrix4x4.identity,new Ray(new Vector3(-.6f,0,0),Vector3.forward),0,()=>true);stage=1;return;}
                if(stage==1){if(hover==0)return;Need(click==0,"Hover emitted a selecting click");Need(Rim(32).b>Rim(32).r+.15f&&Rim(64).r>.5&&Rim(96).r>.5,"Hover leaked through shared blob/view identity");proofs+=4;point.SetSelected(original[0].Key);stage=2;return;}
                if(stage==2){Selected(Rim(32));Selected(Rim(64));Need(Rim(96).r>.5,"Selection leaked to independent source");Need(pixels.GetPixel(32,64).r>.95,"Rim replaced original point center");proofs+=2;cache.Add(3,PoseFrame());while(!point.PoseResources.Apply(new[]{3ul},cache,4096)){}original[0].resource_blob_ids=new[]{3ul};original[0].Parameters["pose_blob_id"]=3ul;original[0].Parameters["pose_count"]=1;point.SetScene(original.ToArray());while(!point.Apply(new[]{1ul,2ul},cache,4096)){}stage=20;return;}
                if(stage==20){Selected(Rim(32));Selected(Rim(64));Need(point.PoseResources.ResourceCount==1,"Actual reflected/sheared POSE resource missing");proofs++;point.SetScene(new[]{original[1],original[2]});while(!point.Apply(new[]{1ul,2ul},cache,4096)){}stage=3;return;}
                if(stage==3){Need(pixels.GetPixel(32,64).maxColorComponent<.02f,"Hidden source/view retained a highlighted draw");Selected(Rim(64));proofs++;point.ClearHover();point.SetSelected(null);point.SetScene(original);while(!point.Apply(new[]{1ul,2ul},cache,4096)){}stage=4;return;}
                if(stage==4){Need(Rim(32).r>.5&&Rim(64).r>.5&&Rim(96).r>.5,"Reverse/clear retained highlight");proofs+=3;point.SetScene(Array.Empty<SceneEntity>());while(!point.Apply(Array.Empty<ulong>(),cache,4096)){}stage=21;return;}
                if(stage==21){Need(point.LastDrawPairs==0&&pixels.GetPixel(32,64).maxColorComponent<.02f&&pixels.GetPixel(64,64).maxColorComponent<.02f&&pixels.GetPixel(96,64).maxColorComponent<.02f,"Source clear left highlighted geometry");proofs+=4;point.SetScene(original);while(!point.Apply(new[]{1ul,2ul},cache,4096)){}stage=22;return;}
                if(stage==22){Need(Rim(32).r>.5&&Rim(64).r>.5&&Rim(96).r>.5,"Reverse seek resurrected a stale highlight");proofs+=3;
                    // A click always takes priority over an already queued hover, in the same bounded arenas.
                    pick.RequestHover(0,"/",Matrix4x4.identity,new Ray(new Vector3(-.6f,0,0),Vector3.forward),0,()=>true);pick.RequestPick(0,"/",Matrix4x4.identity,new Ray(new Vector3(.6f,0,0),Vector3.forward),0,()=>true,100);Need(pick.RequestHover(0,"/",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),0,()=>true)==0,"Hover displaced a pending selecting click");stage=5;return;}
                if(stage==5){if(click==0)return;Need(hover==1&&click==1,"Canceled hover published or click was duplicated");proofs+=2;WriteResult(new{result="passed",assertion_checks=proofs,production_point_shader_pixels=true,shared_source_views=true,hover_no_select=true,reflected_sheared_pose=true,hidden_reverse_clear=true,click_priority=true,hardware_verified=false});cleanup();Debug.Log("RERUN_XR_POINT_HIGHLIGHT_GPU_PASS checks="+proofs+" source_view_shared_blob_no_hover_select_click_priority");EditorApplication.Exit(0);}
            }catch(Exception e){WriteResult(new{result="failed",stage,error=e.ToString(),hardware_verified=false});cleanup();Debug.LogException(e);EditorApplication.Exit(1);}};
            EditorApplication.update+=tick;
        }
    }
}
