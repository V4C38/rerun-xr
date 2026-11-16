#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
 public static class ResearchVehicleVerification
 {
  static string Hash(string path){using var algorithm=System.Security.Cryptography.SHA256.Create();return string.Concat(algorithm.ComputeHash(File.ReadAllBytes(path)).Select(value=>value.ToString("x2")));}
  static void RenderMenu(ResearchVehiclePresentation vehicle,Camera camera,string output){
   var center=new Bounds();bool first=true;var renderers=vehicle.GetComponentsInChildren<Renderer>();foreach(var renderer in renderers){if(first){center=renderer.bounds;first=false;}else center.Encapsulate(renderer.bounds);}
   var rotation=Quaternion.Euler(18,30,0);var inverse=Quaternion.Inverse(rotation);var bounds=new Bounds();first=true;
   foreach(var filter in vehicle.GetComponentsInChildren<MeshFilter>())foreach(var vertex in filter.sharedMesh.vertices){var point=inverse*(filter.transform.TransformPoint(vertex)-center.center);if(first){bounds=new Bounds(point,Vector3.zero);first=false;}else bounds.Encapsulate(point);}
   float scale=Mathf.Min(512*.74f/bounds.size.x,288*.80f/bounds.size.y);camera.orthographicSize=288/(2*scale);camera.aspect=512f/288;camera.transform.rotation=rotation;camera.transform.position=center.center-camera.transform.forward*2+camera.transform.up*(288*.01f/scale);
   var target=new RenderTexture(512,288,24,RenderTextureFormat.ARGB32){antiAliasing=4};target.Create();camera.targetTexture=target;camera.backgroundColor=new Color(28/255f,37/255f,48/255f,1);camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;var color=new Texture2D(512,288,TextureFormat.RGBA32,false);color.ReadPixels(new Rect(0,0,512,288),0,0);color.Apply();File.WriteAllBytes(Path.Combine(output,"menu-color.png"),color.EncodeToPNG());RenderTexture.active=prior;
   var original=renderers.Select(renderer=>renderer.sharedMaterial).ToArray();var depthMaterial=new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/RerunXRUnityClient/Editor/ResearchVehicleDepth.shader"));depthMaterial.SetVector("_DepthRange",new Vector4(2+bounds.min.z,bounds.size.z,0,0));foreach(var renderer in renderers)renderer.sharedMaterial=depthMaterial;
   var depthTarget=new RenderTexture(512,288,24,RenderTextureFormat.RFloat);depthTarget.Create();camera.targetTexture=depthTarget;camera.backgroundColor=Color.white;camera.Render();RenderTexture.active=depthTarget;var depth=new Texture2D(512,288,TextureFormat.RFloat,false,true);depth.ReadPixels(new Rect(0,0,512,288),0,0);depth.Apply();RenderTexture.active=prior;
   using(var writer=new BinaryWriter(File.Create(Path.Combine(output,"menu-depth.f32"))))foreach(float value in depth.GetRawTextureData<float>())writer.Write(value);
   for(int i=0;i<renderers.Length;i++)renderers[i].sharedMaterial=original[i];
   string source="Assets/RerunXRUnityClient/Resources/RerunXR/Brand/ResearchVehicle/index.json";File.WriteAllText(Path.Combine(output,"menu-provenance.json"),"{\"material_manifest_sha256\":\""+Hash(source)+"\",\"color_sha256\":\""+Hash(Path.Combine(output,"menu-color.png"))+"\",\"depth_sha256\":\""+Hash(Path.Combine(output,"menu-depth.f32"))+"\",\"width\":512,\"height\":288,\"depth_origin\":\"bottom-left\",\"production_shader\":true}");
   camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(color);UnityEngine.Object.DestroyImmediate(depth);UnityEngine.Object.DestroyImmediate(depthMaterial);target.Release();depthTarget.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(depthTarget);
  }

  public static void Run(){
   string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"recording-intros/vehicle");Directory.CreateDirectory(output);
   try{
    foreach(var path in Directory.GetFiles("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/ResearchVehicle","*.png")){
     var importer=(TextureImporter)AssetImporter.GetAtPath(path);bool color=path.EndsWith("-albedo.png",StringComparison.Ordinal);if(importer.sRGBTexture!=color){importer.sRGBTexture=color;importer.SaveAndReimport();}
    }
    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);var vehicle=ResearchVehiclePresentation.Create(null);vehicle.SetOpacity(1);
    var renderers=vehicle.GetComponentsInChildren<Renderer>();if(renderers.Length<20||renderers.Select(r=>r.sharedMaterial).Distinct().Count()<20)throw new Exception("Vehicle material groups lost");
    var camera=new GameObject("Vehicle review camera",typeof(Camera)).GetComponent<Camera>();camera.orthographic=true;camera.orthographicSize=.24f;camera.aspect=1.5f;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.08f,.09f,.11f,1);camera.nearClipPlane=.01f;camera.farClipPlane=10;
    var target=new RenderTexture(1200,800,24);target.Create();camera.targetTexture=target;
    foreach(var pair in new[]{("front-quarter",new Vector3(-.65f,.38f,-.65f)),("rear-quarter",new Vector3(.65f,.34f,.65f))}){
     camera.transform.position=pair.Item2;camera.transform.LookAt(new Vector3(0,.11f,0));camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;var pixels=new Texture2D(1200,800,TextureFormat.RGBA32,false);pixels.ReadPixels(new Rect(0,0,1200,800),0,0);pixels.Apply();RenderTexture.active=prior;File.WriteAllBytes(Path.Combine(output,pair.Item1+".png"),pixels.EncodeToPNG());UnityEngine.Object.DestroyImmediate(pixels);
    }
    RenderMenu(vehicle,camera,output);
    File.WriteAllText(Path.Combine(output,"verification.json"),"{\"result\":\"passed\",\"material_groups\":"+renderers.Length+",\"production_renderer\":true,\"physical_headset_verified\":false}");EditorApplication.Exit(0);
   }catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
  }
 }
}
#endif
