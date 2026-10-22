using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad] public static class CameraLookThroughVerification
    {
        const string Active="rerunxr.camera.look.verify";static int stage,frames;static PresentationKey key;static Vector3 headPosition;static Quaternion headRotation;static long cursor;static int priorTargets;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"camera-lookthrough");
        static CameraLookThroughVerification(){EditorApplication.update+=Update;}
        public static void Run(){var output=Environment.GetEnvironmentVariable("RERUN_XR_CAMERA_OUTPUT");if(!string.IsNullOrWhiteSpace(output))Environment.SetEnvironmentVariable("RERUN_XR_BUILDS",Path.GetFullPath(output));Directory.CreateDirectory(Output);SessionState.SetBool(Active,true);Go2ReplayVerification.Run();}
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException(reason);}
        static void Click(WorkspacePresenter p,Transform panel,Vector2 local)
        {
            var ray=new Ray(panel.TransformPoint(new Vector3(local.x,local.y,-100)),panel.forward);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();input.SubmitRay(ray,false,2);input.SubmitRay(ray,true,2);input.SubmitRay(ray,false,2);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Loading||!p.motion.ContentReady||p.motion.Opacity<.999f)return;
                var views=p.points.SpatialViews;if(views==null)return;
                if(stage==0){var camera=p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&p.CameraAvailable(e.Key)&&p.images.PanelVisible(e.Key));if(camera==null||!p.images.PanelVisible(camera.Key))return;
                    key=camera.Key;var chrome=p.images.PanelChrome(key);headPosition=p.view.transform.position;headRotation=p.view.transform.rotation;cursor=p.Session.Timeline.Current.t;priorTargets=views.TargetCount;
                    Click(p,chrome.transform,new Vector2(240,chrome.TitleRect.center.y));Need(views.LookingThrough,"actual image title action failed to open calibrated camera");stage=1;frames=0;return;}
                if(stage==1){if(++frames<8||!views.LookInteractive)return;
                    Need(views.LookingThrough&&views.LookTarget!=null&&views.LookSource.Value.Equals(key),"camera view lost original source");
                    Need(views.TargetCount==priorTargets+1,"camera target allocation exceeded one viewport");Need(p.view.transform.position==headPosition&&p.view.transform.rotation==headRotation,"camera action moved headset");
                    // Check delivered intrinsics against independent pinhole pixel equations.
                    var entity=p.Session.Scene.Representations.First(e=>e.Key.Equals(key));var path=(string)entity.Parameters["camera_path"]??views.LookCameraPath;
                    var pinhole=p.Session.Scene.Pinholes.OfType<JObject>().First(v=>(string)v["entity_path"]==path);var calibration=CameraProjection.Read(pinhole["projection"]);var root=RoboticsMeshRenderer.Matrix(Array.ConvertAll(calibration.RootFromRdf,value=>(double)value));var scene=p.points.SceneMatrixFor(views.LookSceneView);
                    foreach(var point in new[]{new Vector3(0,0,2),new Vector3(.2f,-.1f,3),new Vector3(-.4f,.25f,4)}){
                        var actual=views.LookCamera.WorldToViewportPoint(scene.MultiplyPoint3x4(root.MultiplyPoint3x4(point)));var k=calibration.Intrinsics;var size=calibration.Resolution;
                        Need(Mathf.Abs(actual.x-(k[0]*point.x/point.z+k[2])/size[0])<.0001f&&Mathf.Abs(actual.y-(1-(k[1]*point.y/point.z+k[3])/size[1]))<.0001f,"camera projection differs from original pinhole");
                    }
                    var previous=RenderTexture.active;var image=new Texture2D(SpatialViewPresentation.Width,SpatialViewPresentation.Height,TextureFormat.RGBA32,false);try{RenderTexture.active=views.LookTarget;image.ReadPixels(new Rect(0,0,image.width,image.height),0,0);image.Apply();Need(image.GetPixels32().Select(c=>(c.r/16,c.g/16,c.b/16)).Distinct().Count()>3,"calibrated viewport has no visible source geometry");File.WriteAllBytes(Path.Combine(Output,"go2-calibrated-camera.png"),image.EncodeToPNG());}finally{RenderTexture.active=previous;UnityEngine.Object.DestroyImmediate(image);}
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"go2-camera-workspace.png"));
                    Click(p,views.LookChrome.transform,new Vector2(240,views.LookChrome.TitleRect.center.y));Need(!views.LookingThrough&&views.TargetCount==priorTargets,"close did not release target");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["authentic_go2"]=true,["requires_full_go2_replay_pass"]=true,["pixel_equations"]=3,["pointer_actions"]=2,["one_target_bytes"]=SpatialViewPresentation.Width*SpatialViewPresentation.Height*8,["headset_unchanged"]=true,["cursor_at_open"]=cursor,["hardware_verified"]=false}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_CAMERA_LOOKTHROUGH_PASS");
                }
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
