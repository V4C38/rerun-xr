#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Owner-context controls: at most one normal delivery and one priority Stop.</summary>
    public sealed class WritebackCommands:IDisposable
    {
        sealed class Pending
        {
            public readonly string Kind;
            public readonly TaskCompletionSource<bool> Reply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public Pending(string kind){Kind=kind;}
        }
        readonly Func<object,CancellationToken,Task> send;
        readonly Dictionary<ulong,Pending> pending=new Dictionary<ulong,Pending>();
        readonly HashSet<string> kinds=new HashSet<string>(StringComparer.Ordinal);
        ulong next;bool disposed;
        ulong poseRequest; TaskCompletionSource<JObject>? poseReply;
        public GoalFeedbackConfiguration? GoalFeedbackConfiguration { get; private set; }
        public async Task<JObject> ObservePoseAsync(CancellationToken cancellation)
        {
            if(disposed)throw new ObjectDisposedException(nameof(WritebackCommands));
            if(GoalFeedbackConfiguration==null)throw new InvalidOperationException("Goal pose feedback not configured");
            if(poseReply!=null)throw new InvalidOperationException("Previous pose observation pending");
            var reply=new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);poseReply=reply;poseRequest=checked(++next);
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using(deadline.Token.Register(()=>reply.TrySetCanceled()))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try {await send(new {type="navigation_pose_request",request_id=poseRequest},deadline.Token);return await reply.Task;}
                finally{if(ReferenceEquals(poseReply,reply))poseReply=null;}
            }
        }
        public void ReceivePose(JObject frame)
        {
            if(frame["request_id"]?.Type!=JTokenType.Integer||poseReply==null)return;
            if(StrictJson.Unsigned64(frame["request_id"])!=poseRequest)return;
            if(frame["ok"]?.Type!=JTokenType.Boolean)poseReply.TrySetException(new InvalidOperationException("Malformed pose observation"));
            else if((bool)frame["ok"]!)poseReply.TrySetResult((JObject)frame.DeepClone());
            else poseReply.TrySetException(new InvalidOperationException((string?)frame["reason"]??"Recorded pose unavailable"));
        }
        public bool Available {get;private set;}
        public bool Configured {get;private set;}
        public string? Reason {get;private set;}
        public int PendingCount=>pending.Count;
        public ulong SourceRevision {get;private set;}
        public event Action? CapabilityChanged;
        public WritebackCommands(Func<object,CancellationToken,Task> sender){send=sender??throw new ArgumentNullException(nameof(sender));}
        public bool Supports(string kind)=>Available&&kinds.Contains(kind);
        public void Configure(JObject? capability)
        {
            GoalFeedbackConfiguration=capability?["goal_feedback"] is JObject feedback?RerunXR.Client.GoalFeedbackConfiguration.Read(feedback):null;
            kinds.Clear();Available=(bool?)capability?["available"]==true;Configured=(bool?)capability?["configured"]==true||Available;Reason=(string?)capability?["reason"];
            if(capability?["kinds"] is JArray list&&list.Count<=4)
                foreach(var item in list)if(item.Type==JTokenType.String){var kind=(string)item!;if(kind=="click"||kind=="twist"||kind=="stop"||kind=="heartbeat")kinds.Add(kind);}
            if(!Available)CancelPending("DimOS unavailable");
            CapabilityChanged?.Invoke();
        }
        public Task ClickAsync(ulong selectionRequestId,ulong offerId,CancellationToken cancellation)
        {
            if(selectionRequestId==0||offerId==0)throw new ArgumentException("Click requires a validated selection");
            return RequestAsync("click",new JObject{{"selection_request_id",selectionRequestId},{"offer_id",offerId}},cancellation);
        }
        public Task TwistAsync(double[] linear,double[] angular,CancellationToken cancellation)
        {
            Validate(linear);Validate(angular);
            return RequestAsync("twist",new JObject{{"linear",new JArray(linear)},{"angular",new JArray(angular)}},cancellation);
        }
        static void Validate(double[] values)
        {
            if(values==null||values.Length!=3)throw new ArgumentException("Velocity requires three components");
            foreach(var value in values)if(double.IsNaN(value)||double.IsInfinity(value))throw new ArgumentException("Velocity must be finite");
        }
        public Task StopAsync(CancellationToken cancellation)
        {
            ulong obsolete=0;
            foreach(var pair in pending)if(pair.Value.Kind=="stop"){
                if(!pair.Value.Reply.Task.IsCompleted)return pair.Value.Reply.Task;
                obsolete=pair.Key;break;
            }
            if(obsolete!=0)pending.Remove(obsolete);
            return RequestAsync("stop",new JObject(),cancellation);
        }
        public Task HeartbeatAsync(CancellationToken cancellation)=>RequestAsync("heartbeat",new JObject(),cancellation);
        async Task RequestAsync(string kind,JObject frame,CancellationToken cancellation)
        {
            if(disposed)throw new ObjectDisposedException(nameof(WritebackCommands));
            if(kind!="stop"&&!Supports(kind))throw new InvalidOperationException(Reason??"DimOS capability unavailable");
            foreach(var item in pending.Values)if(kind=="stop"?item.Kind=="stop":true)throw new InvalidOperationException("Previous command delivery pending");
            if(pending.Count>=2)throw new InvalidOperationException("Writeback queue full");
            var id=checked(++next);var itemPending=new Pending(kind);pending.Add(id,itemPending);
            frame["type"]="writeback_request";frame["kind"]=kind;frame["request_id"]=id;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using(deadline.Token.Register(()=>itemPending.Reply.TrySetCanceled()))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try {await send(frame,deadline.Token);await itemPending.Reply.Task;}
                finally {pending.Remove(id);}
            }
        }
        /// <summary>Only a matching server delivery acknowledgment completes a request.</summary>
        public void Receive(JObject frame)
        {
            if(frame["request_id"]?.Type!=JTokenType.Integer)return;
            ulong id;try{id=StrictJson.Unsigned64(frame["request_id"]);}catch(Exception error)when(error is OverflowException||error is FormatException){return;}
            if(!pending.TryGetValue(id,out var item)||(string?)frame["kind"]!=item.Kind)return;
            if(frame["ok"]?.Type!=JTokenType.Boolean){item.Reply.TrySetException(new InvalidOperationException("Malformed writeback acknowledgment"));return;}
            if((bool)frame["ok"]!)item.Reply.TrySetResult(true);
            else item.Reply.TrySetException(new InvalidOperationException((string?)frame["reason"]??"Command delivery failed"));
        }
        public void SourceChanged(){SourceRevision=checked(SourceRevision+1);CancelPending("Recording changed");}
        public void Reset(string reason){CancelPending(reason);Available=false;Configured=false;GoalFeedbackConfiguration=null;kinds.Clear();Reason=reason;CapabilityChanged?.Invoke();}
        void CancelPending(string reason){poseReply?.TrySetException(new InvalidOperationException(reason));foreach(var item in pending.Values)item.Reply.TrySetException(new InvalidOperationException(reason));}
        public void Dispose(){if(disposed)return;disposed=true;Reset("Session closed");}
    }
}
