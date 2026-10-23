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
        sealed class PlotRequest
        {
            internal long Start,End;internal uint Pixels;internal uint[] Entities=Array.Empty<uint>();internal string Timeline="";
            internal CancellationTokenSource Cancellation=null!;
            internal readonly TaskCompletionSource<bool> Completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        sealed class PlotView
        {
            internal long Source;internal uint View;internal PlotRequest? Pending,Active;internal Task? Pump;
            internal bool Running;internal LocalPlotFrame? Frame;internal string Timeline="";
        }
        readonly object localPlotGate=new object();
        bool localPlotStopping;
        readonly Dictionary<uint,PlotView> localPlotViews=new Dictionary<uint,PlotView>();
        Task<LocalPlotQueryProvider>? localPlotProvider;
        Task? localPlotDrain;
        long localPlotSource=-1;
        public event Action<uint>? LocalPlotChanged;
        public long LocalPlotRevision {get;private set;}
        public LocalPlotFrame? GetLocalPlotFrame(uint view)
        {lock(localPlotGate)return IsLocal&&localPlotSource==SourceGeneration&&localPlotViews.TryGetValue(view,out var state)&&state.Timeline==Timeline.Current.timeline?state.Frame:null;}

        /// <summary>One active and one replaceable pending window per view. Plot publication never seeks geometry.</summary>
        public Task RequestPlotWindowAsync(uint view,long start,long end,uint pixels,CancellationToken cancellation)
        {lock(localPlotGate)return RequestPlotWindowCore(view,start,end,pixels,cancellation);}
        Task RequestPlotWindowCore(uint view,long start,long end,uint pixels,CancellationToken cancellation)
        {
            if(!IsLocal)return SendAsync(new {type="plot_window_request",view_id=view,start,end,pixels},cancellation);
            cancellation.ThrowIfCancellationRequested();
            if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));
            var definition=ActiveTimeline??throw new InvalidOperationException("No recording is presented");
            if(start>end||start<definition.Bounds.Start||end>definition.Bounds.End||pixels<1||pixels>4096)throw new ArgumentOutOfRangeException(nameof(start),"Plot window is outside the exported timeline interval");
            var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==view&&e.kind=="series")??throw new InvalidOperationException("Plot view is not currently presented");
            if(!SubscribedViews.Contains(view))throw new InvalidOperationException("Plot view is hidden");
            uint[] entities=(entity.Parameters["series"] as JArray)?.Select(row=>PackageManifest.UInt(row["entity_idx"])).Distinct().ToArray()??Array.Empty<uint>();
            if(entities.Length==0)throw new InvalidDataException("Missing original plot sources");
            if(localPlotSource!=SourceGeneration){DisposeLocalPlotQueries();localPlotSource=SourceGeneration;localPlotStopping=false;}
            if(localPlotStopping)throw new InvalidOperationException("Local plot queries are stopping");
            if(localSuspended)throw new InvalidOperationException("Local playback is suspended");
            // Timeline changes release obsolete front frames while retaining bounded request slots.
            foreach(var old in localPlotViews.Values)if(old.Timeline!=definition.name)old.Frame=null;
            if(!localPlotViews.TryGetValue(view,out var state))
            {
                if(localPlotViews.Count>=128)throw new InvalidDataException("Plot view admission exceeded");
                state=new PlotView{Source=SourceGeneration,View=view};localPlotViews.Add(view,state);
            }
            CancelPendingPlot(state);state.Active?.Cancellation.Cancel();
            var request=new PlotRequest{Start=start,End=end,Pixels=pixels,Entities=entities,Timeline=definition.name,Cancellation=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token)};
            state.Pending=request;
            if(!state.Running){state.Running=true;state.Pump=PumpLocalPlot(state);}
            return request.Completion.Task;
        }
        Task<LocalPlotQueryProvider> GetLocalPlotProvider()
        {
            if(localPlotProvider!=null)return localPlotProvider;
            var sources=Scene.Representations.Where(e=>e.kind=="series").Select(e=>e.Parameters["channels"]).OfType<JArray>().ToArray();
            var store=localStore??throw new InvalidOperationException("Local recording closed");var cancellation=connectionLifetime.Token;
            return localPlotProvider=Task.Run(()=>
            {
                var channels=new JArray();foreach(var source in sources)foreach(var channel in source)channels.Add(channel.DeepClone());
                return LocalPlotQueryProvider.OpenAsync(store,cancellation,channels);
            },cancellation);
        }
        async Task PumpLocalPlot(PlotView state)
        {
                while(true)
                {
                    PlotRequest request;
                    lock(localPlotGate)
                    {
                        if(state.Pending==null){state.Running=false;return;}
                        request=state.Pending;state.Pending=null;state.Active=request;
                    }
                    try
                    {
                        request.Cancellation.Token.ThrowIfCancellationRequested();
                        if(state.Source!=SourceGeneration)throw new OperationCanceledException();
                        Task<LocalPlotQueryProvider> providerTask;lock(localPlotGate)providerTask=GetLocalPlotProvider();
                        var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        using var registration=request.Cancellation.Token.Register(()=>canceled.TrySetResult(true));
                        await Task.WhenAny(providerTask,canceled.Task);request.Cancellation.Token.ThrowIfCancellationRequested();
                        var provider=await providerTask;
                        var frame=await provider.QueryAsync(request.Timeline,request.Entities,request.Start,request.End,request.Pixels,state.View,request.Cancellation.Token);
                        lock(localPlotGate)
                        {
                        request.Cancellation.Token.ThrowIfCancellationRequested();
                        if(state.Source!=SourceGeneration||state.Pending!=null||Timeline.Current.timeline!=request.Timeline||!SubscribedViews.Contains(state.View))throw new OperationCanceledException();
                        long bytes=localPlotViews.Values.Where(v=>v!=state&&v.Frame!=null).Sum(v=>PlotBytes(v.Frame!))+PlotBytes(frame);
                        if(bytes>32L*1024*1024)throw new InvalidDataException("Displayed plot windows exceed32MiB; narrow the window");
                        state.Frame=frame;state.Timeline=request.Timeline;LocalPlotRevision=checked(LocalPlotRevision+1);
                        }
                        LocalPlotChanged?.Invoke(state.View);request.Completion.TrySetResult(true);
                    }
                    catch(OperationCanceledException){request.Completion.TrySetCanceled();}
                    catch(Exception error){request.Completion.TrySetException(error);}
                    finally{lock(localPlotGate){if(ReferenceEquals(state.Active,request))state.Active=null;request.Cancellation.Dispose();}}
                }
        }
        static long PlotBytes(LocalPlotFrame frame)=>checked(frame.Series.Sum(series=>(long)series.Times.Length*96+256)+System.Text.Encoding.UTF8.GetByteCount(frame.Channels.ToString(Newtonsoft.Json.Formatting.None))*4L);
        static void CancelPendingPlot(PlotView state)
        {
            if(state.Pending==null)return;state.Pending.Cancellation.Cancel();state.Pending.Completion.TrySetCanceled();state.Pending.Cancellation.Dispose();state.Pending=null;
        }
        void CancelLocalPlotRequests()
        {
            lock(localPlotGate)foreach(var state in localPlotViews.Values)
            {CancelPendingPlot(state);state.Active?.Cancellation.Cancel();}
        }
        public async Task StopLocalPlotQueriesAsync()
        {
            Task[] pumps;Task<LocalPlotQueryProvider>? provider;Task? drain;
            lock(localPlotGate)
            {
                localPlotStopping=true;if(localPlotSource<0)localPlotSource=SourceGeneration;
                foreach(var state in localPlotViews.Values){CancelPendingPlot(state);state.Active?.Cancellation.Cancel();}
                pumps=localPlotViews.Values.Select(state=>state.Pump).Where(task=>task!=null).Cast<Task>().ToArray();provider=localPlotProvider;drain=localPlotDrain;
            }
            if(pumps.Length!=0)await Task.WhenAll(pumps);
            if(provider!=null)try{await provider;}catch(Exception){}
            if(drain!=null)try{await drain;}catch(Exception){}
        }
        static async Task DrainPlotTasks(IEnumerable<Task> tasks)
        {try{await Task.WhenAll(tasks);}catch(Exception){}}
        void DisposeLocalPlotQueries()
        {
            lock(localPlotGate)
            {
                localPlotStopping=true;
                foreach(var state in localPlotViews.Values){CancelPendingPlot(state);state.Active?.Cancellation.Cancel();state.Frame=null;}
                var retired=localPlotViews.Values.Select(state=>state.Pump).Where(task=>task!=null).Cast<Task>().ToList();
                if(localPlotProvider!=null)retired.Add(localPlotProvider);
                if(localPlotDrain!=null)retired.Add(localPlotDrain);
                localPlotDrain=retired.Count==0?null:DrainPlotTasks(retired);
                localPlotViews.Clear();localPlotProvider=null;localPlotSource=-1;
            }
        }
    }
}
