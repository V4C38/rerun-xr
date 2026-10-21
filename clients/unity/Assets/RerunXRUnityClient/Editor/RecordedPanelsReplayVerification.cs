using System;
using System.Globalization;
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
namespace RerunXR.Spikes.Editor
{
    /// <summary>Ordinary source file -> protocol -> production panels. Synthetic
    /// regression evidence; authentic Go2 replay remains a separate acceptance.</summary>
    [InitializeOnLoad]public static class RecordedPanelsReplayVerification
    {
        const string Active="rerunxr.panels.active",Deadline="rerunxr.panels.deadline";
        static int stage,stable,pixelChecks;static long target,revision;static uint plotView;static Task request;static JObject reference;static RecordedTextPanelRenderer retainedDocument;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"panels");
        static string Reference=>Environment.GetEnvironmentVariable("RERUN_XR_PANEL_REFERENCE")??Path.Combine(Output,"source-reference.json");
        static RecordedPanelsReplayVerification(){EditorApplication.update+=Update;}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Recorded panels replay: "+message);}
        static string PathOf(SceneEntity entity)=>(string)entity.Parameters["entity_path"]??"";
        static void Load(){reference=JObject.Parse(File.ReadAllText(Reference));Need((bool)reference["synthetic"]&&(bool)reference["authentic_demo_evidence"]==false,"fixture provenance mislabeled");}
        public static void Run()
        {
            Load();using var sha=SHA256.Create();var hash=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes((string)reference["source"]))).Replace("-","").ToLowerInvariant();Need(hash==(string)reference["source_sha256"],"source differs from independent reference");
            Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();RerunXR.Presentation.Editor.RecordedPanelFontAssets.Ensure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;
        }
        static void Seek(WorkspacePresenter presenter,long time){target=time;revision=presenter.Session.SceneRevision;stable=0;request=presenter.Session.SendAsync(new{type="time_request",timeline="recording",t=time,mode="paused"},CancellationToken.None);}
        static bool Settled(WorkspacePresenter presenter)=>presenter.Session.SceneRevision>revision&&presenter.Session.Scene.MatchesCursor("recording",target)&&presenter.Session.Timeline.Current.t==target&&!presenter.Loading&&presenter.motion.Opacity>.999f&&presenter.motion.PoseAtRest&&++stable>=6;
        static RecordedTextPanelRenderer Status(WorkspacePresenter p)=>p.TextPanels.FirstOrDefault(panel=>!panel.LogMode&&p.Session.Scene.Representations.Any(entity=>entity.view_id==panel.ViewId&&PathOf(entity)=="/documents/status"));
        static double nextProgress;
        static void Click(RecordedTextPanelRenderer panel,float x,float y){var origin=panel.transform.TransformPoint(new Vector3(x,y,-100));var ray=new Ray(origin,panel.transform.forward);Need(panel.RaycastDistance(ray,out var distance),$"log control ray missed: interactive={panel.Interactive}, alpha={panel.GetComponent<CanvasGroup>().alpha}, scale={panel.transform.lossyScale}, distance={distance}");panel.Pointer(ray,true,true);panel.Pointer(ray,false,false);}
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout at stage"+stage);if(!EditorApplication.isPlaying)return;if(reference==null)Load();
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p!=null)Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(EditorApplication.timeSinceStartup>=nextProgress){nextProgress=EditorApplication.timeSinceStartup+10;var progressLog=p.TextPanels.FirstOrDefault(panel=>panel.LogMode);Debug.Log($"RECORDED_PANELS_PROGRESS stage={stage} loading={p.Loading} logPending={progressLog?.PendingRequest} logPage={progressLog?.Page?.RequestId} ready={p.Ready} status={p.Status}");}
                if(stage==0){
                    if(p.Loading)return;plotView=(uint)p.Session.Blueprint["views"].First(view=>(string)view["class"]=="TimeSeries")["view_id"];
                    request=p.Session.SendAsync(new{type="plot_window_request",view_id=plotView,start=(long)reference["window"][0],end=(long)reference["window"][1],pixels=640},CancellationToken.None);stage=1;return;
                }
                if(stage==1){Seek(p,(long)reference["document_running_time"]);stage=2;return;}
                if(stage==2){
                    var readyLog=p.TextPanels.FirstOrDefault(panel=>panel.LogMode);
                    if(!Settled(p)||readyLog?.Page==null||!readyLog.Interactive)return;
                    VerifySignals(p);Need(p.PlotPanels.Single(panel=>panel.ViewId==plotView).AllTracesPopulated,"source traces have no mesh vertices");
                    pixelChecks=RerunXR.Presentation.Editor.RecordedPanelRenderingVerification.Verify(Path.Combine(Output,"uncertainty-trace-gpu.png"));
                    var document=Status(p);Need(document!=null&&document.SourceDocument.StartsWith("Running",StringComparison.Ordinal),"source plain document not shown");retainedDocument=document;
                    var logs=p.TextPanels.Single(panel=>panel.LogMode);Need(logs.PoolCount==14&&logs.Page.Rows.Length>14,"log list is not recycled");
                    int before=logs.RowOffset;Click(logs,-100,-192);Need(logs.RowOffset>before&&logs.PoolCount==14,"log paging allocated or failed to scroll");
                    Click(logs,60,-192);Click(logs,60,-192);Need(logs.Severity=="ERROR","severity controls did not select ERROR");stage=3;return;
                }
                if(stage==3){
                    var logs=p.TextPanels.Single(panel=>panel.LogMode);if(logs.Page==null||logs.Page.RequestId!=logs.PendingRequest)return;
                    Need(logs.Page.Rows.Length==(int)reference["error_rows"]&&logs.Page.Rows.All(row=>row.Level=="ERROR"),"severity filter includes wrong original source rows");
                    VerifyFonts(p);Go2ReplayVerification.Capture(p,Path.Combine(Output,"source-panels.png"));long styleTime=(long)reference["base"]+65*(long)reference["step"];request=p.Session.SendAsync(new{type="plot_window_request",view_id=plotView,start=styleTime,end=styleTime+1,pixels=640},CancellationToken.None);stage=31;return;
                }
                if(stage==31){var plot=p.Session.Scene.Representations.FirstOrDefault(part=>part.kind=="series"&&part.view_id==plotView);long styleTime=(long)reference["base"]+65*(long)reference["step"];if(plot==null||(long)plot.Parameters["window"][0]!=styleTime||p.Loading)return;var styles=PlotChannelStyle.Read(plot.Parameters["channels"]);var line=styles.Single(style=>style.EntityPath=="/signals/lines"&&style.Column==0);Need(line.Interpolation==4&&line.Rgba.SequenceEqual(new byte[]{255,255,48,255}),"recorded dynamic style did not reach presentation metadata");Need(p.PlotPanels.Single(panel=>panel.ViewId==plotView).AllTracesPopulated,"dynamic style trace is empty");request=p.Session.SendAsync(new{type="plot_window_request",view_id=plotView,start=(long)reference["window"][0],end=(long)reference["window"][1],pixels=640},CancellationToken.None);stage=32;return;}
                if(stage==32){var plot=p.Session.Scene.Representations.FirstOrDefault(part=>part.kind=="series"&&part.view_id==plotView);if(plot==null||(long)plot.Parameters["window"][0]!=(long)reference["window"][0]||p.Loading)return;Seek(p,(long)reference["document_clear_time"]);stage=4;return;}
                if(stage==4){if(!Settled(p))return;Need(ReferenceEquals(retainedDocument,Status(p))&&retainedDocument.VisibleRows==0,"document clear retained rows or replaced bounded panel");Seek(p,(long)reference["document_running_time"]);stage=5;return;}
                if(stage==5){
                    if(!Settled(p))return;Need(ReferenceEquals(retainedDocument,Status(p))&&retainedDocument.SourceDocument.StartsWith("Running",StringComparison.Ordinal),"reverse seek did not restore original source document");VerifySignals(p);
                    var views=p.WorkspacePanels.VisibleViews.Where(view=>view!=plotView).ToArray();revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="subscribe_request",views},CancellationToken.None);stage=6;return;
                }
                if(stage==6){if(p.Session.SceneRevision<=revision||p.Loading)return;Need(p.Session.Scene.Representations.All(entity=>entity.view_id!=plotView),"hidden plot retained extracted scene resource");revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="subscribe_request",views=p.WorkspacePanels.VisibleViews.Concat(new[]{plotView}).Distinct().ToArray()},CancellationToken.None);stage=7;return;}
                if(stage==7){
                    if(p.Session.SceneRevision<=revision||p.Loading||!p.PlotPanels.Any(panel=>panel.ViewId==plotView))return;VerifySignals(p);
                    Need(p.TextPanels.All(panel=>panel.PoolCount==14)&&p.Session.Blobs.Bytes<=256L*1024*1024,"panel resources escaped bounds");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",synthetic=true,authentic_demo_evidence=false,source=(string)reference["source"],source_sha256=(string)reference["source_sha256"],source_signals=5,measurement_variance=true,dynamic_styles=true,source_pts_i64=true,log_severity=true,recycled_rows=true,markdown_plain_documents=true,document_clear_reverse=true,hidden_view_reopen=true,cjk_emoji_fallback=true,independent_gpu_pixel_checks=pixelChecks,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_RECORDED_PANELS_PASS source_wire_bands_styles_logs_markdown_fonts_seeks_visibility");EditorApplication.Exit(0);
                }
            }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),synthetic=true,authentic_demo_evidence=false,hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void VerifySignals(WorkspacePresenter p)
        {
            var entity=p.Session.Scene.Representations.Single(part=>part.kind=="series"&&part.view_id==plotView);var channels=PlotChannelStyle.Read(entity.Parameters["channels"]);var tile=new SeriesTile(p.Session.Blobs.Get(entity.blob_ids.Single()));
            foreach(var expected in reference["signals"]){var channel=channels.Single(c=>c.EntityPath==(string)expected["path"]&&c.Column==(uint)expected["column"]);var data=tile.Series.Single(s=>s.SeriesIndex==channel.SeriesIndex);Need(data.Times.Length==1&&data.Times[0]==(long)reference["window"][0],"source window/time changed");Need(Math.Abs(data.Values[0]-(float)expected["value"])<1e-5,"source scalar/measurement value changed");Need(channel.Unit==(string)expected["unit"],"source measurement unit changed");if(expected["band_low"]!=null){Need(Math.Abs(data.BandLow[0]-(float)expected["band_low"])<1e-5&&Math.Abs(data.BandHigh[0]-(float)expected["band_high"])<1e-5,"variance was not converted to source ±sigma after aggregation");}}
        }
        static void VerifyFonts(WorkspacePresenter p)
        {
            var document=p.TextPanels.First(panel=>panel.SourceDocument?.Contains("中文")==true);bool cjk=false,emoji=false;
            for(int row=0;row<document.VisibleRows;row++){var text=document.GraphicAt(row);text.ForceMeshUpdate();foreach(var ch in text.textInfo.characterInfo.Take(text.textInfo.characterCount)){if(ch.textElement==null)continue;if(ch.textElement.unicode==0x4e2d)cjk=ch.fontAsset.name.Contains("Noto");if(ch.textElement.unicode==0x1f600)emoji=ch.fontAsset.name.Contains("Noto");}}
            Need(cjk&&emoji,"source multilingual text did not use packaged fallback glyphs");
        }
    }
}
