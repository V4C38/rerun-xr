#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Original native frame-graph pose artifacts on their exact real replay package, through actual path rendering.</summary>
    [InitializeOnLoad]
    public static class AssistantTrajectoryVerification
    {
        const string Active="rerunxr.assistant.trajectory.active",Deadline="rerunxr.assistant.trajectory.deadline";
        static int stage,stable,segments,ribbonPixels;static Task work;static string viewId,plotId;static AssistantPathProjection path;static JObject artifact;static GameObject retainedPlot;static object plottedSession;static long plottedSourceGeneration;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"assistant-trajectory-"+(Environment.GetEnvironmentVariable("RERUN_XR_TRAJECTORY_NAME")??"actual"));
        static AssistantTrajectoryVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Actual source trajectory: "+reason);}
        public static void Run()
        {
            stage=stable=segments=0;work=null;retainedPlot=null;plottedSession=null;Directory.CreateDirectory(Output);Need(File.Exists(Environment.GetEnvironmentVariable("RERUN_XR_TRAJECTORY_ARTIFACT")),"RERUN_XR_TRAJECTORY_ARTIFACT must identify original native source poses");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.Session?.IsLocal==true&&p.Session.PresentedRevision==p.Session.SceneRevision&&p.motion.Opacity>.99f&&p.OpeningComplete;
        static Mesh Mesh(AssistantPathRenderer renderer)=>(Mesh)typeof(AssistantPathRenderer).GetField("mesh",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(renderer);
        static void Prepare(WorkspacePresenter p)
        {
            artifact=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_TRAJECTORY_ARTIFACT")));var manifest=JObject.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),"manifest.json")));
            var facts=new AssistantRecordingFacts((string)manifest["store_id"],(string)artifact["timeline"],p.Session.Timeline.Current.t,(string)manifest["source_sha256"],p.LocalPackageIdentity,(string)artifact["semantic_revision"]);path=AssistantPathProjection.Create(artifact,facts);
            uint hero=p.points.SpatialViews?.HeroView??0;var entity=p.Session.Scene.Representations.FirstOrDefault(e=>e.view_id==hero&&(string)e.Parameters["entity_path"]==(string)artifact["entity_path"]);Need(entity!=null,"original pose source is absent from the active source view");var context=ViewContext.Read(entity.Parameters);Need(path.MatchesView(hero,context.Origin,context.ViewFromRoot),"source/root/view binding differs from the current recording");
            var shader=Resources.Load<Shader>("AssistantPath");Need(shader!=null,"production stereo path shader missing");
            var fixture=new GameObject("Explicit gap topology qualification fixture");var renderer=fixture.AddComponent<AssistantPathRenderer>();
            try
            {
                renderer.Initialize(p,hero,new[]{Vector3.zero,Vector3.right,Vector3.up,Vector3.one},new[]{true,false,true,false},shader);var mesh=Mesh(renderer);Need(mesh.vertexCount==8&&mesh.triangles.Length==12,"production path mesh bridges an explicit gap");
                var vertices=mesh.vertices;Need(vertices.Take(4).All(v=>v==Vector3.zero||v==Vector3.right)&&vertices.Skip(4).All(v=>v==Vector3.up||v==Vector3.one),"gap topology connects different source segments");
            }
            finally{UnityEngine.Object.DestroyImmediate(fixture);}
            var positions=path.Points.Select(point=>new Vector3((float)point.X,(float)point.Y,(float)point.Z)).ToArray();for(int i=1;i<positions.Length;i++)if(!path.Breaks[i]&&positions[i]!=positions[i-1])segments++;
            Need(p.ShowAssistantWorldPath(positions,path.Breaks,"Original recorded pose path",out viewId),"production path renderer rejected verified source poses");
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0){work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!Settled(p)||++stable<6)return;
                if(stage==1){p.GetComponent<TimelinePointerInput>().enabled=false;Prepare(p);stage=2;stable=0;return;}
                if(stage==2)
                {
                    AssistantRenderCapture.Pump(p);if(!p.AssistantWorldPathPresented(viewId))return;var renderer=p.GetComponentsInChildren<AssistantPathRenderer>().Single();Need(renderer.LastDrawFrame>=Time.frameCount-1,"actual path draw frame missing");Need(Mesh(renderer).vertexCount==segments*4,"actual source path lost or bridged original gaps");
                    var last=path.Points[path.Points.Count-1];var expected=p.points.SceneMatrixFor(path.SourceViewId).MultiplyPoint3x4(new Vector3((float)last.X,(float)last.Y,(float)last.Z));Need(Vector3.Distance(expected,renderer.EndPoint)<.0001f,"path endpoint differs from original source-root transform");
                    ribbonPixels=AssistantRenderCapture.IsolatePath(p,Path.Combine(Output,"actual-recorded-pose-ribbon-isolated.png"));Need(ribbonPixels>50,"actual source trajectory shader produced no visible ribbon pixels");AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-recorded-pose-path-workspace.png"));AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-recorded-pose-path-closeup.png"),true);
                    Need(p.ShowAssistantDataPlot("Original pose axes","Source X (units undeclared)","Source Y (units undeclared)",path.Points.Select(point=>new Vector2((float)point.X,(float)point.Y)).ToArray(),path.Breaks,out plotId),"production source-data plot creation failed");Need(!p.AssistantDataPlotPresented(plotId),"plot creation fabricated a camera-render receipt");stage=3;stable=0;return;
                }
                if(stage==3)
                {
                    AssistantRenderCapture.Pump(p);if(!p.AssistantDataPlotPresented(plotId))return;AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-source-pose-axis-plot.png"));
                    var canvas=p.GetComponentsInChildren<AssistantEvidencePlot>().Single().GetComponentInParent<Canvas>();retainedPlot=canvas.gameObject;var group=retainedPlot.GetComponent<CanvasGroup>();plottedSession=p.Session;plottedSourceGeneration=p.Session.SourceGeneration;
                    var refresh=typeof(WorkspacePresenter).GetMethod("UpdateAssistantPlotPresentation",BindingFlags.NonPublic|BindingFlags.Instance);bool held=p.motion.OpeningHeld;p.motion.OpeningHeld=true;
                    try
                    {
                        refresh.Invoke(p,null);AssistantRenderCapture.Pump(p);
                        Need(!p.AssistantContentVisible&&!canvas.enabled&&group.alpha==0&&!group.interactable&&!group.blocksRaycasts,"hidden workspace retained a rendered or interactive assistant plot");
                        Need(retainedPlot.activeInHierarchy&&!p.AssistantDataPlotPresented(plotId)&&!p.TryAssistantDataPlotBounds(plotId,out _),"hidden plot retained presentation/bounds or disabled its reveal owner");
                        AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-source-pose-axis-plot-workspace-hidden.png"));
                    }
                    finally{p.motion.OpeningHeld=held;refresh.Invoke(p,null);}
                    Need(!p.AssistantDataPlotPresented(plotId),"plot reveal reused a pre-hide camera receipt");stage=4;stable=0;return;
                }
                if(stage==4)
                {
                    AssistantRenderCapture.Pump(p);if(!p.AssistantDataPlotPresented(plotId))return;
                    var canvas=retainedPlot.GetComponent<Canvas>();var group=retainedPlot.GetComponent<CanvasGroup>();Need(canvas.enabled&&Mathf.Abs(group.alpha-p.motion.Opacity)<.00001f&&ReferenceEquals(plottedSession,p.Session)&&plottedSourceGeneration==p.Session.SourceGeneration,"plot reveal recreated/switched its source or ignored opacity");
                    Need(p.GetComponentsInChildren<AssistantEvidencePlot>().Single().GetComponentInParent<Canvas>().gameObject==retainedPlot&&p.TryAssistantDataPlotBounds(plotId,out _),"same plot did not resume with visible bounds and a fresh camera receipt");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="passed",["scope"]="actual recorded native frame-graph poses and production Unity path render; synthetic gap fixture separate",["source_binding"]=artifact["binding"],["package_identity"]=p.LocalPackageIdentity,["entity_path"]=artifact["entity_path"],["position_kind"]=artifact["position_kind"],["original_vertices"]=path.Points.Count,["rendered_segments"]=segments,["source_view_id"]=path.SourceViewId,["root_frame"]=path.RootFrame,["source_units"]=artifact["units"],["explicit_gap_fixture"]=true,["actual_draw_receipt"]=true,["source_root_endpoint_check"]=true,["actual_ribbon_shader_pixels"]=ribbonPixels,["actual_plot_camera_receipt"]=true,["plot_hidden_canvas_input_bounds_suppressed"]=true,["plot_reveal_same_source_same_view_fresh_camera_receipt"]=true,["hardware_verified"]=false}.ToString());
                    AssistantRenderCapture.Release();SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_ASSISTANT_TRAJECTORY_PASS "+Output);EditorApplication.Exit(0);
                }
            }
            catch(Exception error){File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
