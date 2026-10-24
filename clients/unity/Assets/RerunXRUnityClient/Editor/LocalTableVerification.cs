using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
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
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production table UI in either prepared-local or Rust-host mode. Semantic source
    /// equality is checked separately by the native/portable reference matrix.</summary>
    [InitializeOnLoad]
    public static class LocalTableVerification
    {
        const string Active="rerunxr.local.tables.verify",Deadline="rerunxr.local.tables.deadline";
        static int stage,stable,pixelReads;
        static double diagnosticAt;
        static Task request;
        static uint view;
        static ulong waiting,requestBeforeHide,autoRequestBeforeSeek;
        static long cursor,scene,presented;
        static long? firstTime;
        static long rangeStart,rangeEnd;
        static bool initialFill;
        static TablePage retained;
        static string timeline,filterPath,filterComponent;
        static bool Host=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_SWITCH")=="1";
        static string Control=>Environment.GetEnvironmentVariable("RERUN_XR_TEST_CONTROL_DIR");
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"local-tables");
        static LocalTableVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.endpoint="ws://127.0.0.1:1/ws";p.token="";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture));
            EditorApplication.isPlaying=true;
        }
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Prepared table UI: "+why);}
        static async Task ConfigureHost(WorkspacePresenter p)
        {
            await p.Session.SetViewsAsync(p.Session.Layout.Views.Keys,CancellationToken.None);
            await p.Session.SetPlayingAsync(false,CancellationToken.None);
            if(p.ConnectionWizard!=null)p.ConnectionWizard.gameObject.SetActive(false);
        }
        static void Await(TablePanelRenderer panel){waiting=panel.PendingRequest;stable=0;}
        static bool Ready(TablePanelRenderer panel)=>panel!=null&&!panel.Pending&&panel.Page!=null&&panel.Page.RequestId>=waiting&&panel.Interactive&&panel.GetComponent<CanvasGroup>().alpha>.99f;
        static void Unchanged(WorkspacePresenter p)
        {
            Need(p.Session.Timeline.Current.t==cursor,"table controls moved the playback cursor");
            if(!Host)Need(p.Session.SceneRevision==scene&&p.Session.PresentedRevision==presented,"local table query replaced geometry revisions");
        }
        static void Pointer(TablePanelRenderer panel,Vector2 position,bool captureProof=false)
        {
            var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>();Need(input!=null,"production pointer router missing");
            var ray=new Ray(panel.transform.TransformPoint(new Vector3(position.x,position.y,-100)),panel.transform.forward);
            input.SubmitRay(ray,false,2);input.SubmitRay(ray,true,2);
            Need(input.LastTargetKind==14&&panel.Captured,"table did not capture production pointer route14");
            if(captureProof){input.SubmitRay(new Ray(ray.origin+panel.transform.right*3,ray.direction),true,2);Need(panel.Captured,"held table pointer escaped its capture");}
            input.SubmitRay(ray,false,2);Need(!panel.Captured,"table pointer remained captured after release");
        }
        static void Button(TablePanelRenderer panel,int index,bool captureProof=false)=>Pointer(panel,TablePanelRenderer.FooterButtonRect(index).center,captureProof);
        static void Wheel(TablePanelRenderer panel,float delta)
        {
            var previous=Mouse.current;var mouse=InputSystem.AddDevice<Mouse>("Table wheel verification");
            try
            {
                mouse.MakeCurrent();
                InputState.Change(mouse.scroll,new Vector2(0,delta));
                var ray=new Ray(panel.transform.TransformPoint(new Vector3(0,0,-100)),panel.transform.forward);
                panel.Pointer(ray,false,false);
                ulong before=panel.PendingRequest;
                typeof(TablePanelRenderer).GetMethod("Update",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(panel,null);
                Need(panel.PendingRequest>before,"Input System wheel did not dispatch a table page");
            }
            finally
            {
                InputState.Change(mouse.scroll,Vector2.zero);panel.Release();InputSystem.RemoveDevice(mouse);
                if(previous!=null&&previous.added)previous.MakeCurrent();
            }
        }

        static TMP_InputField Input(TablePanelRenderer panel,string name)=>panel.GetComponentsInChildren<TMP_InputField>(true).Single(f=>f.name=="Table "+name);
        static void Range(TablePanelRenderer panel,long? start,long? end)
        {
            var first=Input(panel,"Start");var last=Input(panel,"End");
            first.SetTextWithoutNotify(start?.ToString(CultureInfo.InvariantCulture)??"");
            last.SetTextWithoutNotify(end?.ToString(CultureInfo.InvariantCulture)??"");
            last.onEndEdit.Invoke(last.text);
        }
        static void VerifyGraphics(TablePanelRenderer panel)
        {
            Need(panel.PoolCount==60&&panel.VisibleRows<=12,"table cell pool exceeded admission");
            Need(panel.Page.Columns.Length<=5&&panel.Page.Rows.All(r=>r.Cells.Length==panel.Page.Columns.Length),"table schema/cell mismatch");
            for(int row=0;row<panel.Page.Rows.Length;row++)for(int col=0;col<panel.Page.Columns.Length;col++)
            {
                var cell=panel.Page.Rows[row].Cells[col];var text=panel.CellGraphic(row,col);
                Need(!text.richText,"recorded table text enabled TMP markup");
                Need(text.text==(cell.Null?"—":cell.Text+(cell.Truncated?"…":"")),"production TMP text differs from typed table page");
                if(cell.DerivedClear)Need(cell.SourceTime==null&&cell.SourceRowId==null,"derived clear invented source provenance");
                if(panel.Page.Columns[col].EntityIndex==null)Need(cell.SourceTime==null&&cell.SourceRowId==null,"clock cell invented component provenance");
            }
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline at stage "+stage);
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(EditorApplication.timeSinceStartup>=diagnosticAt)
                {
                    diagnosticAt=EditorApplication.timeSinceStartup+1;
                    File.WriteAllText(Path.Combine(Output,"progress.json"),JsonConvert.SerializeObject(new{stage,p.Ready,p.Loading,p.Status,p.PresentationError,request=request?.Status.ToString(),panels=p.TablePanels.Select(t=>new{t.ViewId,t.Pending,t.PendingRequest,page=t.Page?.RequestId,t.LastError,t.QueryTimeline,rows=t.Page?.Rows.Length,columns=t.Page?.ColumnCount,offset=t.Page?.ColumnOffset,t.Interactive})},Formatting.Indented));
                }
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(p.ConnectionFailure!=null)throw new InvalidOperationException("Table host connection failed",p.ConnectionFailure);
                if(stage==0&&Host){File.WriteAllText(Path.Combine(Control,"host-start.request"),"");stage=100;return;}
                if(stage==100){if(!File.Exists(Path.Combine(Control,"host-ready")))return;p.endpoint=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_URL");p.token=Environment.GetEnvironmentVariable("RERUN_XR_TEST_HOST_TOKEN");p.Connect();stage=101;return;}
                if(stage==101){if(!p.Ready||p.Session?.Layout==null)return;request=ConfigureHost(p);stage=1;return;}
                if(stage==0){request=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!p.Ready||p.Loading)return;
                if(stage==1)
                {
                    foreach(var existing in p.TablePanels)Need(string.IsNullOrEmpty(existing.LastError),existing.LastError??"");
                    var candidate=p.TablePanels.FirstOrDefault(t=>t.Page!=null&&t.Page.ColumnCount>5&&t.Page.HasAfter&&t.Page.Rows.Length>1&&!t.Pending&&t.Interactive&&t.GetComponent<CanvasGroup>().alpha>.99f);
                    if(candidate==null||++stable<6)return;
                    view=candidate.ViewId;cursor=p.Session.Timeline.Current.t;scene=p.Session.SceneRevision;presented=p.Session.PresentedRevision;
                    firstTime=candidate.Page.Rows.First().Time;timeline=candidate.QueryTimeline;initialFill=(bool)candidate.Page.Query["latest_at"];
                    VerifyGraphics(candidate);pixelReads+=Gpu(candidate,Path.Combine(Output,"initial-table.png"));retained=candidate.Page;
                    Button(candidate,1,true);Need(ReferenceEquals(candidate.Page,retained),"pending page erased the coherent front");Await(candidate);stage=2;return;
                }
                if(stage==12)
                {
                    if(p.TablePanels.Any(t=>t.ViewId==view))return;
                    p.WorkspacePanels.SetViewVisible(view,true);stage=13;stable=0;return;
                }
                var panel=p.TablePanels.SingleOrDefault(t=>t.ViewId==view);
                if(stage==11)
                {
                    if(panel==null||panel.Pending||string.IsNullOrEmpty(panel.LastError))return;
                    Need(ReferenceEquals(panel.Page,retained),"failed query replaced the valid page");
                    Need(panel.QueryTimeline==timeline,"failed timeline query did not roll back controls");
                    Unchanged(p);requestBeforeHide=panel.PendingRequest;
                    Need(p.WorkspacePanels!=null,"production source visibility controls missing");
                    p.WorkspacePanels.SetViewVisible(view,false);stage=12;stable=0;return;
                }
                if(!Ready(panel)||++stable<4)return;
                if(stage>=2&&stage<=10)Unchanged(p);
                VerifyGraphics(panel);
                if(stage==2)
                {
                    Need(panel.Page.Rows.Length>0&&panel.Page.Rows[0].Time>firstTime,"next pointer did not advance the source keyset");
                    Need(!panel.Apply(retained),"stale table page replaced the latest request");Button(panel,0);Await(panel);stage=3;return;
                }
                if(stage==3){Need(panel.Page.Rows.FirstOrDefault()?.Time==firstTime,"reverse keyset failed to restore first page");Wheel(panel,-120);Await(panel);stage=30;return;}
                if(stage==30){Unchanged(p);Need(panel.Page.Rows.FirstOrDefault()?.Time>firstTime,"Input System wheel did not advance the source keyset");Wheel(panel,120);Await(panel);stage=31;return;}
                if(stage==31){Unchanged(p);Need(panel.Page.Rows.FirstOrDefault()?.Time==firstTime,"Input System wheel did not restore the source keyset");Button(panel,3);Await(panel);stage=4;return;}
                if(stage==4){Need(panel.Page.ColumnOffset>0,"horizontal pointer did not change the column window");Button(panel,2);Await(panel);stage=5;return;}
                if(stage==5){Need(panel.Page.ColumnOffset==0,"reverse horizontal pointer did not restore the first column window");Button(panel,4);Await(panel);stage=6;return;}
                if(stage==6)
                {
                    Need((bool)panel.Page.Query["latest_at"]!=initialFill,"latest-at pointer did not query the opposite fill mode");
                    Need(panel.Page.Rows.Length>1&&panel.Page.Rows.All(r=>r.Time.HasValue),"temporal table has no range test rows");
                    rangeStart=panel.Page.Rows.First().Time.Value;rangeEnd=panel.Page.Rows.Last().Time.Value;
                    Range(panel,rangeStart,rangeEnd);Await(panel);stage=7;return;
                }
                if(stage==7)
                {
                    Need(JToken.DeepEquals(panel.Page.Query["range"],new JArray(rangeStart,rangeEnd)),"production range inputs did not commit exact clocks");
                    var column=Array.FindIndex(panel.Page.Columns,c=>c.EntityIndex.HasValue&&!c.Static&&panel.Page.Rows.Any(r=>!r.Cells[Array.IndexOf(panel.Page.Columns,c)].Null));
                    Need(column>=0,"source component unavailable for not-null selection");
                    filterPath=panel.Page.Columns[column].EntityPath;filterComponent=panel.Page.Columns[column].Component;
                    Pointer(panel,new Vector2(-344+98+118*column+40,162));Button(panel,6);Await(panel);stage=8;return;
                }
                if(stage==8)
                {
                    Need((string)panel.Page.Query["not_null"]?["entity_path"]==filterPath&&(string)panel.Page.Query["not_null"]?["component"]==filterComponent,"not-null pointer did not use the selected real source column");
                    pixelReads+=Gpu(panel,Path.Combine(Output,"filtered-table.png"));Button(panel,6);Await(panel);stage=9;return;
                }
                if(stage==9){Need(panel.Page.Query["not_null"].Type==JTokenType.Null,"not-null pointer did not clear the filter");Range(panel,null,null);Await(panel);stage=10;return;}
                if(stage==10)
                {
                    Need(panel.Page.Query["range"].Type==JTokenType.Null,"range controls did not return to the full prepared interval");
                    retained=panel.Page;var input=Input(panel,"Timeline");input.SetTextWithoutNotify("@missing_table_timeline");input.onEndEdit.Invoke(input.text);stage=11;stable=0;return;
                }
                if(stage==13)
                {
                    Need(panel.PendingRequest>requestBeforeHide,"reopened table reused an obsolete request ID");
                    Need(panel.Page.Rows.Length>0,"hidden/reopened table did not restore its rows");
                    Need(panel.QueryTimeline==p.Session.Timeline.Current.timeline,"auto-scroll fixture must use the viewer timeline");
                    if((bool)panel.Page.Query["auto_scroll"]!=true)Button(panel,5);
                    Await(panel);stage=14;return;
                }
                if(stage==14)
                {
                    Need((bool)panel.Page.Query["auto_scroll"],"auto-scroll pointer did not enable following");
                    autoRequestBeforeSeek=panel.PendingRequest;
                    request=p.Session.SeekAsync(p.Session.ActiveTimeline.name,p.Session.ActiveTimeline.Bounds.End,CancellationToken.None,false);
                    stage=15;stable=0;return;
                }
                if(stage==15)
                {
                    if(panel.Page.RequestId<=autoRequestBeforeSeek||panel.Page.HasAfter||panel.Page.Rows.Length==0)return;
                    Need(panel.Page.Rows.Last().Time<=p.Session.Timeline.Current.t,"auto-scroll crossed the exact viewer cursor");
                    VerifyGraphics(panel);
                    if(!Host)
                    {
                        var transport=typeof(RerunXRSession).GetField("hostTransport",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p.Session);
                        Need(p.Session.Hello==null&&transport.GetType().GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(transport)==null,"offline table queries constructed a WebSocket");
                    }
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,mode=Host?"host":"local",source="SDK/native-reference dataframe corpus",package_identity=p.LocalPackageIdentity,production_pointer_route14=true,input_system_wheel=true,retained_front=true,keyset_reverse=true,horizontal_windows=true,fill_toggle=true,production_range_input=true,source_not_null=true,stale_page_rejected=true,failed_controls_rollback=true,hidden_reopen=true,actual_gpu_cell_reads=pixelReads,recycled_cells=60,query_cursor_unchanged=true,paused_cursor_auto_scroll=true,offline_no_socket=!Host,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_LOCAL_TABLE_PASS");EditorApplication.Exit(0);
                }
            }
            catch(Exception error)
            {
                Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));
                SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
        static int Gpu(TablePanelRenderer panel,string path)
        {
            var root=new GameObject("Offline table pixel proof camera");var camera=root.AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(panel.transform.position-panel.transform.forward*.7f,panel.transform.rotation);
            camera.orthographic=true;camera.orthographicSize=310*panel.transform.lossyScale.y*1.02f;camera.aspect=720f/620;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var t in layers.Keys)t.gameObject.layer=29;camera.cullingMask=1<<29;
            var target=new RenderTexture(720,620,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D image=null;
            try
            {
                Canvas.ForceUpdateCanvases();foreach(var text in panel.GetComponentsInChildren<TMP_Text>())text.ForceMeshUpdate();camera.Render();
                var previous=RenderTexture.active;RenderTexture.active=target;image=new Texture2D(720,620,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,720,620),0,0);image.Apply();RenderTexture.active=previous;
                File.WriteAllBytes(path,image.EncodeToPNG());int reads=0;
                for(int row=0;row<panel.Page.Rows.Length;row++)for(int col=0;col<panel.Page.Columns.Length;col++)
                {
                    if(panel.Page.Columns[col].EntityPath==null||panel.Page.Rows[row].Cells[col].Null||panel.Page.Rows[row].Cells[col].Text.Length==0)continue;
                    var text=panel.CellGraphic(row,col);Need(text.textInfo.characterCount>0&&text.textInfo.meshInfo.Any(m=>m.vertexCount>0),"source cell has no TMP glyph geometry");
                    var corners=new Vector3[4];text.rectTransform.GetWorldCorners(corners);var a=camera.WorldToScreenPoint(corners[0]);var b=camera.WorldToScreenPoint(corners[2]);int pixels=0;
                    for(int y=Mathf.Max(0,(int)Mathf.Min(a.y,b.y)+1);y<Mathf.Min(620,(int)Mathf.Max(a.y,b.y)-1);y++)for(int x=Mathf.Max(0,(int)Mathf.Min(a.x,b.x)+1);x<Mathf.Min(720,(int)Mathf.Max(a.x,b.x)-1);x++){var color=image.GetPixel(x,y);if(color.r>.45f&&color.g>.45f&&color.b>.45f)pixels++;}
                    Need(pixels>=2,"source cell ("+row+","+col+") has no visible GPU glyph pixels; alpha="+panel.GetComponent<CanvasGroup>().alpha.ToString(CultureInfo.InvariantCulture));reads++;
                }
                Need(reads>0,"no source glyphs reached the GPU");return reads;
            }
            finally
            {
                if(image!=null)UnityEngine.Object.DestroyImmediate(image);foreach(var item in layers)if(item.Key!=null)item.Key.gameObject.layer=item.Value;
                camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
