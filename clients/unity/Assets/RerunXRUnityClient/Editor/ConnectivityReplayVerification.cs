#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual ordinary-source host → production wizard rays → immediate plain session → workspace.</summary>
    [InitializeOnLoad] public static class ConnectivityReplayVerification
    {
        const string Active="rerunxr.connectivity.active",Deadline="rerunxr.connectivity.deadline";
        static IDisposable verificationPreferences;
        static int stage,stable;static Task<JObject> statusTask;static double nextAction;static Uri origin,status;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"connectivity-next","unity");
        static ConnectivityReplayVerification(){if(SessionState.GetBool(Active,false))verificationPreferences=new PreferenceVerificationScope();EditorApplication.update+=Update;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Connectivity replay: "+reason);}
        public static void Run()
        {
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();ConnectivityVerification.Verify(Output);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();Need(p!=null,"configured presenter missing");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            Need(Uri.TryCreate(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_ORIGIN"),UriKind.Absolute,out _),"explicit verification host missing");
            Need(Uri.TryCreate(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_STATUS"),UriKind.Absolute,out var local)&&local.IsLoopback,"status must stay on this host");
            verificationPreferences?.Dispose();verificationPreferences=new PreferenceVerificationScope();
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static async Task<JObject> ReadStatus()
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(5)};
            return JObject.Parse(await http.GetStringAsync(new Uri(status,"api/status")));
        }
        static void Click(WorkspacePresenter p,float x,float y)
        {
            var wizard=p.ConnectionWizard;var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"production pointer missing");var ray=new Ray(wizard.transform.TransformPoint(new Vector3(x,y,-100)),wizard.transform.forward);input.SubmitRay(ray,true,20);input.SubmitRay(ray,false,20);
        }
        static void Click(WorkspacePresenter p,string name){Need(p.ConnectionWizard.TryControlRect(name,out var rect),"missing wizard control "+name);Click(p,rect.center.x,rect.center.y);}
        static void Type(WorkspacePresenter p,string text,bool numeric)
        {
            var rows=numeric?new[]{"1234567890"}:new[]{"1234567890","qwertyuiop","asdfghjkl:","zxcvbnm.-["};
            foreach(var character in text){var row=Array.FindIndex(rows,value=>value.IndexOf(character)>=0);Need(row>=0,"verification address cannot be entered on the visible keyboard");Click(p,"key-"+character);}
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout at stage "+stage);if(!EditorApplication.isPlaying)return;
                origin??=new Uri(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_ORIGIN"));status??=new Uri(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_STATUS"));
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.ConnectionWizard==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"workspace error");
                if(PresentationTime.Now<nextAction)return;
                if(stage==0){if(!p.ConnectionWizard.Interactive)return;nextAction=PresentationTime.Now+.6;stage=1;return;}
                if(stage==1){Click(p,"connect-rerun");nextAction=PresentationTime.Now+.6;stage=2;return;}
                if(stage==2){Click(p,"manual");nextAction=PresentationTime.Now+.6;stage=3;return;}
                if(stage==3){GUIUtility.systemCopyBuffer=origin.Authority;Click(p,"paste-field");nextAction=PresentationTime.Now+.6;stage=4;return;}
                if(stage==4){Click(p,"connect-host");stage=5;return;}
                if(stage==5){
                    Need(p.ConnectionWizard.Page!="connection-error",p.ConnectionWizard.Message);
                    if(!p.Ready||p.Loading||!p.Session.Scene.Representations.Any()||++stable<8)return;
                    Need(!p.ConnectionWizard.Interactive&&p.ConnectionWizard.RecentHostCount==1,"connection did not retire modal UI and retain the host address");
                    Need(p.Session.Target.Endpoint.Scheme=="ws","session did not use plain WebSocket");
                    statusTask=ReadStatus();Capture(Path.Combine(Output,"connected-workspace.png"));stage=6;return;
                }
                if(stage==6){
                    if(!statusTask.IsCompleted)return;var state=statusTask.GetAwaiter().GetResult();
                    var client=state["summary"]["clients"].FirstOrDefault(row=>(bool)row["connected"]&&(int)row["scene_bytes"]>0);
                    Need(client!=null,"source scene absent from host status");Need((int)state["summary"]["sources"][0]["store_count"]>0,"source inventory absent from status");
                    File.WriteAllText(Path.Combine(Output,"network-verification.json"),new JObject{{"result","passed"},{"ordinary_host_source",true},{"production_pointer_address_entry",true},{"immediate_plain_session",true},{"real_scene_parts",p.Session.Scene.Representations.Count()},{"source_store_id",p.Session.Recording["store_id"]},{"host_status_scene_bytes",client["scene_bytes"]},{"host_memory",state["summary"]["memory"]},{"physical_camera_verified",false},{"hardware_verified",false}}.ToString());
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_CONNECTIVITY_REPLAY_PASS source_wizard_pointer_plain_workspace_status");verificationPreferences?.Dispose();verificationPreferences=null;EditorApplication.Exit(0);
                }
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"network-verification.json"),new JObject{{"result","failed"},{"stage",stage},{"error",error.ToString()},{"connection_error",UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>()?.ConnectionFailure?.ToString()},{"hardware_verified",false}}.ToString());Debug.LogException(error);verificationPreferences?.Dispose();verificationPreferences=null;EditorApplication.Exit(1);}
        }
        static void Capture(string path)
        {
            var camera=Camera.main;Need(camera!=null,"workspace camera missing");var previous=camera.targetTexture;var target=new RenderTexture(1280,960,24);target.Create();Texture2D image=null;
            try{camera.targetTexture=target;Canvas.ForceUpdateCanvases();camera.Render();var active=RenderTexture.active;RenderTexture.active=target;image=new Texture2D(1280,960,TextureFormat.RGBA32,false);image.ReadPixels(new Rect(0,0,1280,960),0,0);image.Apply();RenderTexture.active=active;File.WriteAllBytes(path,image.EncodeToPNG());}
            finally{camera.targetTexture=previous;if(image!=null)UnityEngine.Object.DestroyImmediate(image);target.Release();UnityEngine.Object.DestroyImmediate(target);}
        }
    }
}
#endif
