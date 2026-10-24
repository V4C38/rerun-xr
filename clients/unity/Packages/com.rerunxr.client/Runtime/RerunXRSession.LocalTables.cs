#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        sealed class LocalTableRequest
        {
            internal ulong Id;
            internal long Navigation;
            internal string Timeline="",Epoch="";
            internal long Cursor;
            internal uint Owner;
            internal JObject Seed=null!,Window=null!;
            internal JObject? Controls;
            internal CancellationTokenSource Cancellation=null!;
            internal readonly TaskCompletionSource<bool> Completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        sealed class LocalTableView
        {
            internal uint View;
            internal long Source;
            internal string Epoch="";
            internal JObject? Controls;
            internal LocalTableRequest? Active,Pending;
            internal Task? Pump;
            internal bool Running;
        }
        readonly object localTableGate=new object();
        readonly Dictionary<uint,LocalTableView> localTableViews=new Dictionary<uint,LocalTableView>();
        Task<LocalTableQueryProvider>? localTableProvider;
        Task? localTableDrain;
        bool localTableStopping;
        long localTableSource=-1,localTableNavigation;

        /// <summary>Bounded query observations; source data and credentials are not included.</summary>
        public JObject LocalTableDiagnostics
        {
            get { lock(localTableGate)return new JObject { ["views"]=localTableViews.Count,
                ["active"]=localTableViews.Values.Count(v=>v.Active!=null),
                ["pending"]=localTableViews.Values.Count(v=>v.Pending!=null) }; }
        }

        bool PublishTablePage(TablePage page,Action? accepted=null)
        {
            if(!tableRequests.TryGetValue(page.ViewId,out var expected)||expected.Request!=page.RequestId||expected.Epoch!=page.Epoch||!SubscribedViews.Contains(page.ViewId))return false;
            var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==page.ViewId&&e.kind=="table");
            if(entity==null)return false;
            var descriptor=TablePanel.Read(entity.view_id,entity.entity_idx,entity.Parameters["table"]as JObject);
            if(descriptor.Epoch!=page.Epoch)return false;
            if(descriptor.NavigationOnly&&(page.Rows.Any(row=>row.Time.HasValue)||page.Columns.Any(column=>column.Timeline!=null)||page.Rows.SelectMany(row=>row.Cells).Any(cell=>cell.SourceTime.HasValue)))throw new InvalidDataException("Static table fabricated temporal rows");
            if(page.Columns.Any(column=>column.EntityIndex.HasValue&&!descriptor.Sources.Contains(column.EntityIndex.Value)))throw new InvalidDataException("Table page source is outside recorded membership");
            accepted?.Invoke();
            TableReceived?.Invoke(page);
            return true;
        }

        Task RequestLocalTableAsync(uint view,ulong id,string epoch,JObject window,JObject? controls,CancellationToken cancellation)
        {
            lock(localTableGate)
            {
                cancellation.ThrowIfCancellationRequested();
                if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));
                if(localSuspended)throw new OperationCanceledException("Local recording is suspended");
                if(localStore?.Manifest.RequiredFeatures.Contains("table_rows_v1")!=true)throw new InvalidOperationException("Prepared table queries are unavailable");
                var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==view&&e.kind=="table")??throw new InvalidOperationException("Table view is not presented");
                var seed=entity.Parameters["table"]as JObject??throw new InvalidDataException("Missing prepared table descriptor");
                if(TablePanel.Read(view,entity.entity_idx,seed).Epoch!=epoch)throw new ArgumentException("Stale table view epoch");
                if(window==null||Encoding.UTF8.GetByteCount(window.ToString(Formatting.None))>4096||controls!=null&&Encoding.UTF8.GetByteCount(controls.ToString(Formatting.None))>512*1024)throw new ArgumentException("Table controls exceed admission");
                if(localTableSource!=SourceGeneration){DisposeLocalTableQueries();localTableSource=SourceGeneration;localTableStopping=false;}
                if(localTableStopping)throw new ObjectDisposedException("Local table queries");
                if(!localTableViews.TryGetValue(view,out var state))
                {
                    foreach(var hidden in localTableViews.Values.Where(v=>!SubscribedViews.Contains(v.View)&&!v.Running).ToArray())localTableViews.Remove(hidden.View);
                    if(localTableViews.Count>=8)throw new InvalidDataException("Local active table allowance is8");
                    state=new LocalTableView{View=view,Source=SourceGeneration};localTableViews.Add(view,state);
                }
                if(state.Epoch!=epoch){state.Epoch=epoch;state.Controls=null;}
                CancelPendingTable(state);state.Active?.Cancellation.Cancel();
                var request=new LocalTableRequest { Id=id,Navigation=localTableNavigation,Timeline=Timeline.Current.timeline,Cursor=Timeline.Current.t,Epoch=epoch,Owner=entity.entity_idx,
                    Seed=(JObject)seed.DeepClone(),Window=(JObject)window.DeepClone(),Controls=(JObject?)(controls??state.Controls)?.DeepClone(),
                    Cancellation=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token) };
                state.Pending=request;
                if(!state.Running){state.Running=true;state.Pump=PumpLocalTable(state);}
                return request.Completion.Task;
            }
        }

        async Task PumpLocalTable(LocalTableView state)
        {
            while(true)
            {
                LocalTableRequest request;
                lock(localTableGate){if(state.Pending==null){state.Running=false;return;}request=state.Pending;state.Pending=null;state.Active=request;}
                try
                {
                    var ct=request.Cancellation.Token;ct.ThrowIfCancellationRequested();
                    Task<LocalTableQueryProvider> opening;
                    lock(localTableGate){if(localTableStopping||state.Source!=SourceGeneration)throw new OperationCanceledException();opening=localTableProvider??=LocalTableQueryProvider.OpenAsync(localStore!,connectionLifetime.Token);}
                    var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var registration=ct.Register(()=>canceled.TrySetResult(true));
                    await Task.WhenAny(opening,canceled.Task);ct.ThrowIfCancellationRequested();
                    var provider=await opening;
                    var payload=await provider.QueryAsync(request.Timeline,request.Cursor,state.View,request.Owner,request.Seed,request.Window,request.Controls,ct);
                    var page=TablePage.Read(new JObject{["view_id"]=state.View,["request_id"]=request.Id,["epoch"]=request.Epoch,["page"]=payload});
                    lock(localTableGate)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(state.Source!=SourceGeneration||request.Navigation!=localTableNavigation||state.Pending!=null||request.Timeline!=Timeline.Current.timeline)throw new OperationCanceledException();
                        if(!PublishTablePage(page,()=>state.Controls=request.Controls))throw new OperationCanceledException("Obsolete local table page");
                    }
                    request.Completion.TrySetResult(true);
                }
                catch(OperationCanceledException){request.Completion.TrySetCanceled();}
                catch(Exception error)
                {
                    lock(localTableGate)if(state.Source==SourceGeneration&&request.Navigation==localTableNavigation&&state.Pending==null&&SubscribedViews.Contains(state.View)
                        &&tableRequests.TryGetValue(state.View,out var expected)&&expected.Request==request.Id&&expected.Epoch==request.Epoch)
                        TableFailed?.Invoke(state.View,request.Id,error.Message.Length>1024?error.Message.Substring(0,1024):error.Message);
                    request.Completion.TrySetException(error);
                }
                finally{lock(localTableGate){if(ReferenceEquals(state.Active,request))state.Active=null;request.Cancellation.Dispose();}}
            }
        }
        static void CancelPendingTable(LocalTableView state)
        {
            if(state.Pending==null)return;state.Pending.Cancellation.Cancel();state.Pending.Completion.TrySetCanceled();state.Pending.Cancellation.Dispose();state.Pending=null;
        }
        void CancelLocalTableRequests(bool navigation=false)
        {
            lock(localTableGate){if(navigation)localTableNavigation++;foreach(var state in localTableViews.Values){CancelPendingTable(state);state.Active?.Cancellation.Cancel();}}
        }
        void CancelHiddenLocalTableRequests()
        {
            lock(localTableGate)foreach(var state in localTableViews.Values)
                if(!SubscribedViews.Contains(state.View)){CancelPendingTable(state);state.Active?.Cancellation.Cancel();}
        }
        public async Task StopLocalTableQueriesAsync()
        {
            Task[] tasks;
            lock(localTableGate){localTableStopping=true;CancelLocalTableRequests();var work=localTableViews.Values.Select(v=>v.Pump).Where(t=>t!=null).Cast<Task>().ToList();if(localTableProvider!=null)work.Add(localTableProvider);if(localTableDrain!=null)work.Add(localTableDrain);tasks=work.ToArray();}
            try{await Task.WhenAll(tasks);}catch(Exception){}
        }
        void DisposeLocalTableQueries()
        {
            lock(localTableGate){localTableStopping=true;CancelLocalTableRequests(true);var work=localTableViews.Values.Select(v=>v.Pump).Where(t=>t!=null).Cast<Task>().ToList();if(localTableProvider!=null)work.Add(localTableProvider);if(localTableDrain!=null)work.Add(localTableDrain);localTableDrain=work.Count==0?null:DrainPlotTasks(work);localTableViews.Clear();localTableProvider=null;localTableSource=-1;}
        }
    }
}
