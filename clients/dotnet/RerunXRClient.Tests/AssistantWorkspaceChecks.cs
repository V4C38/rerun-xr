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
        Console.WriteLine("ASSISTANT_WORKSPACE_PASS assertions="+checks+" source-fenced=true invalid-inputs=rejected floor-anchor=preserved");
    }
}
