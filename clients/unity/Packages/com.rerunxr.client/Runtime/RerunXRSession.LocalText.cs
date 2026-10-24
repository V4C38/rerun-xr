#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        sealed class TextRequest
        {
            internal string Timeline="",Severity="",Search="";internal string[] Paths=Array.Empty<string>();
            internal long Source,Navigation,Start,End,Cursor;internal ulong Id;internal JObject? Before,After;
            internal CancellationTokenSource Cancellation=null!;
            internal readonly TaskCompletionSource<bool> Completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        sealed class TextView
        {
            internal uint View;internal TextRequest? Active,Pending;internal Task? Pump;internal bool Running;internal LocalLogFrame? Frame;
        }
        readonly object localTextGate=new object();
        readonly Dictionary<uint,TextView> localTextViews=new Dictionary<uint,TextView>();
        Task<LocalTextQueryProvider>? localTextProvider;Task? localTextDrain;
        long localTextSource=-1,localTextNavigation;bool localTextStopping;
        Task RequestLocalTextLogsAsync(uint view,ulong id,string severity,string search,JObject? before,JObject? after,CancellationToken cancellation)
        {
            lock(localTextGate)
            {
                cancellation.ThrowIfCancellationRequested();
                if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));
                if(localTextSource!=SourceGeneration){DisposeLocalTextQueries();localTextSource=SourceGeneration;localTextStopping=false;}
                if(localTextStopping||localSuspended)throw new InvalidOperationException("Local text queries are suspended or stopping");
                var timeline=ActiveTimeline??throw new InvalidOperationException("No local timeline is presented");
                var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==view&&e.kind=="text_log")??throw new InvalidOperationException("Log view is not presented");
                var sourcePaths=entity.Parameters["paths"] as JArray??throw new InvalidDataException("Missing original log sources");
                if(sourcePaths.Count>256)throw new InvalidDataException("Too many original log sources");
                var paths=sourcePaths.Select(p=>PackageManifest.Text(p,4096)).ToArray();
                if(!localTextViews.TryGetValue(view,out var state))
                {
                    if(localTextViews.Count>=64)throw new InvalidDataException("Text view admission exceeded");
                    state=new TextView{View=view};localTextViews.Add(view,state);
                }
                CancelPendingText(state);state.Active?.Cancellation.Cancel();
                state.Pending=new TextRequest{Timeline=timeline.name,Source=SourceGeneration,Navigation=localTextNavigation,Start=timeline.Bounds.Start,End=timeline.Bounds.End,Cursor=Timeline.Current.t,Id=id,Severity=severity,Search=search,Paths=paths,Before=(JObject?)before?.DeepClone(),After=(JObject?)after?.DeepClone(),Cancellation=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token)};
                var completion=state.Pending.Completion.Task;
                if(!state.Running){state.Running=true;state.Pump=PumpLocalText(state);}
                return completion;
            }
        }
        Task<LocalTextQueryProvider> GetLocalTextProvider()
            =>localTextProvider??=LocalTextQueryProvider.OpenAsync(localStore??throw new InvalidOperationException("Local recording closed"),connectionLifetime.Token);
        async Task PumpLocalText(TextView state)
        {
            while(true)
            {
                TextRequest request;
                lock(localTextGate){if(state.Pending==null){state.Running=false;return;}request=state.Pending;state.Pending=null;state.Active=request;}
                try
                {
                    request.Cancellation.Token.ThrowIfCancellationRequested();Task<LocalTextQueryProvider> loading;
                    lock(localTextGate)loading=GetLocalTextProvider();
                    var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var registration=request.Cancellation.Token.Register(()=>canceled.TrySetResult(true));
                    await Task.WhenAny(loading,canceled.Task);request.Cancellation.Token.ThrowIfCancellationRequested();
                    var provider=await loading;var entities=provider.ResolveLogEntities(request.Timeline,request.Paths);
                    var frame=await provider.QueryLogsAsync(request.Timeline,entities,request.Start,request.End,request.Cursor,128,request.Severity=="ALL"?Array.Empty<string>():new[]{request.Severity},request.Search,Array.Empty<string>(),request.Before,request.After,state.View,request.Id,request.Cancellation.Token);
                    lock(localTextGate)
                    {
                        request.Cancellation.Token.ThrowIfCancellationRequested();
                        if(request.Source!=SourceGeneration||request.Navigation!=localTextNavigation||state.Pending!=null||Timeline.Current.timeline!=request.Timeline||!SubscribedViews.Contains(state.View))throw new OperationCanceledException();
                        foreach(var other in localTextViews.Values)if(!SubscribedViews.Contains(other.View))other.Frame=null;
                        long bytes=localTextViews.Values.Where(v=>v!=state&&v.Frame!=null).Sum(v=>TextFrameBytes(v.Frame!))+TextFrameBytes(frame);
                        if(bytes>16L*1024*1024)throw new InvalidDataException("Displayed log pages exceed16MiB; narrow the filter");
                        state.Frame=frame;
                    }
                    TextLogReceived?.Invoke(frame.Page);request.Completion.TrySetResult(true);
                }
                catch(OperationCanceledException){request.Completion.TrySetCanceled();}
                catch(Exception error){request.Completion.TrySetException(error);}
                finally{lock(localTextGate){if(ReferenceEquals(state.Active,request))state.Active=null;request.Cancellation.Dispose();}}
            }
        }
        static long TextFrameBytes(LocalLogFrame frame)=>frame.Page.Rows.Sum(row=>row.Text.Length*2L+row.EntityPath.Length*2L+row.Level.Length*2L+1024);
        static void CancelPendingText(TextView state)
        {
            if(state.Pending==null)return;state.Pending.Cancellation.Cancel();state.Pending.Completion.TrySetCanceled();state.Pending.Cancellation.Dispose();state.Pending=null;
        }
        void CancelLocalTextRequests(bool navigation=false)
        {
            lock(localTextGate)
            {
                if(navigation)localTextNavigation=checked(localTextNavigation+1);
                foreach(var state in localTextViews.Values){CancelPendingText(state);state.Active?.Cancellation.Cancel();}
            }
        }
        public Task StopLocalQueriesAsync()=>Task.WhenAll(StopLocalPlotQueriesAsync(),StopLocalTextQueriesAsync(),StopLocalBarQueriesAsync(),StopLocalTableQueriesAsync(),StopLocalTensorQueriesAsync());
        async Task StopLocalTextQueriesAsync()
        {
            Task[] pumps;Task<LocalTextQueryProvider>? provider;Task? drain;
            lock(localTextGate)
            {
                localTextStopping=true;if(localTextSource<0)localTextSource=SourceGeneration;
                CancelLocalTextRequests();pumps=localTextViews.Values.Select(v=>v.Pump).Where(t=>t!=null).Cast<Task>().ToArray();provider=localTextProvider;drain=localTextDrain;
            }
            if(pumps.Length!=0)await Task.WhenAll(pumps);
            if(provider!=null)try{await provider;}catch(Exception){}
            if(drain!=null)try{await drain;}catch(Exception){}
        }
        void DisposeLocalTextQueries()
        {
            lock(localTextGate)
            {
                localTextStopping=true;CancelLocalTextRequests();
                var retired=localTextViews.Values.Select(v=>v.Pump).Where(t=>t!=null).Cast<Task>().ToList();
                if(localTextProvider!=null)retired.Add(localTextProvider);if(localTextDrain!=null)retired.Add(localTextDrain);
                localTextDrain=retired.Count==0?null:DrainPlotTasks(retired);
                localTextViews.Clear();localTextProvider=null;localTextSource=-1;
            }
        }
    }
}
