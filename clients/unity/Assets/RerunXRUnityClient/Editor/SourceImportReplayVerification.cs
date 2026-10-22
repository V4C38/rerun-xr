using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
    /// <summary>Independent original PyArrow/FFmpeg oracle through the ordinary importer and production UI.</summary>
    [InitializeOnLoad]
    public static class SourceImportReplayVerification
    {
        const string Active="rerunxr.sourceimport.active",Deadline="rerunxr.sourceimport.deadline",Mode="rerunxr.sourceimport.mode";
        static JObject reference;static int stage,index,stable,scalarChecks,gpuChecks,pointerChecks,videoChecks;static uint view;static long revision,target,hiddenMembership;static int retainedHiddenMetadata;static PresentationKey[] hiddenVideoKeys=Array.Empty<PresentationKey>();static ulong pending;static Task request;static string selectedStore;static double nextProgress;static bool recordingSelected;static readonly Dictionary<string,string> rowIds=new Dictionary<string,string>();
        static readonly int[] Frames={0,30,60,30,0};
        static string Kind=>SessionState.GetString(Mode,"parquet");
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_SOURCE_IMPORT_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"source-import-unity-"+Kind);
        static string Reference=>Environment.GetEnvironmentVariable("RERUN_XR_SOURCE_IMPORT_REFERENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"source-import-next/unity-candidate/unity-source-reference.json");
        static string Version=>Environment.GetEnvironmentVariable("RERUN_XR_LEROBOT_VERSION")??"v21_apple_storage";
        static SourceImportReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool okay,string reason){if(!okay)throw new InvalidOperationException("Source import "+Kind+": "+reason);}
        public static void RunParquet(){Run("parquet");}
        public static void RunLeRobot(){Run("lerobot");}
        static void Run(string kind){Directory.CreateDirectory(OutputFor(kind));SessionState.SetString(Mode,kind);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
        static string OutputFor(string kind)=>Environment.GetEnvironmentVariable("RERUN_XR_SOURCE_IMPORT_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"source-import-unity-"+kind);
        static void Load(){reference=JObject.Parse(File.ReadAllText(Reference));Need((bool)reference["authentic_robot_source"]&&(bool)reference["upstream_video_transcodes"]&&!(bool)reference["unmodified_camera_bitstream"],"Source provenance flags missing");Need(reference["videos"][Version]!=null,"Unknown corpus version");}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout at stage "+stage);
                if(!EditorApplication.isPlaying)return;if(reference==null)Load();
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(EditorApplication.timeSinceStartup>=nextProgress){nextProgress=EditorApplication.timeSinceStartup+3;Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,index,kind=Kind,version=Version,selectedStore,ready=p?.Ready,loading=p?.Loading,status=p?.Status,error=p?.PresentationError,source=p?.Session?.Recording?["store_id"],membership_revision=p?.MembershipRevision,retained_video_panel_objects=p?.videos?.VisibleCount,video_panels=p?.Session?.Scene.Representations.Where(e=>e.kind=="video").Select(e=>new{e.view_id,e.entity_idx,canvas_visible=p.videos.PanelVisible(e.Key),panel_alpha=p.videos.PanelChrome(e.Key)?.GetComponent<CanvasGroup>()?.alpha,panel_motion_opacity=p.videos.PanelChrome(e.Key)?.GetComponent<MotionSystem>()?.Opacity}).ToArray(),video_resident_texture_bytes=p?.videos?.ResidentTextureBytes,video_input_samples=p?.Session?.Videos.InputSamples,video_input_bytes=p?.Session?.Videos.InputBytes,time=p?.Session?.Timeline.Current.t,scene=p?.Session?.Scene.Cursor,revision=p?.Session?.SceneRevision,visible=p?.WorkspacePanels?.VisibleViews,subscribed=p?.Session?.SubscribedViews.ToArray(),tables=p?.TablePanels.Select(t=>new{t.ViewId,t.Pending,t.PendingRequest,t.LastError,rows=t.Page?.Rows.Length}).ToArray(),videos=p?.Session?.Videos.Configurations.Select(c=>new{c.StreamId,c.TargetPts,c.Timescale,c.PtsOrigin,presented=p.videos.PresentedPts(c.StreamId),error=p.videos.DecoderError(c.StreamId)}).ToArray()},Formatting.Indented));}
                if(p==null||p.Session==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");Need(!(p.Status??"").Contains("request_failed"),p.Status??"request failed");
                // A normal multi-episode directory starts in the recording picker, before Ready.
                if(Kind=="lerobot"&&!recordingSelected)
                {
                    var choices=p.Session.RecordingBrowser.Choices;if(choices.Count==0)return;Need(choices.Count==3,"Original fixture must expose three distinct source recordings");var wanted=choices.Single(c=>c.StoreId.Split(':').Last()=="episode_0");Need(wanted.Available&&!string.IsNullOrWhiteSpace(wanted.Source),"Default episode source is not available");selectedStore=wanted.StoreId;recordingSelected=true;p.SelectRecording(selectedStore);return;
                }
                if(!p.Ready||p.Session.ActiveTimeline==null||p.WorkspacePanels==null)return;
                if(Kind=="parquet")Table(p);else Video(p);
            }
            catch(Exception error){Finish(false,error);}
        }
        static TablePanelRenderer TablePanel(WorkspacePresenter p)=>p.TablePanels.SingleOrDefault(v=>v.ViewId==view);
        static bool SettledPanel(Component panel){if(panel==null)return false;var group=panel.GetComponent<CanvasGroup>();var animation=panel.GetComponent<MotionSystem>();return group!=null&&group.alpha>=.999f&&animation!=null&&animation.Opacity>=.999f&&animation.PoseAtRest;}
        static bool SettledWorkspace(WorkspacePresenter p)=>p.motion.Opacity>=.999f&&p.motion.PoseAtRest;
        static bool TableReady(TablePanelRenderer t)=>t!=null&&!t.Pending&&t.Page!=null&&t.Page.RequestId>=pending&&t.Interactive&&SettledPanel(t);
        static void Await(TablePanelRenderer t){pending=t.PendingRequest;stable=0;}
        static void Table(WorkspacePresenter p)
        {
            if(stage==0){if(p.Loading||p.TablePanels.Count()!=1)return;var t=p.TablePanels.Single();if(t.Page==null||t.Pending||!t.Interactive)return;view=t.ViewId;Need(t.QueryTimeline=="row_index","Parquet clock must retain upstream-derived row_index");t.SetRange(0,35);Await(t);stage=1;return;}
            var panel=TablePanel(p);
            if(stage>=1&&stage<=6){if(!SettledWorkspace(p)||!TableReady(panel)||++stable<3)return;Need(string.IsNullOrEmpty(panel.LastError),panel.LastError??"table error");}
            if(stage==1){VerifyTable(panel,0,12);gpuChecks+=CaptureTable(panel,"original-parquet-first.png");var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"Production table pointer missing");var ray=new Ray(panel.transform.TransformPoint(new Vector3(-199,-210,-100)),panel.transform.forward);input.SubmitRay(ray,true,2);Need(panel.Captured,"Pointer14 did not capture Next");input.SubmitRay(ray,false,2);Need(!panel.Captured,"Pointer14 release stuck");pointerChecks+=2;Await(panel);stage=2;return;}
            if(stage==2){VerifyTable(panel,12,12);panel.PageBy(-1);Await(panel);stage=3;return;}
            if(stage==3){VerifyTable(panel,0,12);panel.ScrollColumns(1);Await(panel);stage=4;return;}
            if(stage==4){VerifyTable(panel,0,12);Need(panel.Page.ColumnOffset>0,"Column control did not move source window");panel.SetRange(149,160);Await(panel);stage=5;return;}
            if(stage==5){VerifyTable(panel,149,12);gpuChecks+=CaptureTable(panel,"original-parquet-middle.png");panel.SetRange(0,11);Await(panel);stage=6;return;}
            if(stage==6){VerifyTable(panel,0,12);revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(view,false);stage=7;return;}
            if(stage==7){if(p.Loading||p.TablePanels.Any(t=>t.ViewId==view)||p.Session.SubscribedViews.Contains(view))return;Need(!p.Session.Scene.Representations.Any(e=>e.kind=="table"&&e.view_id==view),"Hidden table source extraction retained");p.WorkspacePanels.SetViewVisible(view,true);stage=8;return;}
            if(stage==8){if(!SettledWorkspace(p)||!TableReady(panel)||p.Loading||!p.Session.SubscribedViews.Contains(view)||++stable<6)return;VerifyTable(panel,0,12);Need(panel.PoolCount==60&&panel.VisibleRows<=12,"Restored table pool grew");Finish(true,null);}
        }
        static void VerifyTable(TablePanelRenderer panel,int first,int count)
        {
            var page=panel.Page;Need(page.Rows.Length==count&&page.Rows.Select(r=>r.Time.Value).SequenceEqual(Enumerable.Range(first,count).Select(i=>(long)i)),"Independent original keyset rows differ");Need(panel.PoolCount==60&&panel.VisibleRows<=12,"Recycled cell bound exceeded");int checkedValues=0;
            for(int r=0;r<page.Rows.Length;r++)for(int c=0;c<page.Columns.Length;c++)
            {
                var col=page.Columns[c];var cell=page.Rows[r].Cells[c];var text=panel.CellGraphic(r,c);Need(!text.richText&&text.text==(cell.Null?"—":cell.Text+(cell.Truncated?"…":"")),"Production cell differs from typed plain-text source");
                var path=col.EntityPath;if(path==null)continue;string key=path.TrimStart('/');var expected=reference["parquet"]["rows"][(first+r).ToString(CultureInfo.InvariantCulture)]?[key];if(expected==null)continue;
                Need(!cell.Null&&!cell.Truncated&&cell.SourceTime==first+r&&!string.IsNullOrWhiteSpace(cell.SourceRowId),"Original value/source row provenance missing");string identity=(first+r)+":"+path;if(rowIds.TryGetValue(identity,out var old))Need(old==cell.SourceRowId,"Reverse/repeat changed importer source RowId");else rowIds.Add(identity,cell.SourceRowId);
                var actual=Regex.Matches(cell.Text,@"(?<![A-Za-z_])[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?").Cast<Match>().Select(m=>double.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();var values=expected is JArray array?array.ToArray():new[]{expected};Need(actual.Length==values.Length,"Original source instance cardinality changed");
                for(int i=0;i<actual.Length;i++){if(key=="action"||key=="observation.state"||key=="timestamp")Need(BitConverter.ToInt32(BitConverter.GetBytes((float)actual[i]),0)==BitConverter.ToInt32(BitConverter.GetBytes((float)values[i]),0),"Original PyArrow f32 bits differ");else Need(actual[i]==(double)values[i],"Original integer source value differs");checkedValues++;}
            }
            Need(checkedValues>0,"No independently referenced source values visible");scalarChecks+=checkedValues;
        }
        static void Seek(WorkspacePresenter p,int frame){target=frame;revision=p.Session.SceneRevision;stable=0;request=p.Session.SendAsync(new{type="time_request",timeline="frame_index",t=frame,mode="paused"},CancellationToken.None);}
        static bool VideoReady(WorkspacePresenter p)=>SettledWorkspace(p)&&p.Session.Scene.Representations.Where(e=>e.kind=="video").All(e=>SettledPanel(p.videos.PanelChrome(e.Key)))&&!p.Loading&&p.Session.Timeline.Current.timeline=="frame_index"&&p.Session.Timeline.Current.t==target&&p.Session.Scene.Cursor==target&&p.Session.SceneRevision>revision&&p.Session.Videos.Count==1&&p.Session.Videos.Configurations.All(c=>p.videos.PresentedPts(c.StreamId)==c.TargetPts);
        static void Video(WorkspacePresenter p)
        {
            Need((string)p.Session.Recording["store_id"]==selectedStore,"Recording picker opened another source");
            if(stage==0){if(p.Loading||!p.Session.Scene.Representations.Any(e=>e.kind=="video"))return;Need(((JArray)p.Session.Recording["timelines"]).Any(t=>(string)t["name"]=="frame_index"),"Original frame_index timeline missing");var entity=p.Session.Scene.Representations.Single(e=>e.kind=="video");view=entity.view_id;foreach(var other in ((JArray)p.Session.Blueprint["views"]).OfType<JObject>())if((uint)other["view_id"]!=view)p.WorkspacePanels.SetViewVisible((uint)other["view_id"],false);Seek(p,Frames[0]);stage=1;return;}
            if(stage==1){if(!VideoReady(p)||++stable<8)return;VerifyVideo(p,Frames[index]);if(index==0){CaptureVideo(p,"original-lerobot-first.png");var entity=p.Session.Scene.Representations.Single(e=>e.kind=="video");var chrome=p.videos.PanelChrome(entity.Key);var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"Production video pointer missing");var ray=new Ray(chrome.transform.position-chrome.transform.forward*.4f,chrome.transform.forward);input.SubmitRay(ray,true,2);Need(p.videos.Captured,"Production video pointer did not capture");input.SubmitRay(ray,false,2);Need(!p.videos.Captured,"Production video pointer release stuck");pointerChecks+=2;}if(++index<Frames.Length){Seek(p,Frames[index]);return;}hiddenVideoKeys=p.Session.Scene.Representations.Where(e=>e.kind=="video").Select(e=>e.Key).ToArray();Need(hiddenVideoKeys.Length==1,"Expected one original video presentation before hide");hiddenMembership=p.MembershipRevision;p.WorkspacePanels.SetViewVisible(view,false);stage=2;return;}
            if(stage==2){if(p.WorkspacePanels.VisibleViews.Contains(view)||p.Session.SubscribedViews.Contains(view)||p.Session.Videos.Count!=0||hiddenVideoKeys.Any(key=>p.videos.PanelVisible(key))||p.MembershipRevision<=hiddenMembership)return;
                Need(p.videos.ResidentTextureBytes==0&&p.Session.Videos.InputSamples==0&&p.Session.Videos.InputBytes==0,"Hidden LeRobot decoder queues or GPU textures retained");Need(p.videos.VisibleCount<=hiddenVideoKeys.Length,"Hidden retained panel-object pool exceeds the original source presentations");
                // Final-view unsubscribe intentionally retains last scene metadata and sends cursor facts only.
                // Membership ACK + actual native queues/presentation disposal are the hidden lifecycle barrier.
                Need(!p.Session.Scene.Representations.Any(e=>e.kind=="video"&&e.view_id==view&&p.Session.SubscribedViews.Contains(e.view_id)),"Hidden video remained an actively subscribed entity");retainedHiddenMetadata=p.Session.Scene.Representations.Count(e=>e.kind=="video"&&e.view_id==view);revision=p.Session.SceneRevision;hiddenMembership=p.MembershipRevision;p.WorkspacePanels.SetViewVisible(view,true);stage=3;stable=0;return;}
            if(stage==3){if(p.Session.SceneRevision<=revision||p.MembershipRevision<=hiddenMembership||!SettledWorkspace(p)||!p.Session.Scene.Representations.Where(e=>e.kind=="video").All(e=>SettledPanel(p.videos.PanelChrome(e.Key)))||p.Loading||p.Session.Videos.Count!=1||p.Session.Videos.Configurations.Any(c=>p.videos.PresentedPts(c.StreamId)!=c.TargetPts)||++stable<8)return;VerifyVideo(p,0);CaptureVideo(p,"original-lerobot-restored.png");Finish(true,null);}
        }
        static void VerifyVideo(WorkspacePresenter p,int frame)
        {
            var expected=reference["videos"][Version];var expectedFrame=expected["frames"][frame.ToString(CultureInfo.InvariantCulture)];var config=p.Session.Videos.Configurations.Single();var timebase=((string)expected["time_base"]).Split('/');var originalPts=long.Parse((string)expectedFrame["pts"],CultureInfo.InvariantCulture);
            var y=p.videos.PresentedY(config.StreamId);var uv=p.videos.PresentedUV(config.StreamId);string decodedHash=null;
            if(y!=null&&uv!=null)using(var hash=SHA256.Create()){var luma=y.GetRawTextureData<byte>().ToArray();var chroma=uv.GetRawTextureData<byte>().ToArray();hash.TransformBlock(luma,0,luma.Length,luma,0);hash.TransformFinalBlock(chroma,0,chroma.Length);decodedHash=BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();}
            bool sequence=Version=="v30_apple_storage";
            File.WriteAllText(Path.Combine(Output,"video-native-check-"+videoChecks+".json"),JsonConvert.SerializeObject(new{version=Version,source_frame=frame,source_kind=sequence?"pinned upstream retimed frame_index sequence":"original MP4 native timescale",actual_target_pts=config.TargetPts.ToString(CultureInfo.InvariantCulture),actual_timescale=config.Timescale.ToString(CultureInfo.InvariantCulture),actual_pts_origin=config.PtsOrigin.ToString(CultureInfo.InvariantCulture),original_container_pts=originalPts.ToString(CultureInfo.InvariantCulture),original_container_time_base=(string)expected["time_base"],expected_sequence_pts=(string)expectedFrame["sequence_pts"],expected_nv12_sha256=(string)expectedFrame["nv12_sha256"],original_container_nv12_sha256=(string)expectedFrame["original_container_nv12_sha256"],decoded_nv12_sha256=decodedHash,decoded_reference_stage=(string)expected["decoded_reference_stage"]??"unchanged original container decode",config.Width,config.Height},Formatting.Indented));
            Need(config.Width==(int)expected["width"]&&config.Height==(int)expected["height"],"Original source resolution changed");
            if(sequence)
            {
                Need((string)expected["source_clock_kind"]=="sequence"&&(ulong?)expected["source_timescale"]==0&&expectedFrame["sequence_pts"]!=null,"Independent original sequence-clock reference missing");
                var sourceFrame=long.Parse((string)expectedFrame["sequence_pts"],CultureInfo.InvariantCulture);Need(config.Timescale==0&&config.TargetPts==sourceFrame,"Pinned upstream frame_index PTS differs from exact original Parquet/FFprobe retiming reference: "+config.TargetPts+" / "+sourceFrame+" timescale="+config.Timescale);
            }
            else Need(config.Timescale>0&&(decimal)config.TargetPts*long.Parse(timebase[1],CultureInfo.InvariantCulture)==(decimal)originalPts*long.Parse(timebase[0],CultureInfo.InvariantCulture)*config.Timescale,"Native MP4 PTS rational time differs from independent FFprobe reference");
            Need(p.Session.Videos.InputSamples<=32&&p.Session.Videos.InputBytes<=8*1024*1024,"Video input credits exceeded");Need(p.videos.ResidentTextureBytes<=(long)config.Width*config.Height*3/2,"Video texture residency exceeded one source");Need(y!=null&&uv!=null,"Original decoder GPU planes absent");
            Need(decodedHash==(string)expectedFrame["nv12_sha256"],"Native decoded NV12 differs from exact independent source-stage FFmpeg reference: "+decodedHash+" / "+expectedFrame["nv12_sha256"]);
            Need(p.Session.Scene.Representations.Where(e=>e.kind=="video").All(e=>p.videos.PanelVisible(e.Key)),"Source video panel hidden");videoChecks++;
        }
        static void CaptureVideo(WorkspacePresenter p,string name){var entity=p.Session.Scene.Representations.Single(e=>e.kind=="video");var chrome=p.videos.PanelChrome(entity.Key);Need(chrome!=null,"Production video chrome missing");CaptureCanvas(chrome.transform,640,480,Path.Combine(Output,name),image=>{int count=0;for(int y=100;y<380;y+=9)for(int x=100;x<540;x+=9){var a=image.GetPixel(x,y);if(Mathf.Max(a.r,a.g,a.b)-Mathf.Min(a.r,a.g,a.b)>.04f||Mathf.Max(a.r,a.g,a.b)>.2f)count++;}Need(count>40,"Original video has no visible production GPU pixels");gpuChecks+=count;});}
        static object TextMaterial(TMPro.TMP_Text text)
        {
            var material=text.fontSharedMaterial;var values=new Dictionary<string,object>();
            if(material!=null){foreach(var key in new[]{"_FaceDilate","_OutlineWidth","_GradientScale","_ScaleRatioA","_WeightNormal","_WeightBold","_Sharpness"})if(material.HasProperty(key))values[key]=material.GetFloat(key);if(material.HasProperty("_FaceColor")){var face=material.GetColor("_FaceColor");values["_FaceColor"]=new[]{face.r,face.g,face.b,face.a};}}
            var color=text.color;var tint=text.canvasRenderer.GetColor();return new{font=text.font?.name,font_size=text.fontSize,material=material?.name,shader=material?.shader?.name,properties=values,text_color=new[]{color.r,color.g,color.b,color.a},canvas_tint=new[]{tint.r,tint.g,tint.b,tint.a},canvas_alpha=text.canvasRenderer.GetAlpha(),inherited_alpha=text.canvasRenderer.GetInheritedAlpha(),culled=text.canvasRenderer.cull,ancestors=text.GetComponentsInParent<CanvasGroup>(true).Select(g=>new{name=g.name,g.alpha,g.ignoreParentGroups}).ToArray()};
        }
        static int CaptureTable(TablePanelRenderer panel,string name)
        {
            int reads=0;CaptureCanvas(panel.transform,720,500,Path.Combine(Output,name),image=>
            {
                var cells=new List<object>();var failures=new List<string>();
                for(int r=0;r<panel.Page.Rows.Length;r++)for(int c=0;c<panel.Page.Columns.Length;c++)
                {
                    if(panel.Page.Columns[c].EntityPath==null||panel.Page.Rows[r].Cells[c].Null)continue;
                    var text=panel.CellGraphic(r,c);bool vertices=text.textInfo.meshInfo.Any(m=>m.vertexCount>0);var corners=new Vector3[4];text.rectTransform.GetWorldCorners(corners);var a=captureCamera.WorldToScreenPoint(corners[0]);var b=captureCamera.WorldToScreenPoint(corners[2]);
                    int x0=Mathf.Max(0,(int)Mathf.Min(a.x,b.x)+1),x1=Mathf.Min(image.width,(int)Mathf.Max(a.x,b.x)-1),y0=Mathf.Max(0,(int)Mathf.Min(a.y,b.y)+1),y1=Mathf.Min(image.height,(int)Mathf.Max(a.y,b.y)-1),pixels=0,ink=0;var maximum=new float[3];
                    for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++){var color=image.GetPixel(x,y);maximum[0]=Mathf.Max(maximum[0],color.r);maximum[1]=Mathf.Max(maximum[1],color.g);maximum[2]=Mathf.Max(maximum[2],color.b);if(color.r>.45f&&color.g>.45f&&color.b>.45f)pixels++;if(Mathf.Max(color.r,color.g,color.b)>.02f)ink++;}
                    var glyphs=new List<object>();for(int i=0;i<Mathf.Min(8,text.textInfo.characterCount);i++){var glyph=text.textInfo.characterInfo[i];var lo=captureCamera.WorldToScreenPoint(text.transform.TransformPoint(glyph.bottomLeft));var hi=captureCamera.WorldToScreenPoint(text.transform.TransformPoint(glyph.topRight));glyphs.Add(new{character=((int)glyph.character).ToString("x",CultureInfo.InvariantCulture),glyph.isVisible,screen_bounds=new[]{lo.x,lo.y,hi.x,hi.y}});}
                    cells.Add(new{row=r,column=c,path=panel.Page.Columns[c].EntityPath,component=panel.Page.Columns[c].Component,text=text.text,pixels_above_original_white_threshold=pixels,ink_pixels_above_point02=ink,max_rgb=maximum,screen_rect=new[]{x0,y0,x1,y1},has_vertices=vertices,material=TextMaterial(text),glyphs});
                    if(!vertices||pixels<2)failures.Add("row="+r+" column="+c+" source="+panel.Page.Columns[c].EntityPath+" white_pixels="+pixels+" max_rgb="+string.Join(",",maximum.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)))+" rect="+x0+","+y0+","+x1+","+y1);reads++;
                }
                File.WriteAllText(Path.Combine(Output,Path.GetFileNameWithoutExtension(name)+".cells.json"),JsonConvert.SerializeObject(new{image_width=image.width,image_height=image.height,logical_width=720,logical_height=500,capture_scale=2,world_framing_unchanged=true,active_color_space=QualitySettings.activeColorSpace.ToString(),render_texture_srgb=captureCamera.targetTexture.sRGB,camera_orthographic_size=captureCamera.orthographicSize,camera_aspect=captureCamera.aspect,panel_alpha=panel.GetComponent<CanvasGroup>().alpha,panel_motion_opacity=panel.GetComponent<MotionSystem>().Opacity,panel_motion_at_rest=panel.GetComponent<MotionSystem>().PoseAtRest,existing_linear_white_threshold=.45,required_white_pixels=2,cells,failures},Formatting.Indented));
                Need(failures.Count==0,"Original cell has no visible production glyph pixels: "+string.Join("; ",failures.Take(4)));Need(reads>0,"No source cells reached GPU");
            });return reads;
        }
        static Camera captureCamera;
        static void CaptureCanvas(Transform panel,int width,int height,string path,Action<Texture2D> verify)
        {
            var root=new GameObject("Source import GPU camera");var camera=root.AddComponent<Camera>();captureCamera=camera;camera.transform.SetPositionAndRotation(panel.position-panel.forward*.7f,panel.rotation);camera.orthographic=true;camera.orthographicSize=height*.5f*panel.lossyScale.y*1.02f;camera.aspect=(float)width/height;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var t in layers.Keys)t.gameObject.layer=29;camera.cullingMask=1<<29;int pixelWidth=width*(Kind=="parquet"?2:1),pixelHeight=height*(Kind=="parquet"?2:1);var target=new RenderTexture(pixelWidth,pixelHeight,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D image=null;
            try{Canvas.ForceUpdateCanvases();foreach(var text in panel.GetComponentsInChildren<TMPro.TMP_Text>())text.ForceMeshUpdate();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;image=new Texture2D(pixelWidth,pixelHeight,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,pixelWidth,pixelHeight),0,0);image.Apply();}finally{RenderTexture.active=previous;}File.WriteAllBytes(path,image.EncodeToPNG());verify(image);}finally{captureCamera=null;if(image!=null)UnityEngine.Object.DestroyImmediate(image);foreach(var item in layers)if(item.Key!=null)item.Key.gameObject.layer=item.Value;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);}
        }
        static void Finish(bool passed,Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result=passed?"passed":"failed",kind=Kind,version=Version,stage,index,error=error?.ToString(),selected_source_store=selectedStore,source_provenance_sha256=(string)reference?["provenance_sha256"],source_parquet_sha256=(string)reference?["parquet"]?["sha256"],source_video_sha256=(string)reference?["videos"]?[Version]?["sha256"],authentic_robot_source=reference!=null&&(bool?)reference["authentic_robot_source"]==true,upstream_video_transcodes=reference!=null&&(bool?)reference["upstream_video_transcodes"]==true,unmodified_camera_bitstream=false,exact_scalar_values=scalarChecks,source_rowids_repeated=passed&&Kind=="parquet"&&rowIds.Count>0,production_gpu_checks=gpuChecks,production_pointer_checks=pointerChecks,independent_native_video_frames=videoChecks,bounded_table_cells=Kind=="parquet"?(int?)60:null,reverse_repeated_seek=passed,production_hide_reopen=passed,hidden_native_queues_and_gpu_resources_empty=passed&&Kind=="lerobot",retained_last_scene_video_metadata_after_hide=retainedHiddenMetadata,actual_video_canvases_hidden_after_fade=passed&&Kind=="lerobot",hardware_verified=false},Formatting.Indented));if(error!=null)Debug.LogException(error);else Debug.Log("RERUN_XR_SOURCE_IMPORT_"+Kind.ToUpperInvariant()+"_PASS");EditorApplication.Exit(passed?0:1);}
    }
}
