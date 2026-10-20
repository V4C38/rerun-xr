using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>M3 visual/input lifecycle acceptance layered on the authentic Go2 replay checks.</summary>
    public static class PresentationVerification
    {
        static int stage;
        static double deadline, started;
        static WorkspacePresenter owner;
        static string endpoint;
        static bool reduced;
        static TcpListener stalled;
        static long rows,cursor,revision;
        static Task request;
        static string DirectoryPath => Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m3");
        static void Require(bool condition,string message) { if(!condition)throw new InvalidOperationException("M3: "+message); }
        static void Next() {stage++;deadline=Time.realtimeSinceStartupAsDouble+40;}
        public static bool Advance(WorkspacePresenter p)
        {
            owner=p;
            if(stage>0 && Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("M3 stage "+stage+": "+p.Status);
            if(stage==0)
            {
                Directory.CreateDirectory(DirectoryPath);endpoint=p.endpoint;reduced=p.ReducedMotion;cursor=p.Session.Timeline.Current.t;
                RerunXR.Presentation.Editor.PresentationAssetVerification.Verify(p.theme);
                Require(p.theme.BodyFont!=null && p.theme.MonoFont!=null,"packaged fonts missing");
                Require(Resources.Load<TextAsset>("RerunXR/Provenance")!=null,"asset provenance missing");
                foreach(var name in new[]{"Inter-OFL","JetBrainsMono-OFL","Rerun-LICENSE-MIT","Rerun-LICENSE-APACHE"})Require(Resources.Load<TextAsset>("RerunXR/Licenses/"+name)!=null,"font/icon notice missing: "+name);
                foreach(PanelIcon icon in Enum.GetValues(typeof(PanelIcon)))Require(RerunPanelIcons.Get(icon)!=null,"pinned icon missing: "+icon);
                var chrome=UnityEngine.Object.FindObjectsByType<RerunPanelChrome>(FindObjectsInactive.Include,FindObjectsSortMode.None);
                Require(chrome.Length>=5&&chrome.All(c=>c.ContentRect.width>0&&c.Title.font==p.theme.BodyFont),"panels did not use shared chrome/type");
                Require(p.MapBase.BaseVisible && p.MapBase.VertexCount<1000,"bounded map base missing");
                Require(p.Session.Densities.TryGetValue(p.Session.ActiveTimeline.name,out var density),"source density missing");
                rows=density.TotalCount>long.MaxValue?long.MaxValue:(long)density.TotalCount;
                Require(rows>0 && p.Timeline.DensityGraph.TotalRows==density.TotalCount && p.Timeline.DensityGraph.GeneratedVertices>0,"recorded histogram not drawn");
                TestMotion(p.theme);TestTabs(p);
                var source=p.Session.Scene.Representations.First(e=>e.kind=="image");
                p.SetSelection(source.Key); p.ChangeSelectedClassRate(-1);Next();return false;
            }
            if(stage==1)
            {
                if(p.Loading||!p.Session.Scene.ClassRates.TryGetValue("images",out var cap)||cap!=9)return false;
                Require(p.Session.Scene.Representations.Where(e=>e.kind=="image").All(e=>Math.Abs(e.rate.delivered_hz-9)<.001),"class cap stepper did not change source delivery");
                Require(p.WorkspacePanels.SelectionDetailsText.Contains("9"),"selection inspector did not reflect confirmed cap");
                p.ChangeSelectedClassRate(1);Next();return false;
            }
            if(stage==2)
            {
                if(p.Loading||!p.Session.Scene.ClassRates.TryGetValue("images",out var cap)||cap!=10)return false;
                var source=p.Session.Scene.Representations.First(e=>e.kind=="points"&&(string)e.Parameters["entity_path"]=="/world/global_map");
                p.SetSelection(source.Key);Next();return false;
            }
            if(stage==3)
            {
                if(!p.selection.Visible)return false;
                Require(p.selection.EdgeCount==12 && p.WorkspacePanels.IsSelected(p.SelectedEntity.Value.EntityIndex),"3D/browser source selection not linked");
                VerifyPanelSeparation(p);
                Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"workspace.png"));
                var image=p.Session.Scene.Representations.First(e=>e.kind=="image"&&e.view_id!=0);
                var corners=p.images.PanelWorldCorners(image.Key);var target=(corners[0]+corners[2])*.5f;
                var input=p.GetComponent<TimelinePointerInput>();var ray=new Ray(p.view.transform.position,(target-p.view.transform.position).normalized);
                input.SubmitRay(ray,false);input.SubmitRay(ray,true);
                var captures=(p.Timeline.Captured?1:0)+(p.WorkspacePanels.Captured?1:0)+(p.images.Captured?1:0)+p.PlotPanels.Count(plot=>plot.Captured);
                Require(captures==1,"pointer selected multiple overlapping surfaces or no visible target");input.SubmitRay(ray,false);
                p.SetReducedMotion(false);
                var reducedRay=p.Timeline.RayAt(TimelinePanel.ReducedRect.center);
                input.SubmitRay(reducedRay,false);input.SubmitRay(reducedRay,true);input.SubmitRay(reducedRay,false);
                Require(p.ReducedMotion,"visible reduced-motion control did not apply setting");
                p.motion.requested=false;Next();return false;
            }
            if(stage==4)
            {
                if(p.motion.Visibility!=WorkspaceVisibility.Hidden||p.MapBase.Motion.Visibility!=WorkspaceVisibility.Hidden||p.MapBase.BaseVisible)return false;
                Require(!p.MapBase.BaseVisible,"hidden workspace retained visible base");
                p.Show();Next();return false;
            }
            if(stage==5)
            {
                if(p.Loading||p.motion.Visibility!=WorkspaceVisibility.Shown||!p.MapBase.BaseVisible)return false;
                Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"reduced-motion.png"));
                // A local accepted TCP connection deliberately withholds the upgrade response.
                // This exercises real app loading UI without generating recording data.
                stalled=new TcpListener(IPAddress.Loopback,0);stalled.Start();
                p.endpoint="ws://127.0.0.1:"+((IPEndPoint)stalled.LocalEndpoint).Port+"/ws";p.Connect();
                started=Time.realtimeSinceStartupAsDouble;Next();return false;
            }
            if(stage==6)
            {
                if(Time.realtimeSinceStartupAsDouble-started<.8)return false;
                Require(!p.Ready&&!p.motion.ContentReady&&p.MapBase.Loading&&p.MapBase.BaseVisible,"loading base alone not presented");
                Require(!p.points.enabled&&!p.instances.enabled&&!p.meshes.enabled,"initial partial geometry became visible");
                Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"loading.png"));
                p.endpoint="http://invalid-local-scheme/";p.Connect();stalled.Stop();stalled=null;Next();return false;
            }
            if(stage==7)
            {
                if(string.IsNullOrEmpty(p.PresentationError)||string.IsNullOrEmpty(p.MapBase.Error)||!p.MapBase.BaseVisible)return false;
                Go2ReplayVerification.Capture(p,Path.Combine(DirectoryPath,"connection-error.png"));
                p.endpoint=endpoint;p.Connect();Next();return false;
            }
            if(stage==8)
            {
                if(!p.Ready||p.Loading||!p.motion.ContentReady||p.motion.Visibility!=WorkspaceVisibility.Shown)return false;
                Require(string.IsNullOrEmpty(p.PresentationError)&&p.MapBase.BaseVisible,"reopening source retained error state");
                Require(p.Session.Densities.Count==p.Session.Timelines.Count,"density source reset left stale/missing timelines");
                revision=p.Session.SceneRevision;
                request=p.Session.SendAsync(new {type="time_request",timeline="log_time",t=cursor,mode="paused"},CancellationToken.None);Next();return false;
            }
            if(stage==9)
            {
                if(!request.IsCompleted)return false;request.GetAwaiter().GetResult();
                if(p.Session.SceneRevision<=revision||p.Session.Timeline.Current.t!=cursor||p.Loading)return false;
                p.SetReducedMotion(reduced);p.SetSelection(null);
                var report=new {result="passed",recording="go2-ar-nyboesgade-1.rrd",shared_chrome=true,packaged_fonts_icons_notices=true,linked_selection=true,nearest_pointer_capture=true,timeline_density_rows=rows,interactive_tabs=true,interruptible_motion=true,reduced_motion=true,loading_base_only=true,in_world_error=true,source_reopen=true,hardware_verified=false};
                File.WriteAllText(Path.Combine(DirectoryPath,"verification.json"),JsonConvert.SerializeObject(report,Formatting.Indented));
                Debug.Log("RERUN_XR_M3_PRESENTATION_PASS");Cleanup();stage++;return true;
            }
            return stage>9;
        }
        public static void VerifyPanelSeparation(WorkspacePresenter p)
        {
            var panels=new System.Collections.Generic.List<(string Name,Vector2[] Corners)>();
            var projection=Matrix4x4.Perspective(p.view.fieldOfView,4f/3,p.view.nearClipPlane,p.view.farClipPlane)*p.view.worldToCameraMatrix;
            void Add(string name,Vector3[] corners)
            {
                if(corners.Length!=4)return;var screen=new Vector2[4];
                for(var i=0;i<4;i++){var clip=projection*new Vector4(corners[i].x,corners[i].y,corners[i].z,1);Require(clip.w>0,"panel behind viewer: "+name);screen[i]=new Vector2((clip.x/clip.w+1)*800,(clip.y/clip.w+1)*600);}
                panels.Add((name,screen));
            }
            foreach(var image in p.Session.Scene.Representations.Where(e=>e.kind=="image"&&p.images.PanelVisible(e.Key)))Add("camera "+image.Key,p.images.PanelWorldCorners(image.Key));
            foreach(var depth in p.Session.Scene.Representations.Where(e=>e.kind=="depth_panel"&&p.depthPanels!=null&&p.depthPanels.PanelVisible(e.Key)))Add("depth "+depth.Key,p.depthPanels.PanelWorldCorners(depth.Key));
            foreach(var plot in p.PlotPanels){var corners=new Vector3[4];plot.GetComponent<RectTransform>().GetWorldCorners(corners);Add("plot "+plot.ViewId,corners);}
            foreach(var video in p.Session.Scene.Representations.Where(e=>e.kind=="video"&&p.videos!=null&&p.videos.PanelVisible(e.Key)))Add("video "+video.Key,p.videos.PanelWorldCorners(video.Key));
            if(p.WorkspacePanels.BrowserVisible)Add("browser",p.WorkspacePanels.BrowserWorldCorners);
            var timelineCorners=new Vector3[4];p.Timeline.GetComponent<RectTransform>().GetWorldCorners(timelineCorners);Add("timeline",timelineCorners);
            Require(p.Timeline.Rendering,"timeline is not rendered");
            foreach(var panel in panels)foreach(var corner in panel.Corners)Require(corner.x>=0&&corner.x<=1600&&corner.y>=0&&corner.y<=1200,"panel outside initial capture frustum: "+panel.Name+" "+corner);
            for(var i=0;i<panels.Count;i++)for(var j=i+1;j<panels.Count;j++)
            {
                var a=panels[i].Corners;var b=panels[j].Corners;var separated=false;
                foreach(var quad in new[]{a,b})for(var k=0;k<4;k++)
                {
                    var edge=quad[(k+1)%4]-quad[k];var axis=new Vector2(-edge.y,edge.x).normalized;
                    var amin=float.PositiveInfinity;var amax=float.NegativeInfinity;var bmin=amin;var bmax=amax;
                    foreach(var point in a){var at=Vector2.Dot(point,axis);amin=Mathf.Min(amin,at);amax=Mathf.Max(amax,at);}
                    foreach(var point in b){var at=Vector2.Dot(point,axis);bmin=Mathf.Min(bmin,at);bmax=Mathf.Max(bmax,at);}
                    if(amax<=bmin+1 || bmax<=amin+1)separated=true;
                }
                Require(separated,"overlapping visible panels: "+panels[i].Name+" / "+panels[j].Name);
            }
        }
        static void TestMotion(RerunTheme theme)
        {
            var root=new GameObject("M3 deterministic motion check");var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;
            try
            {
                motion.Place(Vector3.zero,0);motion.requested=true;
                for(var i=0;i<=20;i++)motion.EvaluateAt(i/120.0);
                motion.requested=false;motion.EvaluateAt(21/120.0);var before=root.transform.position;
                motion.Place(new Vector3(.2f,0,.1f),45);motion.requested=true;
                Require(root.transform.position==before,"interrupted transition reset position");motion.EvaluateAt(22/120.0);
                Require(Vector3.Distance(root.transform.position,before)<.02f,"interrupted transition jumped");
                motion.SetInitialScale(.01f);motion.PrepareContentReveal();
                Require(motion.Opacity==0&&Mathf.Abs(root.transform.localScale.x-.01f*theme.motionAppearScale)<.000001f,"initial content reveal did not normalize before visibility");
                motion.SetReducedMotion(true);motion.EvaluateAt(23/120.0);var position=root.transform.position;var scale=root.transform.localScale;
                motion.requested=false;for(var i=24;i<144;i++)motion.EvaluateAt(i/120.0);
                Require(root.transform.position==position&&root.transform.localScale==scale,"reduced motion animated pose");
                Require(motion.Visibility==WorkspaceVisibility.Hidden,"reduced-motion fade never hid");
                Require(WorkspaceManipulator.SoftLimit(100,.01f,1,.1f)<1.1f,"grab soft limit unbounded");
            }
            finally {UnityEngine.Object.DestroyImmediate(root);}
        }
        static void TestTabs(WorkspacePresenter p)
        {
            var root=new GameObject("M3 container interaction check");var browser=root.AddComponent<ReplayWorkspacePanels>();browser.Initialize(p.theme);browser.SetAnchor(p.motion.transform);
            try
            {
                var views=(JArray)p.Session.Blueprint["views"];var first=views.OfType<JObject>().First(v=>(string)v["class"]=="Spatial3D")["view_id"].Value<uint>();
                var second=views.OfType<JObject>().First(v=>(string)v["class"]!="Spatial3D")["view_id"].Value<uint>();
                browser.Apply(JObject.FromObject(new {root_container=99,views=views,containers=new[]{new {container_id=99,kind="Tabs",active_tab=0,children=new[]{new {view_id=first},new {view_id=second}}}}}),p.Session.Recording,p.Session.Scene.Representations);
                Require(browser.TabContainerCount==1&&browser.VisibleViews.Contains(first)&&!browser.VisibleViews.Contains(second),"initial tab membership wrong");
                browser.SetActiveTab(99,1);Require(browser.ActiveTab(99)==1&&browser.VisibleViews.Contains(second)&&!browser.VisibleViews.Contains(first),"tab activation did not change membership");
                RerunXR.Presentation.Editor.PresentationAssetVerification.VerifyRestoreViews(browser,second,first,p.Session.Scene.Representations.First().entity_idx);
            }
            finally {UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void Cleanup()
        {
            stalled?.Stop();stalled=null;
            if(owner!=null){owner.endpoint=endpoint??owner.endpoint;if(owner.ReducedMotion!=reduced)owner.SetReducedMotion(reduced);}
        }
    }
}
