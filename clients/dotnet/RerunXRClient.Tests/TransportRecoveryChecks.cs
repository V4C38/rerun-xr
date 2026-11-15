using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
static class TransportRecoveryChecks
{
    static void Need(bool value,string reason) { if(!value)throw new Exception("Transport recovery: "+reason); }
    static RecoveryOptions Options(int attempts=3) => new() { HelloTimeout=TimeSpan.FromMilliseconds(150),RestoreTimeout=TimeSpan.FromSeconds(2),ShutdownTimeout=TimeSpan.FromMilliseconds(500),InitialBackoff=TimeSpan.FromMilliseconds(10),MaximumBackoff=TimeSpan.FromMilliseconds(20),MaximumAttempts=attempts };
    static async Task Until(Func<bool> predicate) { using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));while(!predicate()){deadline.Token.ThrowIfCancellationRequested();await Task.Delay(5,deadline.Token);} }
    public static async Task Run()
    {
        using(var policy=new TransportRecovery(Options(2))) {
            var work=policy.RunAsync(async attempt=>{await Task.Yield();throw new IOException("connection refused");});
            await Until(()=>policy.Phase==RecoveryPhase.RetryRequired);Need(policy.Attempts==2,"retry budget was not bounded");
            Need(policy.Retry(),"manual retry refused");await Until(()=>policy.Attempts>=4&&policy.Phase==RecoveryPhase.RetryRequired);
            policy.Cancel();await work;int count=policy.Attempts;await Task.Delay(40);Need(policy.Attempts==count&&policy.Phase==RecoveryPhase.Stopped,"cancel scheduled another attempt");
        }
        foreach(var failure in new Exception[]{new System.IO.InvalidDataException("bad codec"),new System.Security.Authentication.AuthenticationException("changed certificate")}) {
            using var policy=new TransportRecovery(Options());await policy.RunAsync(_=>Task.FromException(failure));Need(policy.Phase==RecoveryPhase.ConnectionFailed&&policy.Attempts==1&&!policy.CanRetry,"invalid peer retried");
        }
        using(var policy=new TransportRecovery(Options())) {
            RecoveryAttempt? stale=null;var entered=new TaskCompletionSource<bool>();
            var work=policy.RunAsync(async attempt=>{stale=attempt;entered.SetResult(true);await Task.Delay(Timeout.Infinite,attempt.Cancellation);});
            await entered.Task;policy.Cancel();await work;stale!.HelloReceived();Need(!stale.IsCurrent&&policy.Phase==RecoveryPhase.Stopped,"stale hello revived canceled owner");
        }
        using(var policy=new TransportRecovery(Options())) {
            var entered=new TaskCompletionSource<RecoveryAttempt>();var stopAck=new TaskCompletionSource<bool>();
            var work=policy.RunAsync(async attempt=>{attempt.HelloReceived();entered.SetResult(attempt);await stopAck.Task;});
            var attempt=await entered.Task;policy.BeginShutdown();Need(!attempt.IsCurrent&&!attempt.Cancellation.IsCancellationRequested,"graceful Stop lost its live transport or retained input generation");await Task.Delay(30);Need(policy.Attempts==1&&!work.IsCompleted,"quiesced owner overlapped a retry before Stop");stopAck.SetResult(true);await work;Need(policy.Phase==RecoveryPhase.Stopped&&policy.Attempts==1,"Stop completion scheduled a replacement");
        }
        PrunedVisibilityEcho();
        QueryIntentBounds();
        await RealSocketFlow();
        await OriginalSourceFailures();
        await PlayingAcknowledgment();
        Console.WriteLine("TRANSPORT_RECOVERY_BOUNDED_TIMEOUT_RETRY_CANCEL_TRUST_ORIGINAL_SOURCE_RESUME_PASS");
    }
    static void PrunedVisibilityEcho()
    {
        var echoed=JObject.Parse("{source:'automatic',root_container:10,views:[{view_id:1,class:'Spatial2D',name:'Camera',visible:false},{view_id:2,class:'Spatial2D',name:'Tab A',visible:true},{view_id:3,class:'Spatial2D',name:'Tab B',visible:true}],containers:[{container_id:10,kind:'Horizontal',children:[{view_id:1},{container_id:11}]},{container_id:11,kind:'Tabs',active_tab:0,children:[{view_id:2},{view_id:3}]}]}");
        var layout=BlueprintLayout.Read(echoed);var pruned=new Dictionary<uint,bool>();
        var snapshot=RecoveryViewVisibility.Capture(layout,pruned,new HashSet<uint>{1});
        Need(!snapshot[1]&&snapshot[2]&&snapshot[3],"pruned acknowledged visibility was lost or inactive tab was mistaken for hidden");
        var fresh=(JObject)echoed.DeepClone();fresh["views"]![0]!["visible"]=true;var next=BlueprintLayout.Read(fresh);
        Need(PanelPreferenceIdentity.ForView((JObject)echoed["views"]![0]!)==PanelPreferenceIdentity.ForView((JObject)fresh["views"]![0]!),"visibility echo changed semantic view identity");
        Need(next.Resolve(null,pruned).ContainsKey(1),"negative control did not reproduce the old override-only snapshot bug");
        var restored=next.Resolve(null,snapshot);Need(!restored.ContainsKey(1)&&restored.ContainsKey(2)&&!restored.ContainsKey(3),"fresh source did not restore hidden camera/current tab");
        restored=next.Resolve(new Dictionary<uint,int>{{11,1}},snapshot);Need(restored.ContainsKey(3)&&!restored.ContainsKey(1),"inactive tab was unavailable after reconnect");
        Console.WriteLine("RECOVERY_PRUNED_AUTO_VISIBILITY_ECHO_AND_INACTIVE_TAB_REGRESSION_PASS");
    }
    static void QueryIntentBounds()
    {
        var intents=new RecoveryQueryIntents();var c=JObject.Parse("{name:'points',hz:7}");
        intents.Set("original","class_rate","","",c);c["hz"]=30;
        Need((int)intents.ForStore("original")[0].Controls["hz"]! ==7,"user intent aliased mutable caller state");
        var read=intents.ForStore("original")[0].Controls;read["hz"]=20;
        Need((int)intents.ForStore("original")[0].Controls["hz"]! ==7&&intents.ForStore("other").Count==0,"intent source isolation failed");
        try{intents.Set("original","writeback","/robot","",new JObject());throw new Exception("writeback accepted");}catch(ArgumentException){}
        for(int i=1;i<128;i++)intents.Set("original","entity_rate","/source"+i,"",JObject.Parse("{class:'points',hz:7}"));
        try{intents.Set("original","entity_rate","/overflow","",JObject.Parse("{class:'points',hz:7}"));throw new Exception("unbounded query admission");}catch(InvalidOperationException){}
        var mixed=new RecoveryQueryIntents();mixed.Set("original","entity_rate","/mixed","",JObject.Parse("{class:'points',hz:7}"));mixed.Set("original","entity_rate","/mixed","",JObject.Parse("{class:'meshes',hz:9}"));mixed.Set("original","class_rate","","",JObject.Parse("{name:'points',hz:7}"));mixed.Set("original","class_rate","","",JObject.Parse("{name:'meshes',hz:9}"));Need(mixed.Count==4,"mixed-archetype and class intents overwrote one another");
        intents.Set("new-original","class_rate","","",JObject.Parse("{name:'points',hz:7}"));Need(intents.Count==1,"source switch retained other source intents");
    }
    static async Task OriginalSourceFailures()
    {
        foreach(bool missing in new[]{true,false}) {
            var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
            using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var host=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await Read(ws,deadline.Token);await Send(ws,JObject.Parse("{type:'hello',minor:1,extensions:[],time_sync:{ts_client:0,ts_server:0}}"),deadline.Token);
                await Send(ws,new JObject{["type"]="recordings",["recordings"]=new JArray(new JObject{["store_id"]=missing?"other":"original",["name"]="Source",["source"]="file",["state"]="ready"})},deadline.Token);
                if(!missing)await Send(ws,JObject.Parse("{type:'recording',store_id:'original',timelines:[{name:'frame',time_type:'sequence',range:[50,100]}]}"),deadline.Token);
                try{Need(await Read(ws,deadline.Token)==null,"unavailable source/history sent a replacement seek");}catch(WebSocketException){}
            });
            using var recovery=new TransportRecovery(Options());await recovery.RunAsync(async attempt=>{
                using var session=new RerunXRSession();attempt.RequireSourceRestore();var source=new SourceResume(new ReplayResumePoint("original","frame",19,"paused",1));
                await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"not-persisted",attempt.Cancellation);
                for(;;){var type=await session.ReceiveAsync(attempt.Cancellation);if(type=="hello")attempt.HelloReceived();await source.ObserveAsync(session,type,attempt.Cancellation);}
            },deadline.Token);await host;
            Need(recovery.Phase==RecoveryPhase.SourceUnavailable&&recovery.Attempts==1,"missing original/history was silently replaced or retried");
        }
    }
    static async Task PlayingAcknowledgment()
    {
        var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();int port=((IPEndPoint)reserve.LocalEndpoint).Port;reserve.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var host=Task.Run(async()=>{using var ws=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;await Read(ws,deadline.Token);
            await Send(ws,JObject.Parse("{type:'hello',minor:1,extensions:[],time_sync:{ts_client:0,ts_server:0}}"),deadline.Token);
            await Send(ws,JObject.Parse("{type:'recordings',recordings:[{store_id:'original',name:'Source',source:'file',state:'ready'}]}"),deadline.Token);
            await Send(ws,JObject.Parse("{type:'recording',store_id:'original',timelines:[{name:'frame',time_type:'sequence',range:[0,100]}]}"),deadline.Token);
            Need((string?)(await Read(ws,deadline.Token))?["mode"]=="paused","play intent resumed before correct source presentation");
            await Send(ws,JObject.Parse("{type:'time',timeline:'frame',t:19,mode:'paused',speed:0.5,ts_server:0}"),deadline.Token);await Send(ws,JObject.Parse("{type:'scene',timeline:'frame',t:19,entities:[]}"),deadline.Token);
            var play=await Read(ws,deadline.Token);Need((string?)play?["mode"]=="playing"&&(long?)play?["t"]==19&&(double?)play?["speed"]==.5,"playing restoration lost source anchor/speed");
            await Task.Delay(30,deadline.Token);await Send(ws,JObject.Parse("{type:'time',timeline:'frame',t:19,mode:'playing',speed:0.5,ts_server:0}"),deadline.Token);
            try{await Read(ws,deadline.Token);}catch(WebSocketException){}
        });
        using var session=new RerunXRSession();var source=new SourceResume(new ReplayResumePoint("original","frame",19,"playing",.5));await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"memory-only",deadline.Token);
        while(!source.Completed){var type=await session.ReceiveAsync(deadline.Token);await source.ObserveAsync(session,type,deadline.Token);if(source.SceneAccepted&&!source.Completed){await source.FinishAsync(session,deadline.Token);if(type=="scene")Need(!source.Completed,"send completion was confused with authoritative playback acknowledgment");}}
        session.Dispose();await host;
    }
    static async Task<JObject?> Read(WebSocket socket,CancellationToken cancellation)
    {
        using var memory=new MemoryStream();var bytes=new byte[4096];WebSocketReceiveResult result;
        do {result=await socket.ReceiveAsync(bytes,cancellation);if(result.MessageType==WebSocketMessageType.Close)return null;memory.Write(bytes,0,result.Count);}while(!result.EndOfMessage);
        return JObject.Parse(Encoding.UTF8.GetString(memory.ToArray()));
    }
    static Task Send(WebSocket socket,JObject message,CancellationToken token)=>socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message.ToString(Formatting.None)+"\n")),WebSocketMessageType.Text,true,token);
    static async Task RealSocketFlow()
    {
        using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const string original="recording/actual-namespace/original-id";
        var point=new ReplayResumePoint(original,"frame",19,"paused",.5);
        int completed=0,active=0,maximum=0,requests=0;var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host=Task.Run(async()=>{
            for(int connection=0;connection<3;connection++) {

                using var socket=(await(await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
                if(connection==0) {try{Need((string?)(await Read(socket,deadline.Token))?["type"]=="hello_request","missing original hello");await Read(socket,deadline.Token);}catch(WebSocketException){}continue;}
                Need((string?)(await Read(socket,deadline.Token))?["type"]=="hello_request","missing original hello");
                await Send(socket,JObject.Parse("{type:'hello',minor:1,extensions:[],time_sync:{ts_client:0,ts_server:0}}"),deadline.Token);
                await Send(socket,new JObject{["type"]="recordings",["recordings"]=new JArray(new JObject{["store_id"]=original,["name"]="Original",["source"]="file",["state"]="ready"},new JObject{["store_id"]="recording/other-namespace/original-id",["name"]="Do not choose by UUID suffix",["source"]="file",["state"]="ready"})},deadline.Token);
                var choice=await Read(socket,deadline.Token);Need((string?)choice?["type"]=="recording_request"&&(string?)choice?["store_id"]==original,"resume changed original StoreID");requests++;
                await Send(socket,new JObject{["type"]="recording",["store_id"]=original,["timelines"]=JArray.Parse("[{name:'frame',time_type:'sequence',range:[0,100]}]")},deadline.Token);
                var seek=await Read(socket,deadline.Token);Need((string?)seek?["type"]=="time_request"&&(string?)seek?["timeline"]=="frame"&&(long?)seek?["t"]==19&&(string?)seek?["mode"]=="paused"&&(double?)seek?["speed"]==.5,"resume changed cursor/mode/speed");requests++;
                await Send(socket,JObject.Parse("{type:'time',timeline:'frame',t:19,mode:'paused',speed:0.5,ts_server:0}"),deadline.Token);
                await Send(socket,JObject.Parse("{type:'scene',timeline:'frame',t:19,entities:[]}"),deadline.Token);
                if(connection==1){await Until(()=>Volatile.Read(ref completed)>=1);await socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable,"owned transport restart",deadline.Token);}
                else await finished.Task;
            }
        });
        var transportOptions=Options();transportOptions.HelloTimeout=TimeSpan.FromMilliseconds(500);
        using var recovery=new TransportRecovery(transportOptions);
        var client=recovery.RunAsync(async attempt=>{
            int simultaneous=Interlocked.Increment(ref active);maximum=Math.Max(maximum,simultaneous);
            using var session=new RerunXRSession();var resume=new SourceResume(point);attempt.RequireSourceRestore();
            try {
                await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"memory-only-regression",attempt.Cancellation);attempt.TransportConnected();
                while(attempt.IsCurrent) {
                    var receive=session.ReceiveAsync(attempt.Cancellation);
                    if(await Task.WhenAny(receive,host)==host)await host;
                    string type=await receive;
                    if(!attempt.IsCurrent)return;
                    if(type=="hello")attempt.HelloReceived();
                    await resume.ObserveAsync(session,type,attempt.Cancellation);
                    if(resume.SceneAccepted&&!resume.Completed){await resume.FinishAsync(session,attempt.Cancellation);attempt.PresentationRestored();int count=Interlocked.Increment(ref completed);Need(session.RecordingBrowser.CurrentStore==original,"source browser did not gate original source");if(count==2)finished.TrySetResult(true);}
                }
            }finally{Interlocked.Decrement(ref active);}
        },deadline.Token);
        var winner=await Task.WhenAny(finished.Task,client,host,Task.Delay(TimeSpan.FromSeconds(9)));
        if(!finished.Task.IsCompletedSuccessfully){recovery.Cancel();if(host.IsFaulted)await host;throw new Exception("Real recovery did not complete: "+recovery.Phase+" / completed="+completed+" attempts="+recovery.Attempts+" requests="+requests+" failure="+recovery.LastFailure);}
        recovery.Cancel();await client;await host;
        Need(recovery.HelloTimeouts==1&&recovery.Attempts==3&&maximum==1&&active==0&&completed==2&&requests==4,"socket timeout/restart/concurrency accounting differs");
        Console.WriteLine("Actual WebSocket no-hello/drop/retry/cancel + two exact source/cursor/speed restores; no command replay PASS");
    }
}
