#if UNITY_EDITOR
using System;using System.IO;using System.Reflection;using System.Threading;using System.Threading.Tasks;using RerunXR.Presentation;using UnityEditor;using UnityEditor.SceneManagement;using UnityEngine;
namespace RerunXR.Spikes.Editor {
 [InitializeOnLoad] public static class DocumentArtworkBake {
  const string Key="rerunxr.document.artwork";static int index,stable;static double nextReport;static Task opening;static string[] Sources=>SessionState.GetBool(Key+".urdf",false)?new[]{"urdf"}:new[]{"arkit-scenes","urdf","dicom-mri-full"};
  static DocumentArtworkBake(){EditorApplication.update+=Update;}
  public static void RunUrdf(){SessionState.SetBool(Key+".urdf",true);Begin();}
  public static void Run(){SessionState.SetBool(Key+".urdf",false);Begin();}
  static void Begin(){Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING",null);Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";SessionState.SetBool(Key,true);EditorApplication.isPlaying=true;}
  static void Update(){if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;try{
   var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;if(EditorApplication.timeSinceStartup>nextReport){nextReport=EditorApplication.timeSinceStartup+5;Debug.Log("ARTWORK_PROGRESS source="+index+" stable="+stable+" ready="+p.Ready+" loading="+p.Loading+" opening="+p.OpeningComplete+" status="+p.Status);}
   if(opening!=null){if(!opening.IsCompleted)return;opening.GetAwaiter().GetResult();opening=null;stable=1;}
   if(stable==0){opening=p.OpenLocalPackageAsync(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT"),Sources[index]),CancellationToken.None,true);return;}
   if(!p.Ready||p.Loading||!p.OpeningComplete||++stable<12)return;
   Save(p,Sources[index].Replace("-full",""));stable=0;index++;if(index==Sources.Length){SessionState.SetBool(Key,false);EditorApplication.Exit(0);}
  }catch(Exception e){SessionState.SetBool(Key,false);Debug.LogException(e);EditorApplication.Exit(1);}}
  static void Save(WorkspacePresenter p,string name){
   object[] args={new Bounds()};if(!(bool)typeof(WorkspacePresenter).GetMethod("TryWorkspaceWorldBounds",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(p,args))throw new Exception("Missing illustration geometry");var bounds=(Bounds)args[0];var camera=p.view;float size=Mathf.Max(.01f,bounds.extents.magnitude);camera.transform.SetPositionAndRotation(bounds.center+new Vector3(1,.65f,-1).normalized*size*3,Quaternion.LookRotation(-new Vector3(1,.65f,-1),Vector3.up));camera.orthographic=true;camera.orthographicSize=size*1.2f;camera.aspect=1.6f;camera.cullingMask=1<<30;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.clear;camera.nearClipPlane=.001f;camera.farClipPlane=Mathf.Max(100,size*10);
   foreach(var component in p.points.GetComponents<MonoBehaviour>()){var f=component.GetType().GetField("RenderLayer");if(f!=null&&f.FieldType==typeof(int))f.SetValue(component,30);}
   var target=new RenderTexture(1024,640,24,RenderTextureFormat.ARGB32);target.Create();var pixels=new Texture2D(1024,640,TextureFormat.RGBA32,false);var old=RenderTexture.active;camera.targetTexture=target;p.RenderForReview();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1024,640),0,0);pixels.Apply();File.WriteAllBytes("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/"+name+"Illustration.png",pixels.EncodeToPNG());RenderTexture.active=old;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);Debug.Log("DOCUMENT_ARTWORK_SAVED "+name);
  }
 }
}
#endif
