using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class AssistantWorkspaceChecks
{
    sealed class Workspace:IAssistantWorkspaceActions
    {
        public readonly List<AssistantWorkspaceRequest> Requests=new();
        public JObject State()=>new(){["ready"]=false,["pin_available"]=false};
        public Task<JToken> ExecuteAsync(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken ct){ct.ThrowIfCancellationRequested();Requests.Add(request);return Task.FromResult<JToken>(new JObject{["presented"]=true});}
    }
    public static async Task Run(){
        int checks=0;void Need(bool value,string name){checks++;if(!value)throw new Exception("Workspace assistant: "+name);}
        var workspace=new Workspace();var tools=new AssistantToolCatalog();AssistantWorkspaceTools.Register(tools,workspace);
        var coordinator=new AssistantCoordinator();coordinator.OpenSource(1,null);var stamp=coordinator.BeginListening();coordinator.TryTranscriptReady(stamp);
        Task<AssistantToolResult> Invoke(string tool,JObject args)=>tools.ExecuteAsync(coordinator,stamp,tool,args,default);
        Need((await Invoke("xr_workspace_state",new JObject())).Succeeded,"state unavailable without a recording");
        var scale=new JObject{["target"]="data",["mode"]="factor",["value"]=2};
        Need((await Invoke("xr_workspace_scale",scale)).Succeeded,"scale tool did not dispatch");
        var first=workspace.Requests.Single();Need(first.Operation==AssistantWorkspaceOperation.Scale&&first.Target=="data"&&first.Relative&&first.Value==2,"factor request changed at dispatch");
        scale["mode"]="absolute";scale["value"]=double.Epsilon;
        Need((await Invoke("xr_workspace_scale",scale)).Succeeded&&workspace.Requests.Last().Value==double.Epsilon&&!workspace.Requests.Last().Relative,"positive scale was schema-clamped");
        foreach(var value in new[]{0d,-1d,double.NaN,double.PositiveInfinity,double.NegativeInfinity}){var invalid=new JObject{["target"]="data",["mode"]="absolute",["value"]=value};Need(!(await Invoke("xr_workspace_scale",invalid)).Succeeded,"invalid scale admitted: "+value);}
        scale["value"]=2;scale["target"]="physical_robot";Need(!(await Invoke("xr_workspace_scale",scale)).Succeeded,"untrusted target admitted");
        var move=new JObject{["target"]="circle",["right_m"]=.25,["up_m"]=-.1,["forward_m"]=.2};
        Need((await Invoke("xr_workspace_move",move)).Succeeded,"circle move did not dispatch");
        var last=workspace.Requests.Last();Need(last.Operation==AssistantWorkspaceOperation.Move&&last.Right==.25&&last.Up==-.1&&last.Forward==.2,"move axes/units changed");
        move["target"]="data";Need(!(await Invoke("xr_workspace_move",move)).Succeeded,"data move broke floor anchoring");move["up_m"]=0;
        Need((await Invoke("xr_workspace_move",move)).Succeeded,"horizontal data move rejected");
        Need((await Invoke("xr_workspace_pin",new JObject{["pinned"]=true})).Succeeded&&workspace.Requests.Last().Pinned,"PIN tool not routed");
        int before=workspace.Requests.Count;coordinator.OpenSource(2,null);
        Need((await Invoke("xr_workspace_pin",new JObject{["pinned"]=false})).Superseded&&workspace.Requests.Count==before,"stale source mutated workspace");
        using(var canceled=new CancellationTokenSource()){canceled.Cancel();bool stopped=false;try{await tools.ExecuteAsync(coordinator,coordinator.Stamp,"xr_workspace_pin",new JObject{["pinned"]=true},canceled.Token);}catch(OperationCanceledException){stopped=true;}Need(stopped&&workspace.Requests.Count==before,"Canceled command mutated workspace");}
        Need(AssistantModelPolicy.Instructions.Contains("xr_workspace_scale")&&AssistantModelPolicy.Instructions.Contains("xr_workspace_move")&&AssistantModelPolicy.Instructions.Contains("xr_workspace_pin")&&AssistantModelPolicy.Instructions.Contains("xr_recording_guide"),"model policy hides installed capabilities");
        await ExecutionChecks(Need);
        Console.WriteLine("ASSISTANT_WORKSPACE_PASS assertions="+checks+" source-fenced=true invalid-inputs=rejected floor-anchor=preserved");
    }
    sealed class Update:IAssistantWorkspaceUpdate
    {
        public bool Current=true,Admitted=true,Settled=true,Content=true;public int Applies;
        public bool IsCurrent=>Current;public bool PresentationAdmitted=>Admitted;public bool TransformSettled=>Settled;public bool SourceContentPresented=>Content;
        public void Apply(){Applies++;}
        public JObject Evidence()=>new(){["backend"]="explicit presentation fixture"};
    }
    sealed class ExecutingWorkspace:IAssistantWorkspaceActions
    {
        public Update Update=new();public bool ManualWait;Func<bool>? ready,current;TaskCompletionSource<bool>? completion;
        public JObject State()=>new(){["ready"]=true};
        async Task<bool> Wait(Func<bool> ready,Func<bool> current,CancellationToken cancellation){
            if(!ManualWait)return current()&&ready();this.ready=ready;this.current=current;
            completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);using var registration=cancellation.Register(()=>completion.TrySetCanceled(cancellation));return await completion.Task;
        }
        public void Complete()=>completion!.TrySetResult(current!()&&ready!());
        public Task<JToken> ExecuteAsync(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken cancellation)=>AssistantWorkspaceExecution.RunAsync(context,()=>{
            if(request.Target=="circle"&&request.Operation==AssistantWorkspaceOperation.Scale&&request.Value>2.5||request.Value>float.MaxValue)throw new ArgumentException("Explicit fixture validation rejection");return Update;
        },Wait,cancellation);
    }
    sealed class RecoveringModel:IAssistantModelClient
    {
        int round;readonly Action<bool,string> need;readonly AssistantCoordinator coordinator;
        public RecoveringModel(Action<bool,string> need,AssistantCoordinator coordinator){this.need=need;this.coordinator=coordinator;}
        public Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken cancellation){
            if(round==1)need(coordinator.State.LastError==null&&input.OfType<JObject>().Any(row=>(string?)row["type"]=="function_call_output"&&((string?)row["output"])?.Contains("invalid_arguments")==true),"Rejected workspace update did not return recoverable tool evidence to model");
            JObject response=round<2?new(){["output"]=new JArray(new JObject{["type"]="function_call",["call_id"]="workspace-recovery-"+round,["name"]="xr_workspace_scale",["arguments"]=new JObject{["target"]="circle",["mode"]="absolute",["value"]=round==0?3:2}.ToString(Newtonsoft.Json.Formatting.None)})}:new(){["output"]=new JArray(new JObject{["type"]="message",["content"]=new JArray(new JObject{["type"]="output_text",["text"]="The circle is now within its supported size."})})};round++;return Task.FromResult(response);
        }
    }
    static async Task ExecutionChecks(Action<bool,string> Need){
        (AssistantCoordinator Coordinator,AssistantStamp Stamp,AssistantToolCatalog Tools,ExecutingWorkspace Backend) Setup(){var c=new AssistantCoordinator();c.OpenSource(1,null);var stamp=c.BeginListening();c.TryTranscriptReady(stamp);var b=new ExecutingWorkspace();var t=new AssistantToolCatalog();AssistantWorkspaceTools.Register(t,b);return(c,stamp,t,b);}
        var args=new JObject{["target"]="data",["mode"]="factor",["value"]=2};
        foreach(string interruption in new[]{"hide","source-request","caller-cancel"}){
            var fixture=Setup();fixture.Backend.ManualWait=true;using var cancellation=new CancellationTokenSource();
            var pending=fixture.Tools.ExecuteAsync(fixture.Coordinator,fixture.Stamp,"xr_workspace_scale",args,cancellation.Token);
            Need(!pending.IsCompleted&&fixture.Backend.Update.Applies==1,"Workspace fixture did not await actual acknowledgement");
            if(interruption=="hide")fixture.Backend.Update.Admitted=false;else if(interruption=="source-request")fixture.Backend.Update.Current=false;else cancellation.Cancel();
            if(interruption!="caller-cancel")fixture.Backend.Complete();bool canceled=false;try{await pending;}catch(OperationCanceledException){canceled=true;}
            Need(canceled&&fixture.Coordinator.State.Actions.Values.Single().Status==PresentationStatus.Canceled&&fixture.Coordinator.State.LastError==null,"Hidden/superseded/canceled workspace acknowledged presentation: "+interruption);
        }
        var clipped=Setup();clipped.Backend.Update.Content=false;var applied=await clipped.Tools.ExecuteAsync(clipped.Coordinator,clipped.Stamp,"xr_workspace_scale",args,default);
        Need(applied.Succeeded&&(string?)applied.Content["status"]=="Applied"&&(bool?)applied.Content["presented"]==false&&(bool?)applied.Content["evidence"]?["transform_settled"]==true&&(bool?)applied.Content["evidence"]?["source_content_presented"]==false&&clipped.Coordinator.State.LastError==null,"Settled transform fabricated visible source evidence or poisoned turn");
        var timeout=Setup();timeout.Backend.Update.Settled=false;var unsettled=await timeout.Tools.ExecuteAsync(timeout.Coordinator,timeout.Stamp,"xr_workspace_scale",args,default);
        Need(unsettled.Succeeded&&(string?)unsettled.Content["status"]=="Applied"&&(bool?)unsettled.Content["evidence"]?["transform_settled"]==false&&timeout.Coordinator.State.LastError==null,"Unsettled applied transform fabricated presentation or aborted recovery");
        var visible=Setup();var shown=await visible.Tools.ExecuteAsync(visible.Coordinator,visible.Stamp,"xr_workspace_scale",args,default);Need(shown.Succeeded&&(string?)shown.Content["status"]=="Presented"&&(bool?)shown.Content["presented"]==true,"Verified settled source content did not acknowledge presentation");
        var rejected=Setup();var invalid=await rejected.Tools.ExecuteAsync(rejected.Coordinator,rejected.Stamp,"xr_workspace_scale",new JObject{["target"]="data",["mode"]="absolute",["value"]=double.MaxValue},default);
        Need(!invalid.Succeeded&&rejected.Coordinator.State.Actions.Count==0&&rejected.Coordinator.State.Stamp.Equals(rejected.Stamp)&&rejected.Coordinator.State.LastError==null&&rejected.Backend.Update.Applies==0,"Validation rejection registered action/focus or mutated workspace");
        var recovery=Setup();var loop=new AssistantModelTurnLoop(new RecoveringModel(Need,recovery.Coordinator),recovery.Tools);string answer=await loop.RunAsync(recovery.Coordinator,recovery.Stamp,"Make the circle bigger, within its supported limit.",null,default);
        Need(answer.Contains("supported size")&&recovery.Backend.Update.Applies==1&&recovery.Coordinator.State.LastError==null,"Model could not recover from invalid workspace update within same turn");
    }

}
