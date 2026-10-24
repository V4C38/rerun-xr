#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual ordinary-source host → production wizard rays → approved TLS session → workspace.</summary>
    [InitializeOnLoad] public static class ConnectivityReplayVerification
    {
        const string Active="rerunxr.connectivity.active",Deadline="rerunxr.connectivity.deadline";
        static IDisposable verificationPreferences;
        static int stage,stable;static Task<JObject> statusTask;static Task approval;static string proof,pin;static Uri origin,status;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"connectivity-next","unity");
        static ConnectivityReplayVerification(){if(SessionState.GetBool(Active,false))verificationPreferences=new PreferenceVerificationScope();EditorApplication.update+=Update;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Connectivity replay: "+reason);}
        public static void Run()
        {
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();ConnectivityVerification.Verify(Output);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();Need(p!=null,"configured presenter missing");p.token="";
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            Need(Uri.TryCreate(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_ORIGIN"),UriKind.Absolute,out _),"explicit verification host missing");
            Need(Uri.TryCreate(Environment.GetEnvironmentVariable("RERUN_XR_CONNECTIVITY_STATUS"),UriKind.Absolute,out var local)&&local.IsLoopback,"status approval must stay on this host");
            verificationPreferences?.Dispose();verificationPreferences=new PreferenceVerificationScope();
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static async Task<JObject> ReadStatus(bool initial=false)
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(5)};
            if(initial){var html=await http.GetStringAsync(status);proof=Regex.Match(html,"const proof='([a-f0-9]{64})'").Groups[1].Value;Need(proof.Length==64,"local approval proof missing");}
            return JObject.Parse(await http.GetStringAsync(new Uri(status,"api/status")));
        }
        static async Task Approve(string id,string comparison)
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(5)};using var request=new HttpRequestMessage(HttpMethod.Post,new Uri(status,"api/pair/"+id+"/approve"));request.Headers.Add("X-Rerun-Status",proof);request.Content=new StringContent(new JObject{{"comparison",comparison}}.ToString(),System.Text.Encoding.UTF8,"application/json");using var reply=await http.SendAsync(request);reply.EnsureSuccessStatusCode();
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
                if(stage==0){Need(!p.Ready&&p.ConnectionWizard.Interactive,"unpaired workspace bypassed wizard");statusTask=ReadStatus(true);stage=1;return;}
                if(stage==1){if(!statusTask.IsCompleted)return;var initial=statusTask.GetAwaiter().GetResult();pin=(string)initial["pin"];Click(p,"connect-rerun");Click(p,"manual");Need(p.ConnectionWizard.Page=="manual","manual route missed production ray");Type(p,origin.Authority,false);Click(p,"pin-field");Type(p,pin,true);Click(p,"pair");stage=2;return;}
                if(stage==2){var match=Regex.Match(p.ConnectionWizard.Message,"\\n([0-9]{6})\\n");if(!match.Success){Need(p.ConnectionWizard.Page=="compare",p.ConnectionWizard.Message);return;}Need(!p.Ready,"hello ready before host approval");statusTask=ReadStatus();stage=3;return;}
                if(stage==3){if(!statusTask.IsCompleted)return;var pending=(JArray)statusTask.GetAwaiter().GetResult()["pending"];if(pending.Count==0){statusTask=ReadStatus();return;}var row=pending[0];Need(p.ConnectionWizard.Message.Contains("\n"+(string)row["comparison"]+"\n"),"host/headset committed codes differ");approval=Approve((string)row["id"],(string)row["comparison"]);stage=4;return;}
                if(stage==4){if(!approval.IsCompleted)return;approval.GetAwaiter().GetResult();if(!p.Ready||p.Loading||p.Session.Scene.Representations.Count()==0||++stable<8)return;Need(!p.ConnectionWizard.Interactive&&p.ConnectionWizard.RecentHostCount==1,"successful pairing did not retire modal UI/retain credential-free host");Need(p.Session.Hello["host_identity"]is JObject,"production session omitted pinned identity");statusTask=ReadStatus();Capture(Path.Combine(Output,"paired-workspace.png"));stage=5;return;}
                if(stage==5){if(!statusTask.IsCompleted)return;var state=statusTask.GetAwaiter().GetResult();var client=state["summary"]["clients"].FirstOrDefault(row=>(bool)row["authenticated"]&&(int)row["scene_bytes"]>0);Need(client!=null,"source scene absent from host status");Need((int)state["summary"]["sources"][0]["store_count"]>0,"source inventory absent from status");File.WriteAllText(Path.Combine(Output,"network-verification.json"),new JObject{{"result","passed"},{"ordinary_host_source",true},{"production_pointer_ip_pin_entry",true},{"host_approval_before_hello",true},{"production_pinned_tls_session",true},{"real_scene_parts",p.Session.Scene.Representations.Count()},{"source_store_id",p.Session.Recording["store_id"]},{"host_status_scene_bytes",client["scene_bytes"]},{"host_memory",state["summary"]["memory"]},{"physical_camera_verified",false},{"hardware_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_CONNECTIVITY_REPLAY_PASS source_wizard_pointer_pin_commit_tls_workspace_status");verificationPreferences?.Dispose();verificationPreferences=null;EditorApplication.Exit(0);}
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
