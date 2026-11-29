using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Real bundled replay, production shaders and private interpolation buffers.</summary>
    [InitializeOnLoad]
    public static class MotionReplayVerification
    {
        const string Active="rerunxr.motion.proof",Deadline="rerunxr.motion.deadline";
        static readonly string[] ids={"hocap","nuscenes"};static int index,stage,settled,changed;static Task work;static long until;static double start;static string output;static long uploaded;static byte[] sourceBytes;static ulong blob;static uint entity;static Vector3[] first;static long retained;
        static MotionReplayVerification(){EditorApplication.update+=Update;}
        public static void Run(){output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"motion-replay");Directory.CreateDirectory(output);Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());EditorApplication.isPlaying=true;}
        static void Need(bool yes,string reason){if(!yes)throw new InvalidOperationException("Motion replay: "+reason);}
        static void Update(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                var clockOwner=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(stage!=2)PresentationTime.CaptureSeconds+=1d/30;
                else if(clockOwner?.Ready==true&&!clockOwner.Session.LocalBuffering)PresentationTime.CaptureSeconds+=.001;
                output=output??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"motion-replay");Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"timeout stage "+stage);
                var peek=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();File.WriteAllText(Path.Combine(output,"state.json"),new JObject{["stage"]=stage,["example"]=ids[Math.Min(index,1)],["work"]=work?.Status.ToString(),["ready"]=peek?.Ready,["loading"]=peek?.Loading,["opening"]=peek?.OpeningComplete,["content"]=peek?.motion?.ContentReady,["onboarding"]=peek?.Onboarding?.Running,["closing"]=peek?.Onboarding?.Closing,["local"]=peek?.Session?.LocalReplayDiagnostics}.ToString());
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||p.BundledRecordings.Count==0)return;
                if(stage==0){PresentationTime.Capturing=true;PresentationTime.CaptureFrameDeltaTime=1f/60;if(p.Onboarding?.Running==true){p.Onboarding.Skip();return;}if(p.Onboarding?.Closing==true)return;var root=Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT");work=p.OpenLocalPackageAsync(Path.Combine(root,ids[index]),CancellationToken.None,true,p.BundledRecordings.Single(e=>e.Id==ids[index]));stage=1;settled=0;return;}
                // This proof controls source time. Stop intro autoplay before
                // waiting for a stable prepared frame, then resume explicitly
                // at the interpolation trial's requested cursor below.
                if((stage==1||stage==4)&&p.Ready){p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();if(p.TimelinePlayingIntent){work=p.Session.SetPlayingAsync(false,CancellationToken.None);return;}}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");if(!p.Ready||!p.motion.ContentReady||((stage==1||stage==4)&&(p.Loading||!p.OpeningComplete)))return;
                if(stage==4){if(p.ConnectionWizard.PresentationOpen)return;stage=1;settled=0;return;}
                if(stage==1){if(++settled<8)return;if(p.ConnectionWizard.PresentationOpen){p.ConnectionWizard.CloseMenu();p.DiscardMenuPlaybackResume();stage=4;return;}SixRecordingProof.RequireBound(p,ids[index]);p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();if(p.TimelineLoopEnabled)p.ToggleTimelineLoop();var bounds=p.Session.ActiveTimeline.Bounds;long target=ids[index]=="hocap"?300:bounds.Start+5000000000;until=ids[index]=="hocap"?target+2:target+100000000;work=p.Session.SeekAsync(p.Session.ActiveTimeline.name,target,CancellationToken.None,true);stage=2;start=EditorApplication.timeSinceStartup;uploaded=p.points.Motion.UploadedBytes;first=null;return;}
                if(stage==2){
                    File.WriteAllText(Path.Combine(output,"progress.json"),new JObject{["example"]=ids[index],["local"]=p.Session.LocalReplayDiagnostics,["mode"]=p.Session.Timeline.Current.mode,["menu"]=p.ConnectionWizard.PresentationOpen,["changes"]=changed,["uploaded"]=p.points.Motion.UploadedBytes,["motion_intervals"]=(p.points.Motion.GetType().GetField("motion",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)?.GetValue(p.points.Motion)as RerunXR.Client.PresentationMotion)?.IntervalCount}.ToString());
                    var source=(ids[index]=="hocap"?p.points.PickDraws(1):p.lines.PickDraws(1)).Select(d=>d.Entity).FirstOrDefault(e=>e!=null&&(ids[index]=="hocap"?(string)e.Parameters["entity_path"]=="/world/workbench/annotations/hands/right/joints":e.kind=="lines"&&(string)e.Parameters["entity_path"]=="/world/boxes"));
                    if(source!=null&&source.blob_ids.Length==1){var data=p.points.Motion.Get(source,source.blob_ids[0]);if(data!=null){retained=Math.Max(retained,p.points.Motion.RetainedBytes);if(blob==source.blob_ids[0]&&first!=null&&first.Length==data.Positions.Length&&first.Where((v,i)=>(v-data.Positions[i]).sqrMagnitude>1e-12).Any())changed++;first=(Vector3[])data.Positions.Clone();blob=source.blob_ids[0];entity=source.entity_idx;sourceBytes=p.Session.Blobs.Get(blob);}}
                    if(p.Session.Timeline.Current.t<until&&EditorApplication.timeSinceStartup-start<120)return;
                    Need(changed>0&&p.points.Motion.UploadedBytes>uploaded,"no intermediate render updates observed");Need(retained<32*1024*1024,"derived buffers exceeded 32 MiB");
                    Go2ReplayVerification.Capture(p,Path.Combine(output,ids[index]+"-smooth.png"),true);
                    work=p.Session.SetPlayingAsync(false,CancellationToken.None);stage=3;return;
                }
                if(stage==3){var source=p.Session.Scene.Representations.FirstOrDefault(e=>e.entity_idx==entity&&e.blob_ids.Contains(blob));if(source!=null){Need(p.points.Motion.Get(source,blob)==null,"paused inspection remained interpolated");Need(p.Session.Blobs.Get(blob).SequenceEqual(sourceBytes),"original blob changed");}if(++index<ids.Length){stage=0;changed=0;blob=0;return;}File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="passed",["scope"]="Real Unity bundled replay with controlled source clock with coherent-frame admission; not physical-headset performance verification",["intermediate_frames"]=changed,["peak_derived_bytes"]=retained,["screenshots"]=new JArray("hocap-smooth.png","nuscenes-smooth.png")}.ToString());PresentationTime.Capturing=false;SessionState.SetBool(Active,false);EditorApplication.Exit(0);}
            }catch(Exception e){PresentationTime.Capturing=false;SessionState.SetBool(Active,false);Debug.LogException(e);Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"failure.txt"),e.ToString());EditorApplication.Exit(1);}
        }
    }
}
