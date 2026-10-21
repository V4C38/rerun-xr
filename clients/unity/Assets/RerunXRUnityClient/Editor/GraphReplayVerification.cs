using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Original empirical graph -> ordinary file source -> graph wire -> production UI.</summary>
    [InitializeOnLoad]public static class GraphReplayVerification
    {
        const string Active="rerunxr.graph.active",Deadline="rerunxr.graph.deadline";static int stage,stable,pixels;static long revision,target;static Task request;static JObject reference;static uint empirical,synthetic,alternate;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"graph");
        static string Reference=>Environment.GetEnvironmentVariable("RERUN_XR_GRAPH_REFERENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"graph-next/corpus/source-reference.json");
        static GraphReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Graph replay: "+reason);}
        public static void Run(){reference=JObject.Parse(File.ReadAllText(Reference));Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
        static void Seek(WorkspacePresenter p,long time){target=time;revision=p.Session.SceneRevision;stable=0;request=p.Session.SendAsync(new{type="time_request",timeline="recording",t=time,mode="paused"},CancellationToken.None);}
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Scene.MatchesCursor("recording",target)&&!p.Loading&&p.motion.Opacity>.999f&&p.GraphPanels.All(panel=>panel.GetComponent<CanvasGroup>().alpha>.99f)&&++stable>=6;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout at stage"+stage);if(!EditorApplication.isPlaying)return;if(reference==null)reference=JObject.Parse(File.ReadAllText(Reference));if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null)Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(stage==0){var views=p.Session.Blueprint["views"].ToArray();empirical=(uint)views.Single(v=>((string)v["name"]).StartsWith("Observed Zachary"))["view_id"];synthetic=(uint)views.Single(v=>((string)v["name"]).StartsWith("Synthetic directed"))["view_id"];alternate=(uint)views.Single(v=>((string)v["name"]).StartsWith("Same original"))["view_id"];Seek(p,0);stage=1;return;}
                if(stage==1){if(!Settled(p)||!p.GraphPanels.All(panel=>panel.Data.Settled))return;VerifyOriginal(p);var syntheticPanel=p.GraphPanels.Single(v=>v.ViewId==synthetic);Need(syntheticPanel.Data.Edges.Length==5&&syntheticPanel.Data.Edges.All(e=>e.Directed),"directed/multiple/self edges missing");Need(syntheticPanel.Data.Nodes.All(n=>n.Fixed),"authored source positions are not fixed");pixels+=Gpu(syntheticPanel,Path.Combine(Output,"synthetic-edge-shapes.png"),p.theme.textSubdued);pixels+=Gpu(p.GraphPanels.Single(v=>v.ViewId==alternate),Path.Combine(Output,"original-network-alternate.png"),p.theme.textSubdued);
                    var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"production pointer router missing");var ray=new Ray(syntheticPanel.transform.TransformPoint(new Vector3(0,-140,-100)),syntheticPanel.transform.forward);input.SubmitRay(ray,true,2);Need(syntheticPanel.Captured,"graph did not capture production input");input.SubmitRay(new Ray(ray.origin+syntheticPanel.transform.right*2,ray.direction),true,2);Need(syntheticPanel.Captured,"graph pan lost capture to a peer/outside ray");input.SubmitRay(ray,false,2);Need(!syntheticPanel.Captured,"graph pointer release stuck");syntheticPanel.Fit();
                    CaptureWorkspace(Path.Combine(Output,"observed-network-workspace.png"));Seek(p,2_000_000_000);stage=2;return;}
                if(stage==2){if(!Settled(p))return;Need(p.GraphPanels.Single(v=>v.ViewId==synthetic).Data.Nodes.Length==0,"graph clear retained nodes");VerifyOriginal(p);Seek(p,0);stage=3;return;}
                if(stage==3){if(!Settled(p))return;Need(p.GraphPanels.Single(v=>v.ViewId==synthetic).Data.Nodes.Length==3,"reverse seek failed source graph restore");VerifyOriginal(p);revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="subscribe_request",views=p.WorkspacePanels.VisibleViews.Where(v=>v!=alternate).ToArray()},CancellationToken.None);stage=4;return;}
                if(stage==4){if(p.Session.SceneRevision<=revision||p.Loading)return;Need(p.GraphPanels.All(v=>v.ViewId!=alternate)&&p.Session.Scene.Representations.All(e=>e.view_id!=alternate),"hidden graph retained resources/extracted parts");Need(p.GraphPanels.All(v=>v.LabelPoolCount<=64&&v.TraceVertexCount<65000),"graph residency admission failed");File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",source="Original Zachary1977 empirical social-network topology from NetworkX3.4.2",source_sha256=(string)reference["source_sha256"],source_nodes=34,source_edges=78,derived_force_layout="fjadra0.2.1",synthetic_supplement="separate source path: directed/multiple/self/fixed/clear/reverse",shared_source_ids=true,authored_node_overrides=true,actual_gpu_reads=pixels,production_pointer_capture=true,hidden_view_suppression=true,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_GRAPH_REPLAY_PASS original_topology_force_layout_ui_gpu_capture_clear_reverse_hide");EditorApplication.Exit(0);}
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void VerifyOriginal(WorkspacePresenter p)
        {
            var first=p.GraphPanels.Single(v=>v.ViewId==empirical).Data;var second=p.GraphPanels.Single(v=>v.ViewId==alternate).Data;Need(first.Nodes.Length==34&&first.Edges.Length==78,"original empirical topology counts differ");
            foreach(var row in reference["nodes"]){var n=first.Nodes.Single(n=>n.Id==(string)row["id"]);Need(n.Color.SequenceEqual(row["rgba"].Values<byte>()),"original source color metadata differs");Need(second.Nodes.Single(x=>x.Id==n.Id).EntityIndex==n.EntityIndex,"views synthesized different source IDs");}
            var actual=first.Edges.Select(e=>new[]{int.Parse(first.Nodes[e.Source].Id),int.Parse(first.Nodes[e.Target].Id)}.OrderBy(n=>n).ToArray()).Select(e=>e[0]+":"+e[1]).OrderBy(v=>v).ToArray();var expected=reference["edges"].Select(e=>(string)e["source"]+":"+(string)e["target"]).OrderBy(v=>v).ToArray();Need(actual.SequenceEqual(expected),"original empirical source relationships changed");Need(second.Background!=null&&second.Background.SequenceEqual(new byte[]{18,22,30,255})&&second.Bounds!=null&&second.Bounds.SequenceEqual(new float[]{-400,400,-400,400}),"recorded graph background/visual bounds ignored");Need(second.Nodes.All(n=>n.Label==null&&Math.Abs(n.Radius-8)<1e-6&&n.Color.SequenceEqual(new byte[]{20,200,80,255})),"recorded per-view GraphNodes overrides were ignored");
        }
        static void CaptureWorkspace(string path){var camera=Camera.main;Need(camera!=null,"workspace camera missing");var previous=camera.targetTexture;var target=new RenderTexture(1440,960,24,RenderTextureFormat.ARGB32);target.Create();Texture2D image=null;try{camera.targetTexture=target;Canvas.ForceUpdateCanvases();camera.Render();var active=RenderTexture.active;RenderTexture.active=target;image=new Texture2D(1440,960,TextureFormat.RGBA32,false);image.ReadPixels(new Rect(0,0,1440,960),0,0);image.Apply();RenderTexture.active=active;File.WriteAllBytes(path,image.EncodeToPNG());}finally{camera.targetTexture=previous;if(image!=null)UnityEngine.Object.DestroyImmediate(image);target.Release();UnityEngine.Object.DestroyImmediate(target);}}
        static int Gpu(GraphPanelRenderer panel,string path,Color sourceEdgeColor)
        {
            panel.Fit();var root=new GameObject("Graph verification camera");var camera=root.AddComponent<Camera>();camera.transform.SetPositionAndRotation(panel.transform.position-panel.transform.forward*.7f,panel.transform.rotation);camera.orthographic=true;camera.orthographicSize=230*panel.transform.lossyScale.y*1.02f;camera.aspect=720f/460;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var transform in layers.Keys)transform.gameObject.layer=29;camera.cullingMask=1<<29;
            var target=new RenderTexture(720,460,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D image=null;
            try{Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;RenderTexture.active=target;image=new Texture2D(720,460,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,720,460),0,0);image.Apply();RenderTexture.active=previous;Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllBytes(path,image.EncodeToPNG());int reads=0;
                for(int i=0;i<panel.Data.Nodes.Length;i++){var node=panel.Data.Nodes[i];var local=panel.NodePosition(i)+new Vector2(0,-24);var size=panel.NodeSize(i);local+=new Vector2(-size.x*.5f+Mathf.Min(3,size.x*.25f),-size.y*.5f+Mathf.Min(3,size.y*.25f));var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(local));if(screen.x<2||screen.x>=718||screen.y<2||screen.y>=458)continue;var color=image.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));int dominant=node.Color[0]>node.Color[1]?(node.Color[0]>node.Color[2]?0:2):(node.Color[1]>node.Color[2]?1:2);float[] c={color.r,color.g,color.b};Need(c[dominant]>.08f&&c[dominant]>c[(dominant+1)%3]*1.3f,"production graph node has no source-colored pixels");reads++;}
                if(panel.Data.Edges.Length==5){
                    bool EdgePixel(Vector2 point){var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(point+new Vector2(0,-24)));for(int y=-3;y<=3;y++)for(int x=-3;x<=3;x++){int px=Mathf.RoundToInt(screen.x)+x,py=Mathf.RoundToInt(screen.y)+y;if(px<0||px>=720||py<0||py>=460)continue;var c=image.GetPixel(px,py);var expected=sourceEdgeColor.linear;if(Mathf.Abs(c.r-expected.r)<.02f&&Mathf.Abs(c.g-expected.g)<.02f&&Mathf.Abs(c.b-expected.b)<.02f)return true;}return false;}
                    var a=panel.NodePosition(0);var b=panel.NodePosition(1);for(int slot=-1;slot<=1;slot++){Need(EdgePixel((a+b)*.5f+Vector2.up*slot*9),"directed/multiple edge has no independent GPU trace at slot "+slot+" endpoints "+a+" / "+b);reads++;}
                    var half=panel.NodeSize(0)*.5f;float radius=Mathf.Max(half.x,half.y)+18;Need(EdgePixel(a+new Vector2(radius,radius+half.y)),"self edge has no independent GPU trace");reads++;
                }
                Need(reads>=3&&panel.TraceVertexCount>panel.Data.Nodes.Length*4,"production graph edges or node pixels missing");Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllBytes(path,image.EncodeToPNG());return reads;
            }finally{if(image!=null)UnityEngine.Object.DestroyImmediate(image);foreach(var layer in layers)if(layer.Key!=null)layer.Key.gameObject.layer=layer.Value;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);}
        }
    }
}
