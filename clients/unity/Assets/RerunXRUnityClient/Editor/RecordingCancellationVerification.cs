#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class RecordingCancellationVerification
    {
        const string Key="rerunxr.six.cancellation.active";
        static Task operation;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit","cancellation");
        static RecordingCancellationVerification(){EditorApplication.update+=Update;}
        public static void Run(){
            Directory.CreateDirectory(Output);File.Delete(Path.Combine(Output,"cancellation.json"));
            Environment.SetEnvironmentVariable("RERUN_XR_VERIFY_ONBOARDING","1");EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";VerificationRenderPump.Install(p);
            SessionState.SetBool(Key,true);SessionState.SetString(Key+"deadline",DateTime.UtcNow.AddMinutes(12).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Update(){
            if(!SessionState.GetBool(Key,false)||!EditorApplication.isPlaying)return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Key+"deadline","0")),"overall deadline");
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null||p.Onboarding==null||p.ConnectionWizard==null||p.NavigationMenu==null||p.AssistantNarrator==null||p.motion==null||p.MapBase==null)return;
                if(operation==null)operation=Check(p,Environment.GetEnvironmentVariable("RERUN_XR_UI_EXAMPLE_ROOT"),Output);
                if(!operation.IsCompleted)return;operation.GetAwaiter().GetResult();SessionState.SetBool(Key,false);Debug.Log("RERUN_XR_SIX_CANCELLATION_PASS");EditorApplication.Exit(0);
            }catch(Exception error){SessionState.SetBool(Key,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"cancellation.json"),new JObject{["result"]="failed",["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Recording cancellation: "+message);}
        static async Task Until(Func<bool> ready){var end=DateTime.UtcNow.AddSeconds(45);while(!ready()){Need(DateTime.UtcNow<end,"phase deadline");await Task.Delay(10);}}
        static string Hash(string path){using(var hash=SHA256.Create())using(var file=File.OpenRead(path))return BitConverter.ToString(hash.ComputeHash(file)).Replace("-","").ToLowerInvariant();}
        static void Cancel(WorkspacePresenter p,ConnectWizard wizard){
            Need(wizard.OpeningRecording,"opening is no longer cancellable");Need(wizard.TryControlRect("local-cancel",out var area),"visible opening must provide Cancel");
            var point=wizard.transform.TransformPoint(area.center);wizard.Pointer(new Ray(point-wizard.transform.forward*.1f,wizard.transform.forward),true,true);wizard.Release();
            Need(wizard.Page=="home"&&!p.Ready&&!p.MapBase.BaseVisible,"cancel did not return to an empty main menu");
        }
        public static async Task Check(WorkspacePresenter p,string root,string output){
            Need(!string.IsNullOrEmpty(root),"set RERUN_XR_UI_EXAMPLE_ROOT to the six final packages");Directory.CreateDirectory(output);
            VerificationRenderPump.Install(p);if(p.Onboarding.Running)p.Onboarding.Skip();await Until(()=>!p.Onboarding.Running&&!p.Onboarding.Closing);
            var results=new JArray();
            foreach(var id in SixRecordingProof.Ids){
                var example=p.BundledRecordings.Single(row=>row.Id==id);string path=Path.Combine(root,id);var manifest=JObject.Parse(File.ReadAllText(Path.Combine(path,"manifest.json")));
                Need(Hash(Path.Combine(path,"manifest.json"))==example.ManifestIdentity,"cancellation package is not the pinned final manifest: "+id);
                string sourceHash=(string)manifest["source_sha256"];
                var catalogue=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Examples/index").text);
                var catalogueRow=((JArray)catalogue["recordings"]).OfType<JObject>().Single(row=>(string)row["id"]==id);
                Need(sourceHash!=null&&sourceHash.Length==64&&sourceHash.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f')&&(string)catalogueRow["source_sha256"]==sourceHash,"source hash is absent or differs from catalogue: "+id);
                var cases=new JArray();
                foreach(bool staging in new[]{false,true}){
                    p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.ShowConnectionWizard();var wizard=p.ConnectionWizard;wizard.ShowLocalLibrary();
                    bool preparationBegan=false,cancelled=false;Task opening=null;RerunXRSession configured=null;Action<long> candidateHandler=null;
                    var preparationGate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var completionGate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Action<RerunXRSession> configuredHandler=session=>{
                        if(!staging)return;configured=session;
                        candidateHandler=revision=>{
                            if(cancelled)return;Need(ReferenceEquals(p.Session,session)&&session.PendingLocalFrame!=null&&session.PresentedRevision==0&&!p.Ready,"cancel must observe the real candidate before first presentation: "+id);
                            SixRecordingProof.RequireBound(p,id);session.LocalCandidateReady-=candidateHandler;
                            Cancel(p,wizard);cancelled=true;
                        };
                        session.LocalCandidateReady+=candidateHandler;
                    };
                    p.EditorLocalSourceConfigured+=configuredHandler;
                    async Task OpenTarget(CancellationToken token){
                        try{
                            await Until(()=>wizard.Interactive);
                            if(!staging)await preparationGate.Task;
                            token.ThrowIfCancellationRequested();preparationBegan=true;
                            await p.OpenLocalPackageAsync(path,token,true,example);
                        }finally{
                            // Keep the old UI callback genuinely outstanding while a new source
                            // becomes ready. This never delays or changes production preparation.
                            await completionGate.Task;
                        }
                    }
                    try{
                        Func<CancellationToken,Task> open=token=>opening=OpenTarget(token);
                        typeof(ConnectWizard).GetMethod("OpenRecording",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(wizard,new object[]{open,example.Title,null});
                        if(staging)await Until(()=>cancelled);else{await Until(()=>wizard.Interactive);Need(!preparationBegan,"before-preparation cancellation started I/O");Cancel(p,wizard);cancelled=true;}
                        await Until(()=>p.Session==null);
                        await Until(()=>!p.GetComponentsInChildren<RecordedSubjectAnnotation>(true).Any(annotation=>annotation.Visible));
                        Need(!p.MapBase.BaseVisible&&!p.PlotPanels.Any()&&!p.TextPanels.Any()&&p.RecordedCanvases.CanvasCount==0,"cancel retained old scene, panels or map base: "+id);
                        Need(opening!=null&&!opening.IsCompleted,"late callback completion was not exercised");
                        p.EditorLocalSourceConfigured-=configuredHandler;
                        var replacement=p.BundledRecordings.Single(row=>row.Id=="go2-moving");await p.OpenLocalPackageAsync(Path.Combine(root,"go2-moving"),CancellationToken.None,true,replacement);
                        await Until(()=>p.Ready&&!p.Loading&&p.motion.ContentReady);p.CancelOpeningAutoplay();p.DiscardMenuPlaybackResume();p.Onboarding.CancelSampleIntroduction();
                        // Opening and view subscriptions can still schedule local prepares after
                        // the first frame is ready. Let those owners settle before our seek so
                        // they cannot supersede the replacement's verification request.
                        await Until(()=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.OpeningComplete&&p.SubscriptionStateSettled&&!p.TimelineSeekPending&&p.Session!=null&&p.Session.PresentedRevision==p.Session.SceneRevision);
                        await p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.AtFraction(.03),CancellationToken.None,false);await Until(()=>p.Ready&&!p.Loading&&p.Session.LocalPresentationCoversCursor);
                        var replacementSession=p.Session;SixRecordingProof.RequireBound(p,"go2-moving");
                        preparationGate.TrySetResult(true);completionGate.TrySetResult(true);
                        try{await opening;}catch(OperationCanceledException){}
                        await Task.Delay(50);
                        Need(ReferenceEquals(p.Session,replacementSession)&&p.ActiveExampleId=="go2-moving"&&p.RecordedCanvases.CanvasCount==1&&p.TryRecordedSubjectHighlight(out _),"late completion cleared the new source: "+id);
                        SixRecordingProof.RequireBound(p,"go2-moving");
                        cases.Add(new JObject{["phase"]=staging?"prepared_before_presentation":"before_preparation",["actual_cancel_button"]=true,["preparation_began"]=preparationBegan,["real_candidate_binding_verified"]=staging,["scene_panels_and_circle_cleared"]=true,["recorded_subject_labels_cleared"]=true,["old_callback_completed_after_replacement"]=true,["replacement_manifest_sha256"]=p.LocalPackageIdentity,["replacement_source_survived"]=true});
                        File.WriteAllText(Path.Combine(output,"cancellation-progress.json"),new JObject{["recording"]=id,["phase"]=staging?"prepared_before_presentation":"before_preparation",["completed_recordings"]=results.Count}.ToString());
                    }finally{
                        p.EditorLocalSourceConfigured-=configuredHandler;if(configured!=null&&candidateHandler!=null)configured.LocalCandidateReady-=candidateHandler;preparationGate.TrySetResult(true);completionGate.TrySetResult(true);
                    }
                }
                results.Add(new JObject{["id"]=id,["source_sha256"]=sourceHash,["replay_manifest_sha256"]=example.ManifestIdentity,["cases"]=cases});
            }
            File.WriteAllText(Path.Combine(output,"cancellation.json"),new JObject{["result"]="passed",["recordings"]=results,["actual_cancel_button"]=true,["before_preparation_and_staging"]=true,["scene_panels_and_circle_cleared"]=true,["new_source_survives_old_completion"]=true,["hardware_verified"]=false}.ToString());
        }
    }
}
#endif
