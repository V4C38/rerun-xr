using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RerunXR.Client;
using RerunXR.Presentation;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class LocalTextVerification
    {
        const string Active="rerunxr.local.text.verify",Deadline="rerunxr.local.text.deadline";
        static double nextDiagnostic;static int stage,stable;static Task request;static long cursor,scene,presented;static string lastRow;static uint logView;static uint[] restoreViews;static ulong previousRequest;
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"local-text");
        static LocalTextVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            Directory.CreateDirectory(Output);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Local text verification: "+message);}
        static void Click(RecordedTextPanelRenderer panel,int control)
        {
            var ray=new Ray(panel.transform.TransformPoint(new Vector3(-258+172*control,-192,-500)),panel.transform.forward);
            panel.Pointer(ray,true,true);panel.Release();
        }
        static void Search(RecordedTextPanelRenderer panel,string search)
        {var field=panel.GetComponentInChildren<TMP_InputField>(true);Need(field!=null,"production log filter input missing");field.SetTextWithoutNotify(search);field.onEndEdit.Invoke(search);}
        static RecordedTextPanelRenderer Status(WorkspacePresenter p)=>p.TextPanels.FirstOrDefault(panel=>!panel.LogMode&&p.Session.Scene.Representations.Any(e=>e.view_id==panel.ViewId&&(string)e.Parameters["entity_path"]=="/documents/status"));
        static void Unchanged(WorkspacePresenter p)=>Need(p.Session.Timeline.Current.t==cursor&&p.Session.SceneRevision==scene&&p.Session.PresentedRevision==presented,"log navigation changed geometry/cursor revisions");
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline stage "+stage);
                if(!EditorApplication.isPlaying)return;var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(EditorApplication.timeSinceStartup>=nextDiagnostic)
                {
                    nextDiagnostic=EditorApplication.timeSinceStartup+1;
                    File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,request=request?.Status.ToString(),timeline=p.Session?.Timeline.Current.timeline,cursor=p.Session?.Timeline.Current.t,local_state=p.Session?.LocalReplayDiagnostics,panels=p.TextPanels.Select(panel=>new{panel.ViewId,panel.LogMode,panel.Interactive,panel.PendingRequest,panel.RequestInFlight,panel.RetryCanceledRequest,page_request=panel.Page?.RequestId,rows=panel.Page?.Rows.Length,panel.VisibleRows,panel.Severity,panel.Search,canvas=panel.GetComponent<Canvas>().enabled,alpha=panel.GetComponent<CanvasGroup>().alpha})},Formatting.Indented));
                }
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(stage==0){request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!p.Ready||p.Loading)return;
                if(stage==8)
                {
                    if(p.TextPanels.Any(panel=>panel.LogMode))return;
                    request=p.Session.SetViewsAsync(restoreViews,CancellationToken.None);stage=9;stable=0;return;
                }
                var logs=p.TextPanels.FirstOrDefault(panel=>panel.LogMode);
                if(logs?.Page==null||logs.Page.RequestId!=logs.PendingRequest||!logs.Interactive||++stable<6)return;
                if(stage==1&&p.Session.ActiveTimeline.IsNavigation)
                {
                    var document=p.TextPanels.FirstOrDefault(panel=>panel.SourceDocument=="# Static 中文 😀");
                    Need(document!=null&&document.VisibleRows>0,"static document was not rendered");
                    document.GraphicAt(0).ForceMeshUpdate();Need(document.GraphicAt(0).textInfo.characterCount>0,"static document TMP geometry is empty");
                    Need(logs.Page.Rows.Length==0&&p.Session.Timeline.Current.t==0&&!p.Session.LocalPlayingIntent,"static navigation invented timed log rows or playback");
                    var transport=typeof(RerunXRSession).GetField("hostTransport",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p.Session);
                    Need(p.Session.Hello==null&&transport.GetType().GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(transport)==null,"static text opened a host transport");
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"static-text.png"));
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,source="SDK-generated static text corpus",package_identity=p.LocalPackageIdentity,static_document_rendered=true,static_navigation_only=true,untimed_logs_preserved=true,offline_no_socket=true,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);EditorApplication.Exit(0);return;
                }
                if(stage==1)
                {
                    Need(logs.Page.Rows.Length>0&&logs.VisibleRows>0,"original log rows were not presented");cursor=p.Session.Timeline.Current.t;scene=p.Session.SceneRevision;presented=p.Session.PresentedRevision;logView=logs.ViewId;
                    for(int i=0;i<8&&logs.Severity!="ERROR";i++)Click(logs,2);Need(logs.Severity=="ERROR","pointer did not change severity");stage=2;stable=0;return;
                }
                if(stage==2)
                {
                    Unchanged(p);Need(logs.Page.Rows.Length>0&&logs.Page.Rows.All(r=>r.Level=="ERROR"),"local severity filter includes wrong source rows");
                    for(int i=0;i<8&&logs.Severity!="ALL";i++)Click(logs,2);Need(logs.Severity=="ALL","pointer did not reset severity");Search(logs,"SECOND REAL");stage=3;stable=0;return;
                }
                if(stage==3)
                {
                    Unchanged(p);Need(logs.Page.Rows.Length==8&&logs.Page.Rows.All(r=>r.Text.StartsWith("Second real",StringComparison.Ordinal)),"production filter input did not query complete log sources");
                    Search(logs,"");stage=4;stable=0;return;
                }
                if(stage==4)
                {
                    Unchanged(p);Need(logs.Page.HasAfter&&logs.Page.Rows.Length==128,"expected first bounded source page");
                    lastRow=logs.Page.Rows.Last().RowId;
                    for(int i=0;i<16&&logs.RowOffset+14<logs.Page.Rows.Length;i++)Click(logs,1);
                    Click(logs,1);stage=5;stable=0;return;
                }
                if(stage==5)
                {
                    Unchanged(p);Need(logs.Page.Rows.Length>0&&logs.Page.HasBefore&&string.CompareOrdinal(logs.Page.Rows[0].RowId,lastRow)>0,"production pointer did not request the next original keyset page");
                    logs.GraphicAt(0).ForceMeshUpdate();Need(logs.VisibleRows>0&&logs.GraphicAt(0).textInfo.characterCount>0,"log TMP geometry is empty");
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"queried-text.png"));
                    request=p.Session.SeekAsync("recording",cursor+100*10_000_003,CancellationToken.None,false);stage=6;stable=0;return;
                }
                if(stage==6)
                {
                    Need(Status(p)?.SourceDocument==null,"cleared document survived the original clear");
                    request=p.Session.SeekAsync("recording",cursor+10*10_000_003,CancellationToken.None,false);stage=7;stable=0;return;
                }
                if(stage==7)
                {
                    Need(Status(p)?.SourceDocument?.StartsWith("Running")==true,"reverse seek did not restore the original document");
                    var multilingual=p.TextPanels.First(panel=>panel.SourceDocument?.Contains("中文")==true);bool cjk=false,emoji=false;
                    for(int row=0;row<multilingual.VisibleRows;row++){var text=multilingual.GraphicAt(row);text.ForceMeshUpdate();foreach(var ch in text.textInfo.characterInfo.Take(text.textInfo.characterCount)){if(ch.textElement==null)continue;if(ch.textElement.unicode==0x4e2d)cjk=ch.fontAsset.name.Contains("Noto");if(ch.textElement.unicode==0x1f600)emoji=ch.fontAsset.name.Contains("Noto");}}
                    Need(cjk&&emoji,"multilingual documents did not use packaged fallback glyphs");
                    restoreViews=p.Session.SubscribedViews.ToArray();previousRequest=logs.PendingRequest;
                    request=p.Session.SetViewsAsync(restoreViews.Where(id=>id!=logView),CancellationToken.None);stage=8;stable=0;return;
                }
                if(stage==9)
                {
                    Need(logs.PendingRequest>previousRequest&&logs.Page.Rows.Length>0,"hidden/reopened log view restarted its request sequence or stayed empty");
                    var transport=typeof(RerunXRSession).GetField("hostTransport",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p.Session);
                    Need(p.Session.IsLocal&&p.Session.Hello==null&&transport.GetType().GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(transport)==null,"local text queries created a host transport");
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,source="SDK-generated rich panel corpus",package_identity=p.LocalPackageIdentity,pointer_severity=true,production_filter_input=true,keyset_paging=true,hidden_view_reopen=true,original_row_ids=true,geometry_cursor_unchanged_by_query=true,document_clear_reverse=true,cjk_emoji_fallback=true,offline_no_socket=true,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);EditorApplication.Exit(0);
                }
            }
            catch(Exception error){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"failure.txt"),error.ToString());SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
