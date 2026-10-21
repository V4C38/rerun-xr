#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor {
 public static class VolumeLifecycleVerification {
  static int errors;
  static void Log(string message,string trace,LogType type){if(type==LogType.Error||type==LogType.Exception||type==LogType.Assert)errors++;}
  static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Volume lifecycle: "+why);}
  public static void Run(){
   GameObject pending=null;VolumeResidency residency=null;
   var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("SSD builds required"),"volume-lifecycle");Directory.CreateDirectory(output);
   Application.logMessageReceived+=Log;
   try {
    const string path="Assets/RerunXRUnityClient/Settings/Volume.mat";
    var before=File.ReadAllBytes(path);var original=AssetDatabase.LoadAssetAtPath<Material>(path);Need(original!=null,"serialized material missing");
    pending=new GameObject("Uninitialized volume ownership proof");var renderer=pending.AddComponent<VolumeRenderer>();renderer.material=original;
    typeof(VolumeRenderer).GetMethod("OnDestroy",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(renderer,null);
    UnityEngine.Object.DestroyImmediate(pending);pending=null;
    Need(errors==0&&original!=null&&AssetDatabase.GetAssetPath(original)==path,"uninitialized teardown attempted to destroy the imported material");
    residency=new VolumeResidency(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/VolumeUpload.compute"));
    pending=new GameObject("Initialized volume ownership proof");renderer=pending.AddComponent<VolumeRenderer>();renderer.material=original;renderer.Initialize(residency);
    var clone=renderer.material;var cube=(Mesh)typeof(VolumeRenderer).GetField("cube",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(renderer);
    Need(clone!=original&&cube!=null,"runtime resources were not independently owned");
    typeof(VolumeRenderer).GetMethod("OnDestroy",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(renderer,null);
    UnityEngine.Object.DestroyImmediate(pending);pending=null;
    Need(errors==0&&clone==null&&cube==null&&original!=null,"owned resource disposal leaked or destroyed source assets");
    residency.Dispose();Need(residency.StagingBytes==0&&residency.ResourceCount==0,"GPU staging remained after disposal");residency=null;
    Need(Convert.ToBase64String(before)==Convert.ToBase64String(File.ReadAllBytes(path)),"serialized source material bytes changed");
    File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{{"result","passed"},{"lifecycle_callback_invoked_explicitly",true},{"uninitialized_asset_preserved",true},{"owned_material_and_mesh_disposed",true},{"gpu_staging_released",true},{"error_logs",errors},{"hardware_verified",false}}.ToString());
    Debug.Log("RERUN_XR_VOLUME_LIFECYCLE_PASS");EditorApplication.Exit(0);
   }catch(Exception e){File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{{"result","failed"},{"error",e.ToString()}}.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
   finally{Application.logMessageReceived-=Log;if(pending!=null)UnityEngine.Object.DestroyImmediate(pending);residency?.Dispose();}
  }
 }
}
#endif
