using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Original SDK rows share one source across independent native views.
    /// Supplemental synthetic regression; no authentic robot evidence is claimed.</summary>
    [InitializeOnLoad]
    public static class MixedArchetypeReplayVerification
    {
        const string Active="rerunxr.mixed.active",Deadline="rerunxr.mixed.deadline";
        static JObject reference;
        static Task pending;
        static int stage,index,stable,checks,gpuChecks;
        static long revision,target;
        static uint spatial,image,document,plot,sourceId;
        static bool sourceKnown;
        static RecordedTextPanelRenderer retainedDocument;
        static readonly Dictionary<long,string> resourceEpochs=new Dictionary<long,string>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"mixed-archetypes");
        static string Reference=>Environment.GetEnvironmentVariable("RERUN_XR_MIXED_REFERENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"mixed-archetypes-next/source/reference.json");
        static MixedArchetypeReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool yes,string why){if(!yes)throw new InvalidOperationException("Mixed archetypes: "+why);checks++;}
        static string SourcePath(SceneEntity entity)=>(string)entity.Parameters["entity_path"]??"";
        static void Load(){reference=JObject.Parse(File.ReadAllText(Reference));Need((bool)reference["synthetic"],"source provenance");}
        public static void Run()
        {
            stage=index=stable=checks=gpuChecks=0;sourceKnown=false;resourceEpochs.Clear();retainedDocument=null;Load();
            var source=Environment.GetEnvironmentVariable("RERUN_XR_MIXED_SOURCE")??Path.Combine(Path.GetDirectoryName(Reference),"mixed.rrd");
            using(var sha=SHA256.Create())Need(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(source))).Replace("-","").ToLowerInvariant()==(string)reference["rrd_sha256"],"original source checksum changed");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();RerunXR.Presentation.Editor.RecordedPanelFontAssets.Ensure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(7).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Seek(WorkspacePresenter p,long time){target=time;revision=p.Session.SceneRevision;stable=0;pending=p.Session.SendAsync(new{type="time_request",timeline="frame",t=time,mode="paused"},CancellationToken.None);}
        static bool PanelsReady(WorkspacePresenter p)=>p.TextPanels.Select(panel=>panel.GetComponent<Canvas>()).Concat(p.PlotPanels.Select(panel=>panel.GetComponent<Canvas>())).Concat(p.RecordedCanvases.GetComponentsInChildren<Canvas>(true)).Where(canvas=>canvas.enabled&&canvas.gameObject.activeInHierarchy).All(canvas=>canvas.GetComponent<CanvasGroup>()==null||canvas.GetComponent<CanvasGroup>().alpha>.999f);
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Scene.MatchesCursor("frame",target)&&p.Session.Timeline.Current.t==target&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>.999f&&p.motion.PoseAtRest&&PanelsReady(p)&&++stable>=6;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage+" seek "+index);if(!EditorApplication.isPlaying)return;if(reference==null)Load();
                if(pending!=null){if(!pending.IsCompleted)return;pending.GetAwaiter().GetResult();pending=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");if(!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(stage==0){
                    Need(p.Session.Layout.Recorded,"recorded view layout was replaced");uint Id(string type)=>(uint)p.Session.Blueprint["views"].Single(view=>(string)view["class"]==type)["view_id"];
                    spatial=Id("Spatial3D");image=Id("Spatial2D");document=Id("TextDocument");plot=Id("TimeSeries");Need(new[]{spatial,image,document,plot}.Distinct().Count()==4,"source classes collapsed into one view");p.SetReducedMotion(true);
                    pending=p.Session.SendAsync(new{type="plot_window_request",view_id=plot,start=0,end=26,pixels=640},CancellationToken.None);stage=1;return;
                }
                if(stage==1){var series=p.Session.Scene.Representations.FirstOrDefault(e=>e.view_id==plot&&e.kind=="series");if(series==null||(long)series.Parameters["window"][0]!=0||(long)series.Parameters["window"][1]!=26||p.Loading)return;Seek(p,(long)reference["seek_order"][index]);stage=2;return;}
                if(stage==2){
                    if(!Settled(p))return;Verify(p,null,true);if(index==0)CaptureWorkspace(p,"initial-four-views.png");if(index==4)CaptureWorkspace(p,"recreated-four-views.png");
                    if(++index<reference["seek_order"].Count()){Seek(p,(long)reference["seek_order"][index]);return;}
                    revision=p.Session.SceneRevision;stable=0;p.WorkspacePanels.SetViewVisible(image,false);stage=3;return;
                }
                if(stage==3){if(p.Session.SceneRevision<=revision||p.Loading||!PanelsReady(p)||++stable<6)return;Verify(p,image,true);Need(p.Session.Scene.Representations.All(e=>e.view_id!=image),"hidden image view still extracted");revision=p.Session.SceneRevision;stable=0;p.WorkspacePanels.SetViewVisible(image,true);stage=4;return;}
                if(stage==4){if(p.Session.SceneRevision<=revision||p.Loading||!PanelsReady(p)||++stable<6)return;Verify(p,null,true);revision=p.Session.SceneRevision;stable=0;p.WorkspacePanels.SetViewVisible(spatial,false);stage=5;return;}
                if(stage==5){if(p.Session.SceneRevision<=revision||p.Loading||!PanelsReady(p)||++stable<6)return;Verify(p,spatial,false);Need(p.Session.Scene.Representations.All(e=>e.view_id!=spatial),"hidden geometry view still extracted");revision=p.Session.SceneRevision;stable=0;p.WorkspacePanels.SetViewVisible(spatial,true);stage=6;return;}
                if(stage==6){if(p.Session.SceneRevision<=revision||p.Loading||!PanelsReady(p)||++stable<6)return;Verify(p,null,true);Need(p.Session.Blobs.Bytes<=256L*1024*1024&&p.TextPanels.All(panel=>panel.PoolCount==14),"mixed views escaped shared residency/recycled rows");CaptureWorkspace(p,"hidden-restored-four-views.png");Finish(null);}
            }catch(Exception error){Debug.LogException(error);Finish(error);}
        }
        static SceneEntity Part(WorkspacePresenter p,uint view,string kind)=>p.Session.Scene.Representations.Single(e=>e.view_id==view&&e.kind==kind&&SourcePath(e)=="/shared");
        static void Verify(WorkspacePresenter p,uint? hidden,bool drawPoints)
        {
            var parts=p.Session.Scene.Representations.Where(e=>SourcePath(e)=="/shared").ToArray();Need(parts.Length>0&&!parts.Any(e=>e.kind=="unsupported"||e.kind=="panel_diagnostic"),"compatible class rejected another class on /shared");
            var ids=parts.Select(e=>e.entity_idx).Distinct().ToArray();Need(ids.Length==1,"view/provider invented a source entity ID");if(sourceKnown)Need(ids[0]==sourceId,"source ID changed across seeks/visibility");else{sourceId=ids[0];sourceKnown=true;}
            long frame=p.Session.Timeline.Current.t;bool alive=frame<10||frame>=20;int epoch=frame>=20?20:0;var row=reference["rows"].Single(r=>(long)r["frame"]==frame);
            var geom=parts.Where(e=>e.view_id==spatial&&e.kind=="points").ToArray();var rasters=parts.Where(e=>e.view_id==image&&e.kind=="image").ToArray();Need(geom.Length==(alive&&hidden!=spatial?1:0),"points clear/recreate or view membership differs");Need(rasters.Length==(alive&&hidden!=image?1:0),"image clear/recreate or view membership differs");
            var doc=Part(p,document,"text_document");var panel=p.TextPanels.Single(item=>item.ViewId==document);if(retainedDocument==null)retainedDocument=panel;Need(ReferenceEquals(panel,retainedDocument)&&panel.PoolCount==14,"unrelated geometry/image changes replaced the document panel");
            if(frame==10)Need(doc.Parameters["document"].Type==JTokenType.Null&&panel.SourceDocument==null&&panel.VisibleRows==0,"source clear retained document pixels/rows");
            else{Need((string)doc.Parameters["document"]["text"]==(string)row["text"]&&panel.SourceDocument==(string)row["text"],"original source document differs");Need(panel.VisibleRows==1&&panel.GraphicAt(0).text==(string)row["text"],"source document glyph row absent");gpuChecks+=DifferentialPixels(panel.GetComponent<Canvas>(),new MaskableGraphic[]{panel.GraphicAt(0)},"document-"+frame+".png");}
            var series=Part(p,plot,"series");var channels=PlotChannelStyle.Read(series.Parameters["channels"]);Need(channels.Length==1&&channels[0].EntityIndex==sourceId&&channels[0].EntityPath=="/shared","plot source provenance differs");var tile=new SeriesTile(p.Session.Blobs.Get(series.blob_ids.Single()));var data=tile.Series.Single();var expected=reference["rows"].Where(r=>r["scalar"]!=null).ToArray();Need(data.Times.SequenceEqual(expected.Select(r=>(long)r["frame"]))&&data.Values.SequenceEqual(expected.Select(r=>(float)r["scalar"])),"visible plot window lost/rewrote original scalar rows");Need(data.Min.SequenceEqual(data.Values)&&data.Max.SequenceEqual(data.Values),"scalar envelopes differ");
            var plotPanel=p.PlotPanels.Single(item=>item.ViewId==plot);Need(plotPanel.SampleCount==5&&plotPanel.TraceVertexCount>0&&plotPanel.AllTracesPopulated,"plot has source data but no production trace");gpuChecks+=DifferentialPixels(plotPanel.GetComponent<Canvas>(),plotPanel.GetComponentsInChildren<PlotGraphic>().Cast<MaskableGraphic>().ToArray(),"scalar-"+frame+".png");
            if(!alive){Need(!p.points.PickDraws(spatial).Any(),"clear retained visible point draws");Need(p.RecordedCanvases.GetComponentsInChildren<ImageLayerPresenter>(true).All(layer=>layer.RasterCount==0),"clear retained source image raster pixels");return;}
            var source=reference["rows"].Single(r=>(int)r["frame"]==epoch);
            if(hidden!=spatial){var point=geom.Single();var pt=new PointTile(p.Session.Blobs.Get(point.blob_ids.Single()));Need(pt.Count==2,"point reducer lost native source points");var order=Enumerable.Range(0,pt.Count).OrderBy(i=>pt.Coordinate(i,0)).ToArray();for(int i=0;i<2;i++){for(int a=0;a<3;a++)Need(Math.Abs(pt.Coordinate(order[i],a)-(float)source["points"][i][a])<1e-5,"native point coordinate changed");var color=i==0?new byte[]{255,80,0,255}:new byte[]{0,180,255,255};Need(pt.Frame.Skip(pt.ColoursOffset+order[i]*4).Take(4).SequenceEqual(color),"source point/color association changed during tiling");}if(drawPoints)gpuChecks+=PointPixels(p,point,pt,order,frame);}
            if(hidden!=image){var raster=rasters.Single();var siblings=parts.Where(e=>e.kind=="image").ToArray();Need(siblings.All(e=>e.blob_ids.SequenceEqual(raster.blob_ids)),"compatible views duplicated the immutable IMG resource");Need(p.images.Get(raster.blob_ids.Single())!=null&&p.RecordedCanvases.TryPresentedRasterComposition(raster.Key,out var composition)&&composition.Rasters.Length==1,"source image has not reached the production composed canvas");gpuChecks+=ImagePixels(p,raster,source,frame);}
            if(hidden==null){var fingerprint=string.Join(";",parts.OrderBy(e=>e.view_id).ThenBy(e=>e.kind).Select(e=>e.view_id+":"+e.kind+":"+string.Join(",",e.blob_ids)));if(resourceEpochs.TryGetValue(frame,out var before))Need(before==fingerprint,"repeat/reverse changed immutable source blob IDs");else resourceEpochs[frame]=fingerprint;}
        }
        sealed class CanvasRead:IDisposable
        {
            public Camera Camera;public Texture2D Image;readonly GameObject cameraObject;readonly RenderTexture target;readonly Dictionary<GameObject,int> layers=new Dictionary<GameObject,int>();
            public CanvasRead(Canvas canvas){cameraObject=new GameObject("Mixed source production UI camera",typeof(Camera));Camera=cameraObject.GetComponent<Camera>();Camera.enabled=false;Camera.orthographic=true;Camera.clearFlags=CameraClearFlags.SolidColor;Camera.backgroundColor=Color.black;Camera.cullingMask=1<<29;Camera.nearClipPlane=.001f;Camera.farClipPlane=5;var rect=canvas.GetComponent<RectTransform>();var corners=new Vector3[4];rect.GetWorldCorners(corners);var center=(corners[0]+corners[2])*.5f;Camera.transform.SetPositionAndRotation(center-canvas.transform.forward,Quaternion.LookRotation(canvas.transform.forward,canvas.transform.up));Camera.orthographicSize=Mathf.Max(Vector3.Distance(corners[0],corners[1])*.55f,Vector3.Distance(corners[1],corners[2])*.55f/(800f/600));target=new RenderTexture(800,600,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();Camera.targetTexture=target;Camera.aspect=800f/600;foreach(var t in canvas.GetComponentsInChildren<Transform>(true)){layers[t.gameObject]=t.gameObject.layer;t.gameObject.layer=29;}Render();}
            public void Render(){Canvas.ForceUpdateCanvases();Camera.Render();if(Image!=null)UnityEngine.Object.DestroyImmediate(Image);Image=Read(target);}
            public Color Sample(Transform owner,Vector3 local){var pixel=Camera.WorldToScreenPoint(owner.TransformPoint(local));Need(pixel.x>=0&&pixel.x<Image.width&&pixel.y>=0&&pixel.y<Image.height,"source pixel outside isolated production canvas");return Image.GetPixel(Mathf.RoundToInt(pixel.x),Mathf.RoundToInt(pixel.y));}
            public void Dispose(){foreach(var item in layers)if(item.Key!=null)item.Key.layer=item.Value;if(Image!=null)UnityEngine.Object.DestroyImmediate(Image);Camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(cameraObject);}
        }
        static int DifferentialPixels(Canvas canvas,MaskableGraphic[] graphics,string filename)
        {
            Need(graphics.Length>0&&graphics.All(g=>g.gameObject.activeInHierarchy),"source UI graphics missing");using(var capture=new CanvasRead(canvas)){var before=capture.Image.GetPixels32();var colors=graphics.Select(g=>g.color).ToArray();try{foreach(var graphic in graphics){var c=graphic.color;c.a=0;graphic.color=c;}capture.Render();var after=capture.Image.GetPixels32();int changed=before.Zip(after,(a,b)=>Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b)>15).Count(v=>v);Need(changed>15,"source UI contributes no actual GPU pixels: "+filename);return changed;}finally{for(int i=0;i<graphics.Length;i++)graphics[i].color=colors[i];Canvas.ForceUpdateCanvases();capture.Render();File.WriteAllBytes(Path.Combine(Output,filename),capture.Image.EncodeToPNG());}}
        }
        static int ImagePixels(WorkspacePresenter p,SceneEntity raster,JToken source,long frame)
        {
            var shownField=typeof(ImageLayerPresenter).GetField("shown",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);Need(shownField!=null,"production image presentation identity field missing");var layer=p.RecordedCanvases.GetComponentsInChildren<ImageLayerPresenter>(true).Single(l=>shownField.GetValue(l) is SceneEntity shown&&shown.Key.Equals(raster.Key));Need(layer.RasterCount==1,"selected Spatial2D source presentation must contain exactly one raster");var graphic=layer.Primary;using(var capture=new CanvasRead(graphic.GetComponentInParent<Canvas>())){var mesh=UnityEngine.Object.Instantiate(graphic.canvasRenderer.GetMesh());try{Need(mesh.vertexCount==4,"composed source raster has no actual quad");var vertices=mesh.vertices;var uv=mesh.uv;var triangles=mesh.triangles;for(int i=0;i<4;i++){var sample=new Vector2((i%2+.5f)/2,(i/2+.5f)/2);Vector3 position=default;bool found=false;for(int j=0;j<triangles.Length;j+=3){var a=uv[triangles[j]];var b=uv[triangles[j+1]];var c=uv[triangles[j+2]];float den=(b.y-c.y)*(a.x-c.x)+(c.x-b.x)*(a.y-c.y);float x=((b.y-c.y)*(sample.x-c.x)+(c.x-b.x)*(sample.y-c.y))/den;float y=((c.y-a.y)*(sample.x-c.x)+(a.x-c.x)*(sample.y-c.y))/den;if(x>=-.001f&&y>=-.001f&&x+y<=1.001f){position=vertices[triangles[j]]*x+vertices[triangles[j+1]]*y+vertices[triangles[j+2]]*(1-x-y);found=true;break;}}Need(found,"source texel has no production UV mapping");var actual=capture.Sample(graphic.transform,position);var rgba=source["rgba"][i];var expected=((Color)new Color32((byte)rgba[0],(byte)rgba[1],(byte)rgba[2],255)).linear;float alpha=(float)rgba[3]/255;expected=expected*alpha+p.theme.dataWell.linear*(1-alpha);Need(Math.Abs(actual.r-expected.r)<.035f&&Math.Abs(actual.g-expected.g)<.035f&&Math.Abs(actual.b-expected.b)<.035f,"source RGBA/alpha texel differs in production shared canvas");if((int)source["frame"]==20&&i<2)Need(actual.b>.002f,"recreated image retained old GPU pixel bytes");}File.WriteAllBytes(Path.Combine(Output,"image-"+frame+".png"),capture.Image.EncodeToPNG());return 4;}finally{UnityEngine.Object.DestroyImmediate(mesh);}}
        }
        static int PointPixels(WorkspacePresenter p,SceneEntity source,PointTile tile,int[] order,long frame)
        {
            var draw=p.points.PickDraws(spatial).Single(d=>d.BlobId==tile.Header.BlobId);var old=p.points.view;int layer=p.points.RenderLayer;var go=new GameObject("Mixed source production point camera",typeof(Camera));var camera=go.GetComponent<Camera>();camera.enabled=false;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;camera.nearClipPlane=.001f;camera.farClipPlane=5;camera.orthographic=true;var matrix=draw.Scene*draw.RootFromGeometry;var centers=order.Select(i=>matrix.MultiplyPoint3x4(new Vector3(tile.Coordinate(i,0),tile.Coordinate(i,1),tile.Coordinate(i,2)))).ToArray();var center=(centers[0]+centers[1])*.5f;var right=(centers[1]-centers[0]).normalized;var up=Vector3.Cross(Vector3.forward,right).normalized;if(up.sqrMagnitude<.5f)up=Vector3.up;var forward=Vector3.Cross(right,up).normalized;camera.transform.SetPositionAndRotation(center-forward,Quaternion.LookRotation(forward,up));camera.orthographicSize=Mathf.Max(.05f,Vector3.Distance(centers[0],centers[1])*.7f);camera.aspect=1;var target=new RenderTexture(256,256,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            try{p.points.view=camera;p.points.RenderLayer=29;p.points.RenderPass();Need(p.points.LastDrawPairs==1,"mixed source did not issue its production point draw");camera.Render();var pixels=Read(target);try{for(int i=0;i<2;i++){var xy=camera.WorldToScreenPoint(centers[i]);var actual=pixels.GetPixel(Mathf.RoundToInt(xy.x),Mathf.RoundToInt(xy.y));var expected=((Color)(i==0?new Color32(255,80,0,255):new Color32(0,180,255,255))).linear;Need(Math.Abs(actual.r-expected.r)<.06f&&Math.Abs(actual.g-expected.g)<.06f&&Math.Abs(actual.b-expected.b)<.06f,"original source point has no matching production GPU pixel");}File.WriteAllBytes(Path.Combine(Output,"points-"+frame+".png"),pixels.EncodeToPNG());}finally{UnityEngine.Object.DestroyImmediate(pixels);}return 2;}finally{p.points.view=old;p.points.RenderLayer=layer;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(go);}
        }
        static Texture2D Read(RenderTexture target){var old=RenderTexture.active;try{RenderTexture.active=target;var image=new Texture2D(target.width,target.height,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();return image;}finally{RenderTexture.active=old;}}
        static void CaptureWorkspace(WorkspacePresenter p,string file)=>Go2ReplayVerification.Capture(p,Path.Combine(Output,file));
        static void Finish(Exception error){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result=error==null?"passed":"failed",stage,index,error=error?.ToString(),checks,gpu_pixel_checks=gpuChecks,synthetic=true,authentic_demo_evidence=false,rrd_sha256=(string)reference?["rrd_sha256"],shared_source_id=sourceId,seeks=10,independent_views=4,hardware_verified=false},Formatting.Indented));SessionState.SetBool(Active,false);if(error==null)Debug.Log("RERUN_XR_MIXED_ARCHETYPE_PASS original_source_image_points_document_scalar_clear_reverse_views");EditorApplication.Exit(error==null?0:1);}
    }
}
