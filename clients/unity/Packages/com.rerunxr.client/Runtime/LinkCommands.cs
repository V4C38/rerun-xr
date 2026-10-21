#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>One bounded explicit join/leave transaction; imports are metadata and never emit controls.</summary>
    public sealed class LinkCommands:IDisposable
    {
        readonly Func<object,CancellationToken,Task> send;
        readonly LinkedPlayback playback=new LinkedPlayback();
        TaskCompletionSource<bool>? pending;ulong next,request;bool disposed;string? store,timeline;
        public LinkedClock? Current=>playback.Current;
        public bool Available{get;private set;}
        public bool DesktopAvailable{get;private set;}
        public string? Reason{get;private set;}
        public string DesktopModes{get;private set;}="Desktop input is cursor-only";
        public event Action? Changed;
        public LinkCommands(Func<object,CancellationToken,Task> sender){send=sender;}
        public void Configure(JObject? capability){Available=(bool?)capability?["available"]==true;DesktopAvailable=(bool?)capability?["desktop_available"]==true;Reason=(string?)capability?["reason"];DesktopModes=(string?)capability?["desktop_modes"]??"Desktop input is cursor-only";Changed?.Invoke();}
        public void SetSource(string store,string timeline){if(this.store==store&&this.timeline==timeline)return;this.store=store;this.timeline=timeline;playback.SetSource(store,timeline);Changed?.Invoke();}
        public Task JoinAsync(string group,bool desktop,bool desktopAuthority,CancellationToken cancellation)
        {
            if(!Available)throw new InvalidOperationException(Reason??"Link unavailable");
            if(string.IsNullOrEmpty(group)||group.Length>128||group.IndexOf('\0')>=0)throw new ArgumentException("Invalid group");
            if((desktop||desktopAuthority)&&!DesktopAvailable)throw new InvalidOperationException("Desktop unavailable or exact source mapping missing");
            return RequestAsync(new JObject{{"action","join"},{"group",group},{"desktop",desktop},{"authority",desktopAuthority?"desktop":"clients"}},cancellation);
        }
        public Task LeaveAsync(CancellationToken cancellation)=>RequestAsync(new JObject{{"action","leave"}},cancellation);
        async Task RequestAsync(JObject frame,CancellationToken cancellation)
        {
            if(disposed)throw new ObjectDisposedException(nameof(LinkCommands));
            if(pending!=null)throw new InvalidOperationException("Link request pending");
            request=checked(++next);var reply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);pending=reply;
            frame["type"]="link_request";frame["request_id"]=request;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using(deadline.Token.Register(()=>reply.TrySetCanceled()))
            {deadline.CancelAfter(TimeSpan.FromSeconds(3));try{await send(frame,deadline.Token);await reply.Task;}finally{if(ReferenceEquals(pending,reply))pending=null;}}
        }
        public void ReceiveResult(JObject frame)
        {
            if(StrictJson.Unsigned64(frame["request_id"])!=request||pending==null)return;
            if(frame["ok"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Malformed link result");
            var reply=pending;
            if((bool)frame["ok"]!){if((bool?)frame["linked"]==true){if(!(frame["update"] is JObject update)||!playback.Join(update))throw new InvalidDataException("Link result source/revision mismatch");}else playback.Leave();}
            // Admission follows the matching response, not a later async continuation.
            // The old request's finally must not clear a newly admitted transaction.
            pending=null;
            if((bool)frame["ok"]!)reply.TrySetResult(true);
            else reply.TrySetException(new InvalidOperationException((string?)frame["reason"]??"Link rejected"));
            Changed?.Invoke();
        }
        public void Revoke(string reason){playback.Leave();Reason=reason;Changed?.Invoke();}
        /// <returns>True only for a new remote navigation; issuer commits update metadata only.</returns>
        public bool ReceiveFrame(JObject frame)
        {
            var local=frame["local_commit"];
            if(local!=null&&local.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid linked local_commit flag");
            var update=frame["update"] as JObject??throw new InvalidDataException("Missing linked update");
            return ReceiveUpdate(update)&&(bool?)local!=true;
        }
        public bool ReceiveUpdate(JObject update){if(!playback.Import(update))return false;Changed?.Invoke();return true;}
        public void Dispose(){if(disposed)return;disposed=true;pending?.TrySetException(new ObjectDisposedException(nameof(LinkCommands)));playback.Leave();Available=false;Changed?.Invoke();}
    }
}
