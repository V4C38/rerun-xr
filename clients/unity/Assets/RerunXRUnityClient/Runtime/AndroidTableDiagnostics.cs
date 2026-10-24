using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in, bounded table observations for real development-player UI acceptance.</summary>
    public sealed class AndroidTableDiagnostics : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        WorkspacePresenter presenter;
        float next;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_diagnostics",false))return;
            var owner=FindFirstObjectByType<WorkspacePresenter>();
            if(owner!=null)owner.gameObject.AddComponent<AndroidTableDiagnostics>();
        }
        void Start(){presenter=GetComponent<WorkspacePresenter>();}
        void LateUpdate()
        {
            if(Time.realtimeSinceStartup<next||presenter?.Session==null||presenter.view==null)return;
            next=Time.realtimeSinceStartup+1;
            try
            {
                var session=presenter.Session;
                var tables=new JArray();
                foreach(var panel in presenter.TablePanels.Take(8))
                {
                    var page=panel.Page;
                    var controls=new JObject();
                    for(int i=0;i<7;i++)
                    {
                        var point=presenter.view.WorldToScreenPoint(panel.transform.TransformPoint((Vector3)TablePanelRenderer.FooterButtonRect(i).center));
                        controls[new[]{"previous","next","columns_before","columns_after","latest_at","auto_scroll","not_null"}[i]]=new JArray(point.x,point.y,point.z);
                    }
                    var cells=new JArray();
                    if(page!=null)foreach(var row in page.Rows.Take(2))cells.Add(new JObject{
                        ["time"]=row.Time?.ToString(),["cells"]=new JArray(row.Cells.Take(5).Select(cell=>new JObject{
                            ["text"]=cell.Text,["null"]=cell.Null,["instances"]=cell.Instances,["source_time"]=cell.SourceTime?.ToString(),["source_row_id"]=cell.SourceRowId,["derived_clear"]=cell.DerivedClear})) });
                    var local=new JObject{["view_id"]=panel.ViewId,["pending"]=panel.Pending,["request"]=panel.PendingRequest,["page_request"]=page?.RequestId,
                        ["epoch"]=panel.Epoch,["query_timeline"]=panel.QueryTimeline,["interactive"]=panel.Interactive,["rows"]=page?.Rows.Length,
                        ["columns"]=page?.Columns.Length,["column_offset"]=page?.ColumnOffset,["column_count"]=page?.ColumnCount,
                        ["has_before"]=page?.HasBefore,["has_after"]=page?.HasAfter,["query"]=page?.Query?.DeepClone(),
                        ["error"]=!string.IsNullOrEmpty(panel.LastError),["controls"]=controls,["sample"]=cells};
                    var pointer=GetComponent<TimelinePointerInput>();
                    if(pointer!=null){var plane=new Plane(panel.transform.forward,panel.transform.position);if(plane.Raycast(pointer.LastRay,out var hit)){var point=panel.transform.InverseTransformPoint(pointer.LastRay.GetPoint(hit));local["ray_local"]=new JArray(point.x,point.y,point.z);}}
                    tables.Add(local);
                }
                var report=new JObject{["version"]=1,["frame"]=Time.frameCount,["realtime"]=Time.realtimeSinceStartup,["local"]=session.IsLocal,
                    ["ready"]=presenter.Ready,["loading"]=presenter.Loading,["scene_revision"]=session.SceneRevision,["presented_revision"]=session.PresentedRevision,
                    ["cursor"]=session.Timeline.Current.t.ToString(),["local_queries"]=session.IsLocal?session.LocalTableDiagnostics:null,["tables"]=tables};
                var wizard=presenter.ConnectionWizard;
                if(wizard!=null)
                {
                    var controls=new JObject();
                    foreach(string name in new[]{"return-recording","local-library","development-recording","preferences","cancel","back"})
                        if(wizard.TryControlRect(name,out var rect))controls[name]=new JArray(rect.center.x,rect.center.y);
                    report["wizard_points"]=controls;
                }
                File.WriteAllText(Path.Combine(Application.persistentDataPath,"table-state.json"),report.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch(Exception error){Debug.LogWarning("RERUN_XR_TABLE_DIAGNOSTICS "+error.GetType().Name);enabled=false;}
        }
#endif
    }
}
