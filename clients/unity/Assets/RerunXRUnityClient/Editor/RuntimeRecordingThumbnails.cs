#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Capture actual production data rendering, separately from introductory hero models.</summary>
    [InitializeOnLoad] public static class RuntimeRecordingThumbnails
    {
        const string Key="rerunxr.runtime.thumbnails";
        static Task operation;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"runtime-thumbnails");
        static RuntimeRecordingThumbnails(){EditorApplication.update+=Update;}
        public static void Run(){
            Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(8).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Update(){
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Key+"deadline","0")))throw new TimeoutException("Runtime thumbnail capture deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.motion==null)return;
                if(operation==null)operation=CaptureAll(p);if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();SessionState.SetBool(Key,false);Debug.Log("RERUN_XR_RUNTIME_THUMBNAILS_PASS");EditorApplication.Exit(0);
            }catch(Exception error){SessionState.SetBool(Key,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static async Task Until(Func<bool> ready){var end=DateTime.UtcNow.AddSeconds(60);while(!ready()){if(DateTime.UtcNow>end)throw new TimeoutException("Runtime data view did not settle");await Task.Delay(20);}}
        static string Hash(byte[] data){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();}
        static async Task CaptureAll(WorkspacePresenter p){
            string root=Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT");if(string.IsNullOrEmpty(root))throw new InvalidOperationException("Set final six-package root");
            if(p.Onboarding.Running)p.Onboarding.Skip();await Until(()=>!p.Onboarding.Running&&!p.Onboarding.Closing);
            var catalogue=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Examples/index").text);var rows=new JArray();
            foreach(var example in p.BundledRecordings.OrderBy(r=>r.DisplayOrder)){
                string manifest=Path.Combine(root,example.Id,"manifest.json");if(Hash(File.ReadAllBytes(manifest))!=example.ManifestIdentity)throw new InvalidDataException("Final thumbnail package differs");
                await p.OpenLocalPackageAsync(Path.Combine(root,example.Id),CancellationToken.None,true,example);await Until(()=>p.Ready&&!p.Loading&&p.motion.ContentReady);
                p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();p.Show();
                if(p.ConnectionWizard.Visible)p.ConnectionWizard.CloseMenu();
                await Until(()=>p.OpeningComplete&&p.Session.LocalPresentationCoversCursor&&!p.motion.MenuSuspended);
                await Task.Delay(1200);
                var camera=p.view;var previous=camera.targetTexture;var active=RenderTexture.active;var target=new RenderTexture(600,400,24);var image=new Texture2D(600,400,TextureFormat.RGB24,false);
                var oldPosition=camera.transform.position;var oldRotation=camera.transform.rotation;float oldFov=camera.fieldOfView;int oldMask=camera.cullingMask;
                var canvases=UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include,FindObjectsSortMode.None);var canvasStates=canvases.Select(canvas=>canvas.enabled).ToArray();
                var leaders=p.GetComponentsInChildren<FeatureAnnotation>(true).SelectMany(label=>label.GetComponentsInChildren<Renderer>(true)).Distinct().ToArray();var leaderStates=leaders.Select(renderer=>renderer.enabled).ToArray();
                var clip=p.SpatialPresentation.PresentedClip;float radius=Mathf.Max(.06f,clip.Radius),height=Mathf.Max(.20f,radius*1.2f);
                var forward=Vector3.ProjectOnPlane(camera.transform.forward,Vector3.up).normalized;if(forward.sqrMagnitude<.01f)forward=Vector3.forward;
                var focus=clip.Center+Vector3.up*(height*.5f);float distance=Mathf.Sqrt(radius*radius+height*height*.25f)/Mathf.Sin(17.5f*Mathf.Deg2Rad)*1.12f;
                var thumbnailPosition=focus-forward*(distance*Mathf.Cos(25*Mathf.Deg2Rad))+Vector3.up*(distance*Mathf.Sin(25*Mathf.Deg2Rad));
                byte[] bytes;
                try{
                    foreach(var canvas in canvases)canvas.enabled=false;foreach(var renderer in leaders)renderer.enabled=false;
                    camera.transform.SetPositionAndRotation(thumbnailPosition,Quaternion.LookRotation(focus-thumbnailPosition,Vector3.up));camera.fieldOfView=35;camera.cullingMask=oldMask&~(1<<NarrativeBackdropFeature.OrbLayer)&~(1<<NarrativeBackdropFeature.Layer);
                    camera.targetTexture=target;p.RenderForReview();camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,600,400),0,0);image.Apply();bytes=image.EncodeToPNG();
                }
                finally{
                    camera.targetTexture=previous;camera.fieldOfView=oldFov;camera.cullingMask=oldMask;camera.transform.SetPositionAndRotation(oldPosition,oldRotation);
                    for(int i=0;i<canvases.Length;i++)if(canvases[i]!=null)canvases[i].enabled=canvasStates[i];for(int i=0;i<leaders.Length;i++)if(leaders[i]!=null)leaders[i].enabled=leaderStates[i];
                    RenderTexture.active=active;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(image);
                }
                string filename=example.Id+".png";File.WriteAllBytes(Path.Combine(Output,filename),bytes);
                var entry=((JArray)catalogue["recordings"]).OfType<JObject>().Single(r=>(string)r["id"]==example.Id);
                var row=new JObject{["schema"]=1,["id"]=example.Id,["application_capture"]=true,["capture_kind"]="Unity production runtime 3D data view; framing camera; UI canvases and introductory hero geometry excluded",["camera_position"]=new JArray(thumbnailPosition.x,thumbnailPosition.y,thumbnailPosition.z),["camera_field_of_view"]=35,["source_sha256"]=entry["source_sha256"].DeepClone(),["manifest_sha256"]=example.ManifestIdentity,["cursor"]=p.Session.Scene.Cursor?.ToString(),["presentation_profile"]=entry["presentation_profile"]?.DeepClone(),["dimensions"]=new JArray(600,400),["thumbnail_sha256"]=Hash(bytes),["filename"]=filename};
                File.WriteAllText(Path.Combine(Output,example.Id+".provenance.json"),row.ToString());rows.Add(row);
            }
            File.WriteAllText(Path.Combine(Output,"index.json"),new JObject{["schema"]=1,["thumbnails"]=rows}.ToString());
        }
    }
}
#endif
