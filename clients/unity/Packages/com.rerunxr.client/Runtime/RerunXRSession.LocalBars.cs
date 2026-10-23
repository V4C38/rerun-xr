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
    public readonly struct ReplayQueryStatus
    {
        public bool Pending {get;}public string? Error {get;}
        internal ReplayQueryStatus(bool pending,string? error){Pending=pending;Error=error;}
    }
    public sealed partial class RerunXRSession
    {
        sealed class BarRequest
        {
            internal string Timeline="";internal long Cursor,Navigation;
            internal uint Owner;internal JObject Seed=null!,Controls=null!;
            internal CancellationTokenSource Cancellation=null!;
            internal readonly TaskCompletionSource<bool> Completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        sealed class BarView
        {
            internal uint View;internal long Source;internal string Timeline="";
            internal JObject? Frame,FrameSeed,FrameControls,Desired;internal string? Error;
            internal BarRequest? Active,Pending;internal Task? Pump;internal bool Running;
        }
        readonly object localBarGate=new object();
        readonly Dictionary<uint,BarView> localBarViews=new Dictionary<uint,BarView>();
        Task<LocalBarQueryProvider>? localBarProvider;Task? localBarDrain;
        bool localBarStopping;long localBarSource=-1,localBarNavigation;
        public event Action<uint>? LocalBarChanged;
        public ReplayQueryStatus GetLocalBarQueryStatus(uint view)
        {
            lock(localBarGate)return IsLocal&&localBarSource==SourceGeneration&&localBarViews.TryGetValue(view,out var state)?new ReplayQueryStatus(state.Pending!=null||state.Active!=null&&!state.Active.Cancellation.IsCancellationRequested,state.Error):default;
        }
        public JObject? GetLocalBarFrame(uint view)
        {
            lock(localBarGate){
                if(!IsLocal||localBarSource!=SourceGeneration||!localBarViews.TryGetValue(view,out var state)||state.Timeline!=Timeline.Current.timeline||state.Frame==null)return null;
                var current=Scene.Representations.SingleOrDefault(e=>e.view_id==view&&e.kind=="bars");
                return current!=null&&(string?)current.Parameters["categorical"]?["epoch"]==(string?)state.Frame["epoch"]?(JObject)state.Frame.DeepClone():null;
            }
        }
        Task RequestLocalBarAsync(uint view,string epoch,JObject controls,CancellationToken cancellation)
        {
            lock(localBarGate){
                cancellation.ThrowIfCancellationRequested();if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RerunXRSession));
                if(localSuspended)throw new OperationCanceledException("Local recording is suspended");
                if(localStore?.Manifest.RequiredFeatures.Contains("bar_rows_v1")!=true||!SubscribedViews.Contains(view))throw new InvalidOperationException("Prepared bar view is unavailable");
                var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==view&&e.kind=="bars")??throw new InvalidOperationException("Bar view is not presented");
                var seed=entity.Parameters["categorical"] as JObject??throw new InvalidDataException("Missing prepared bar descriptor");
                if((string?)seed["epoch"]!=epoch)throw new ArgumentException("Stale bar view epoch");
                if(controls==null||Encoding.UTF8.GetByteCount(controls.ToString(Formatting.None))>65536)throw new ArgumentException("Bar controls exceed admission");
                if(localBarSource!=SourceGeneration){DisposeLocalBarQueries();localBarSource=SourceGeneration;localBarStopping=false;}
                if(localBarStopping)throw new ObjectDisposedException("Local bar queries");
                if(!localBarViews.TryGetValue(view,out var state)){
                    if(localBarViews.Count>=64)throw new InvalidDataException("Local bar query slots exceed admission");state=new BarView{View=view,Source=SourceGeneration};localBarViews.Add(view,state);
                }
                CancelPendingBar(state);state.Active?.Cancellation.Cancel();
                var request=new BarRequest{Timeline=Timeline.Current.timeline,Cursor=Timeline.Current.t,Navigation=localBarNavigation,Owner=entity.entity_idx,Seed=(JObject)seed.DeepClone(),Controls=(JObject)controls.DeepClone(),Cancellation=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token)};
                state.Error=null;state.Desired=request.Controls;state.Pending=request;
                if(!state.Running){state.Running=true;state.Pump=PumpLocalBar(state);}
                return request.Completion.Task;
            }
        }
        async Task PumpLocalBar(BarView state)
        {
            while(true){
                BarRequest request;lock(localBarGate){if(state.Pending==null){state.Running=false;return;}request=state.Pending;state.Pending=null;state.Active=request;}
                try{
                    request.Cancellation.Token.ThrowIfCancellationRequested();Task<LocalBarQueryProvider> opening;
                    lock(localBarGate){if(localBarSource!=SourceGeneration||localBarStopping)throw new OperationCanceledException();opening=localBarProvider??=LocalBarQueryProvider.OpenAsync(localStore!,connectionLifetime.Token);}
                    var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);using var registration=request.Cancellation.Token.Register(()=>canceled.TrySetResult(true));
                    await Task.WhenAny(opening,canceled.Task);request.Cancellation.Token.ThrowIfCancellationRequested();var provider=await opening;
                    var frame=await provider.QueryAsync(request.Timeline,request.Cursor,state.View,request.Owner,request.Seed,request.Controls,request.Cancellation.Token);
                    lock(localBarGate){
                        request.Cancellation.Token.ThrowIfCancellationRequested();
                        var current=Scene.Representations.SingleOrDefault(e=>e.view_id==state.View&&e.kind=="bars");
                        if(state.Source!=SourceGeneration||request.Navigation!=localBarNavigation||state.Pending!=null||Timeline.Current.timeline!=request.Timeline||!SubscribedViews.Contains(state.View)||!JToken.DeepEquals(request.Seed,current?.Parameters["categorical"]))throw new OperationCanceledException();
                        long vertices=0,bytes=0;
                        foreach(var entity in Scene.Representations.Where(e=>e.kind=="bars")){
                            JObject? data=entity.view_id==state.View?frame:localBarViews.TryGetValue(entity.view_id,out var other)&&other.Frame!=null?other.Frame:entity.Parameters["categorical"]as JObject;
                            if(data==null)continue;bytes+=Encoding.UTF8.GetByteCount(data.ToString(Formatting.None));foreach(var chart in (JArray)data["charts"]!)vertices+=((JArray)chart["reduced"]!["bars"]!).Count*4L;
                        }
                        if(vertices>32768||bytes>4L*1024*1024)throw new InvalidDataException("Displayed bar panels exceed aggregate admission");
                        state.Error=null;state.Frame=frame;state.FrameSeed=request.Seed;state.FrameControls=request.Controls;state.Timeline=request.Timeline;
                    }
                    LocalBarChanged?.Invoke(state.View);CategoricalViewAcknowledged?.Invoke(state.View,(string)frame["epoch"]!);request.Completion.TrySetResult(true);
                }
                catch(OperationCanceledException){request.Completion.TrySetCanceled();}
                catch(Exception error){bool notify=false;lock(localBarGate){if(state.Source==SourceGeneration&&request.Navigation==localBarNavigation&&state.Pending==null&&ReferenceEquals(state.Desired,request.Controls)){state.Desired=state.FrameControls;state.Error=error.Message.Length>1024?error.Message.Substring(0,1024):error.Message;notify=true;}}if(notify)LocalBarChanged?.Invoke(state.View);request.Completion.TrySetException(error);}
                finally{lock(localBarGate){if(ReferenceEquals(state.Active,request))state.Active=null;request.Cancellation.Dispose();}}
            }
        }
        void RefreshLocalBarRequests()
        {
            if(!IsLocal||localSuspended)return;
            lock(localBarGate)foreach(var state in localBarViews.Values.ToArray()){
                if(state.Desired==null||state.Source!=SourceGeneration||!SubscribedViews.Contains(state.View))continue;
                var entity=Scene.Representations.SingleOrDefault(e=>e.view_id==state.View&&e.kind=="bars");var seed=entity?.Parameters["categorical"]as JObject;if(seed==null)continue;
                var inFlight=state.Pending??state.Active;
                if(inFlight!=null&&inFlight.Navigation==localBarNavigation&&inFlight.Timeline==Timeline.Current.timeline&&JToken.DeepEquals(inFlight.Seed,seed))continue;
                if(state.Timeline==Timeline.Current.timeline&&JToken.DeepEquals(state.FrameSeed,seed)&&JToken.DeepEquals(state.FrameControls,state.Desired))continue;
                ObserveLocalBarRefresh(RequestLocalBarAsync(state.View,(string)seed["epoch"]!,state.Desired,connectionLifetime.Token));
            }
        }
        async void ObserveLocalBarRefresh(Task request){try{await request;}catch(OperationCanceledException){}catch(Exception){/* Keep the last valid panel; explicit controls report their own error. */}}
        static void CancelPendingBar(BarView state){if(state.Pending==null)return;state.Pending.Cancellation.Cancel();state.Pending.Completion.TrySetCanceled();state.Pending.Cancellation.Dispose();state.Pending=null;}
        void CancelLocalBarRequests(bool navigation=false)
        {
            lock(localBarGate){if(navigation)localBarNavigation++;foreach(var state in localBarViews.Values){CancelPendingBar(state);state.Active?.Cancellation.Cancel();}}
        }
        public async Task StopLocalBarQueriesAsync()
        {
            Task[] tasks;lock(localBarGate){localBarStopping=true;CancelLocalBarRequests();var work=localBarViews.Values.Select(s=>s.Pump).Where(t=>t!=null).Cast<Task>().ToList();if(localBarProvider!=null)work.Add(localBarProvider);if(localBarDrain!=null)work.Add(localBarDrain);tasks=work.ToArray();}
            try{await Task.WhenAll(tasks);}catch(Exception){}
        }
        void DisposeLocalBarQueries()
        {
            lock(localBarGate){localBarStopping=true;CancelLocalBarRequests(true);var work=localBarViews.Values.Select(s=>s.Pump).Where(t=>t!=null).Cast<Task>().ToList();if(localBarProvider!=null)work.Add(localBarProvider);if(localBarDrain!=null)work.Add(localBarDrain);localBarDrain=work.Count==0?null:DrainPlotTasks(work);localBarViews.Clear();localBarProvider=null;localBarSource=-1;}
        }
    }
}
