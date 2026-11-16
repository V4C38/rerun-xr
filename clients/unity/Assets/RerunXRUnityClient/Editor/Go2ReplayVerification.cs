using System;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Acceptance runner against the unmodified authentic user Go2 recording.</summary>
    [InitializeOnLoad]
    public static class Go2ReplayVerification
    {
        const string Active="rerunxr.go2.verify", Deadline="rerunxr.go2.deadline", Presentation="rerunxr.presentation.verify";
        static int stage, stable;
        static bool requesting;
        static long target, requestedRevision;
        static ulong[] original;
        static readonly long[] offsets={2000000000,1000000000,2000000000};
        static Go2ReplayVerification(){EditorApplication.update+=Update;}
        public static void RunPresentation()
        {
            Run(); SessionState.SetBool(Presentation,true);
            var directory=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m3"); Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
        }
        public static void Run()
        {
            SessionState.SetBool(Presentation,false);
            if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN")))throw new InvalidOperationException("RERUN_XR_TOKEN required");
            var resultPath=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2/verification.json");
            Directory.CreateDirectory(Path.GetDirectoryName(resultPath));
            File.WriteAllText(resultPath,"{\"result\":\"running\",\"hardware_verified\":false}");
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString());
            EditorApplication.isPlaying=true;
        }
        static async void Update()
        {
            if(!SessionState.GetBool(Active,false)||requesting)return;
            try {
                if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Deadline,"0")))throw new TimeoutException("Real Go2 Unity replay timed out");
                if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(stage==8 && p!=null) {if(PresentationVerification.Advance(p))Finish(p);return;}
                if(p!=null && (p.Status.Contains("closed")||p.Status.Contains("Invalid")))throw new InvalidOperationException(p.Status);
                if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                var info=p.Session.ActiveTimeline;
                if(stage==6) {
                    if(!RerunXR.Presentation.Editor.Go2InteractionVerification.Advance(p))return;
                    stage=7;return;
                }
                if(stage==7) { if(Go2PlaybackVerification.Advance(p)) {if(SessionState.GetBool(Presentation,false))stage=8;else Finish(p);}return; }
                if(stage==0 || stage==2 || stage==4){
                    target=info.range[1]-offsets[stage/2];requestedRevision=p.Session.SceneRevision;requesting=true;
                    await p.Session.SendAsync(new {type="time_request",timeline="log_time",t=target,mode="paused"},CancellationToken.None);
                    requesting=false;stage++;stable=0;return;
                }
                if(p.Session.Timeline.Current.t!=target||p.Session.SceneRevision<=requestedRevision||p.Loading||p.motion.Opacity<.999f)return;
                if(++stable<20)return;
                var reps=p.Session.Scene.Representations;
                var camera=reps.SingleOrDefault(e=>e.kind=="image" && e.view_id==0 && (string)e.Parameters["entity_path"]=="/world/color_image");
                if(camera==null||!p.images.PlaneVisible(camera))throw new InvalidOperationException($"Recorded camera image plane missing; scene={p.Session.SceneRevision}, requestedAfter={requestedRevision}, camera={camera!=null}, imageRevision={p.images.Revision}, visible={p.motion.Visibility}, status={p.Status}");
                if(!reps.Any(e=>e.kind=="lines"&&e.entity_idx==camera.entity_idx&&e.view_id==0))throw new InvalidOperationException("Same-source camera frustum missing");
                var costmap=reps.SingleOrDefault(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
                if(costmap==null||costmap.resource_blob_ids.Length!=1||p.images.Get(costmap.resource_blob_ids[0])==null)throw new InvalidOperationException("Recorded costmap texture missing");
                if(!reps.Any(e=>e.kind=="instances"))throw new InvalidOperationException("Recorded coordinate arrows missing");
                var series=reps.Where(e=>e.kind=="series").Select(e=>new SeriesTile(p.Session.Blobs.Get(e.blob_ids[0]))).ToArray();
                if(series.Sum(tile=>tile.Series.Length)!=4)throw new InvalidOperationException("Four recorded scalar channels missing");
                Canvas.ForceUpdateCanvases();
                if(p.PlotPanels.Count()!=2 || p.PlotPanels.Any(plot=>plot.SampleCount==0 || plot.TraceVertexCount==0 || !plot.AllTracesPopulated))throw new InvalidOperationException("Recorded plots contain no visible trace vertices: "+string.Join(",",p.PlotPanels.Select(plot=>$"view={plot.ViewId} samples={plot.SampleCount} vertices={plot.TraceVertexCount} {plot.TraceDiagnostics}")));
                RerunXR.Presentation.Editor.MeshMaterialVerification.Verify(p);
                var ids=reps.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(id=>id).ToArray();
                if(stage==1)original=ids;
                if(stage==5&&!ids.SequenceEqual(original))throw new InvalidOperationException("Reverse seek changed content identity");
                var imagePanel=reps.Single(entity=>entity.kind=="image"&&entity.view_id!=0);
                if(!p.images.PanelVisible(imagePanel.Key))throw new InvalidOperationException("Recorded camera panel hidden");
                foreach(var corner in p.images.PanelWorldCorners(imagePanel.Key).Concat(p.WorkspacePanels.BrowserWorldCorners)) {
                    var viewport=p.view.WorldToViewportPoint(corner);
                    if(viewport.z<=0||viewport.x<0||viewport.x>1||viewport.y<0||viewport.y>1)throw new InvalidOperationException("Replay panel is outside the initial camera frustum: "+viewport);
                }
                if(!p.WorkspacePanels.BrowserVisible||p.WorkspacePanels.RecycledRowCount>32||p.WorkspacePanels.VisibleRowCount>p.WorkspacePanels.RowCapacity)throw new InvalidOperationException("Entity browser is not bounded and visible");
                var directory=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2");Directory.CreateDirectory(directory);
                Capture(p,Path.Combine(directory,"recorded-replay-"+stage+".png"));
                if(stage==5){ stage=6;return; }
                stage++;
            } catch(Exception error){PresentationVerification.Cleanup();if(SessionState.GetBool(Presentation,false))File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m3/verification.json"),JsonConvert.SerializeObject(new {result="failed",error=error.Message,hardware_verified=false}));requesting=false;SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2/verification.json"),JsonConvert.SerializeObject(new {result="failed",error=error.Message,hardware_verified=false}));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Finish(WorkspacePresenter p)
        {
                    var directory=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2");
                    Capture(p,Path.Combine(directory,"spatial-closeup.png"),true);
                    RerunXR.Presentation.Editor.MeshMaterialVerification.Verify(Path.Combine(directory,"mesh-uv-alpha-synthetic.png"));
                    foreach(var shader in new[]{"RerunXR/Points","RerunXR/Lines","RerunXR/Meshes","RerunXR/Instances","RerunXR/ImagePlane"}) {
                        var asset=Shader.Find(shader);if(asset==null||ShaderUtil.GetShaderMessages(asset).Any(message=>message.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error))throw new InvalidOperationException("Shader failed: "+shader);
                    }
                    File.WriteAllText(Path.Combine(directory,"verification.json"),JsonConvert.SerializeObject(new {result="passed",recording="go2-ar-nyboesgade-1.rrd",source_camera_and_frustum=true,textured_costmap=true,recorded_scalar_channels=4,instances=true,reverse_identity=true,view_hide_reopen=true,source_visibility=true,plot_window_controls=true,entity_filter=true,camera_focus=true,sustained_playback_seconds=30,bounded_replay_residency=true,hardware_verified=false},Formatting.Indented));
                    Debug.Log("RERUN_XR_GO2_REPLAY_PASS");SessionState.SetBool(Active,false);EditorApplication.Exit(0);
        }
        public static int Capture(WorkspacePresenter presenter,string path,bool spatial=false)
        {
            var target=new RenderTexture(1600,1200,24);var old=presenter.view.targetTexture;var active=RenderTexture.active;var image=new Texture2D(1600,1200,TextureFormat.RGB24,false);
            var rotation=presenter.view.transform.rotation;var fov=presenter.view.fieldOfView;
            try {if(spatial){presenter.view.transform.LookAt(presenter.motion.transform.position);presenter.view.fieldOfView=45;}
                // A previous camera render may already have consumed the procedural draws.
                // Submit the production passes for this capture's actual camera and target.
                presenter.view.targetTexture=target;presenter.RenderForReview();var pointDrawPairs=presenter.points.LastDrawPairs;
                presenter.view.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,1600,1200),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());return pointDrawPairs;}
            finally {presenter.view.transform.rotation=rotation;presenter.view.fieldOfView=fov;presenter.view.targetTexture=old;RenderTexture.active=active;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(image);}
        }
    }
}
