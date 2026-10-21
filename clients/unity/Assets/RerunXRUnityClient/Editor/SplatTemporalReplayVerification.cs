#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>SDK-authored 4D supplement; never authentic-corpus evidence.</summary>
    [InitializeOnLoad] public static class SplatTemporalReplayVerification
    {
        const string Active="rerunxr.splat-temporal.active",Deadline="rerunxr.splat-temporal.deadline";
        static readonly int[] Order={0,1,2,3,4,0,2,1,3,4,0};static int index,stable,gpuChecks;static long revision,target;static Task request;static JArray cases;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS required"),"splats/lifecycle");
        static SplatTemporalReplayVerification(){EditorApplication.update+=Update;}
        public static void Run(){Directory.CreateDirectory(Output);cases=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(Output,"source.json")))["cases"];RerunXR.Spikes.Editor.WalkingSkeletonBuild.Configure();var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.PublishSplatView=false;EditorUtility.SetDirty(p);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Seek(WorkspacePresenter p){revision=p.Session.SceneRevision;target=cases[Order[index]]["t"].Value<long>();stable=0;request=p.Session.SendAsync(new{type="time_request",timeline="capture",t=target,mode="paused"},CancellationToken.None);}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"Timed out at case "+index);if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null)Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);if(p==null||!p.Ready||p.Session==null||p.splats?.Residency==null)return;p.PublishSplatView=false;Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);
                if(cases==null)cases=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(Output,"source.json")))["cases"];
                if(target==0&&revision==0){Seek(p);return;}if(p.Session.SceneRevision<=revision||p.Session.Timeline.Current.t!=target||p.Loading||++stable<4)return;
                var expected=cases[Order[index]];int count=expected["count"].Value<int>();Require(p.splats.Visible.Sum(v=>v.Parameters.rendered_splats)==count,"Delivered count/clear differs from SDK fixture");
                if(count>0){var cloud=p.splats.Visible.Single();Require(cloud.Parameters.sample_time==expected["sample_time"].Value<long>(),"Independent 5Hz geometry sample grid changed");var translation=expected["translation"].Values<float>().ToArray();for(int axis=0;axis<3;axis++)Require(Math.Abs(cloud.Parameters.world_from_splats[0][12+axis]-translation[axis])<1e-6,"Cursor transform was sampled at stale geometry time");
                    var resource=p.splats.Residency.Get(cloud.ResourceKey);Require(resource!=null&&resource.Complete,"Temporal source published incomplete GPU input");var read=AsyncGPUReadback.Request(resource.Raw);read.WaitForCompletion();Require(!read.hasError,"Temporal GPU source readback failed");var bytes=read.GetData<byte>();var rgba=expected["rgba"].Values<byte>().ToArray();for(int i=0;i<resource.Tiles[0].Count;i++)for(int c=0;c<4;c++){Require(bytes[56+i*24+20+c]==rgba[c],"GPU source colors violate sampling grid or stale cancellation");gpuChecks++;}
                }
                if(++index<Order.Length){Seek(p);return;}SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["authentic"]=false,["synthetic"]=true,["hardware_verified"]=false,["repeated_reverse_clear_seeks"]=index,["gpu_color_checks"]=gpuChecks,["geometry_hz"]=5,["cursor_transform_independent"]=true}.ToString());Debug.Log("SPLAT_TEMPORAL_UNITY_PASS");EditorApplication.Exit(0);
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["case"]=index,["error"]=error.ToString(),["authentic"]=false,["synthetic"]=true}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Require(bool value,string why){if(!value)throw new InvalidOperationException("Temporal splat supplement: "+why);}
    }
}
#endif
