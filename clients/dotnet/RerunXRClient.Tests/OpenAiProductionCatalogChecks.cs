using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

// Assemble the same five production registrars and two reference tools as AssistantAgentBridge.
// Actions are never executed by this admission check. The explicit live check asks only xr_context.
static class OpenAiProductionCatalogChecks
{
    sealed class Actions:IAssistantQueryClient,IAssistantPresentationActions,IAssistantNarrationActions,IAssistantAppActions,IAssistantWorkspaceActions
    {
        public Task<JToken> QueryAsync(AssistantStamp stamp,string? recording,string operation,JObject args,AssistantRecordingFacts? facts,CancellationToken ct)=>throw new InvalidOperationException("Unexpected live query");
        public Task<PresentationReceipt> ExecuteAsync(AssistantToolContext context,AssistantPresentationRequest request,CancellationToken ct)=>throw new NotSupportedException("Unity rendering is unavailable in host qualification");
        public Task<AssistantNarrationReceipt> NarrateAsync(AssistantToolContext context,AssistantNarrationRequest request,CancellationToken ct)=>throw new NotSupportedException("Unity narration is unavailable in host qualification");
        public JObject Information(string topic)=>throw new NotSupportedException("Unity application state is unavailable in this host source-question qualification");
        public Task<JToken> MenuAsync(AssistantToolContext context,string page,string? hostId,CancellationToken ct)=>throw new InvalidOperationException("Unexpected live menu");
        public Task<JToken> PanelAsync(AssistantToolContext context,string panelId,bool visible,CancellationToken ct)=>throw new InvalidOperationException("Unexpected live panel");
        public Task<JToken> RecordingAsync(AssistantToolContext context,string action,string? recordingId,CancellationToken ct)=>throw new InvalidOperationException("Unexpected live recording");
        public JObject State()=>throw new InvalidOperationException("Unexpected live workspace");
        public Task<JToken> ExecuteAsync(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken ct)=>throw new InvalidOperationException("Unexpected live workspace action");
    }
    public static AssistantToolCatalog Create(IAssistantQueryClient? queries=null,string? recordingId=null)
    {
        var actions=new Actions();var tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(queries??actions,()=>recordingId);
        AssistantPresentationTools.Register(tools,actions);AssistantNarrationTools.Register(tools,actions);AssistantAppTools.Register(tools,actions);AssistantWorkspaceTools.Register(tools,actions);
        tools.Register("xr_resolve_reference","Resolve a displayed number, color or name from the last acknowledged highlight group. Ask a short clarification when ambiguous.",AssistantToolCatalog.ObjectSchema(("alias",AssistantToolCatalog.StringSchema(256))),(_,_,_)=>throw new InvalidOperationException("Unexpected live reference"));
        tools.Register("xr_reference_times","Read registered seek references for the frozen utterance frame and original speech. Model-supplied times are not accepted.",AssistantToolCatalog.ObjectSchema(),(_,_,_)=>throw new InvalidOperationException("Unexpected live seek reference"));
        return tools;
    }
    sealed class GatewayHandler:HttpMessageHandler
    {
        public int Tools;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var body=JObject.Parse(await request.Content!.ReadAsStringAsync(ct));Tools=((JArray)body["tools"]!).Count;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(new JObject{["context"]=body["context"]!.DeepClone(),["response"]=new JObject{["output"]=new JArray()}}.ToString())};
        }
    }
    public static async Task Check()
    {
        var tools=Create();var input=new JArray(new JObject{["role"]="user",["content"]="Hello"});
        if(tools.Count<=32)throw new Exception("Production catalog no longer exercises the old rejection bound");
        var request=OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,tools.Definitions);
        if(((JArray)request["tools"]!).Count!=tools.Count)throw new Exception("Production catalog lost tools");
        var maximum=new JArray(Enumerable.Range(0,AssistantToolCatalog.MaximumTools).Select(i=>new JObject{["type"]="function",["name"]="xr_bound_"+i}));
        OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,maximum);maximum.Add(new JObject{["type"]="function",["name"]="xr_excess"});
        try{OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,maximum);throw new Exception("Tool bound ignored");}catch(ArgumentException){}
        using var handler=new GatewayHandler();using var http=new HttpClient(handler);using var gateway=new AssistantServiceClient(http,new Uri("http://host.example/"));
        await gateway.CompleteAsync(new AssistantStamp(1,2,3,4),input,tools.Definitions,default);
        if(handler.Tools!=tools.Count)throw new Exception("Gateway rejected or lost production tools");
        try{await gateway.CompleteAsync(default,input,maximum,default);throw new Exception("Gateway tool bound ignored");}catch(ArgumentException){}
        Console.WriteLine("PRODUCTION_CATALOG_PASS tools="+tools.Count+" maximum="+AssistantToolCatalog.MaximumTools);
    }
    sealed class TrackedModel:IAssistantModelClient
    {
        readonly IAssistantModelClient inner;public int Calls;public bool ContextCalled;public bool AllowAllTools;public int MaximumCalls=3;public readonly List<string> Tools=new();
        public TrackedModel(IAssistantModelClient inner){this.inner=inner;}
        public async Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken ct)
        {
            if(++Calls>MaximumCalls)throw new InvalidOperationException("Production catalog live round budget exceeded");
            var response=await inner.CompleteAsync(stamp,input,tools,ct);
            foreach(var call in ((JArray)response["output"]!).OfType<JObject>().Where(item=>(string?)item["type"]=="function_call"))
            {string name=(string)call["name"]!;Tools.Add(name);if(name!="xr_context"&&!AllowAllTools)throw new InvalidOperationException("Unexpected live tool requested");if(name=="xr_context")ContextCalled=true;}
            return response;
        }
    }
    public static async Task Live(string output)
    {
        var report=new JObject{["scope"]="Live production Responses transport with full registered catalog and owner coordinator/tool loop; no headset claim",["result"]="failed",["credentials_recorded"]=false};
        try{
            string keyPath=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            using var provider=new OpenAiAssistantModelClient(File.ReadAllText(keyPath).Trim());var tracked=new TrackedModel(provider);var tools=Create();report["catalog_tools"]=tools.Count;
            var coordinator=new AssistantCoordinator();var stamp=coordinator.BeginListening();if(!coordinator.TryTranscriptReady(stamp))throw new Exception("Transcript admission failed");
            string marker="catalog_"+Guid.NewGuid().ToString("N");using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
            string answer=await new AssistantModelTurnLoop(tracked,tools,maximumRoundTrips:3).RunAsync(coordinator,stamp,"Use xr_context exactly once to inspect the current application state. Then reply with exactly: "+marker+". This is a connection qualification. Do not invoke any other tools.",null,deadline.Token);
            if(!tracked.ContextCalled||!answer.Contains(marker)||coordinator.State.ModelPending)throw new Exception("Production tool loop evidence missing");
            report["result"]="passed";report["provider_calls"]=tracked.Calls;report["xr_context_executed"]=true;report["answer_marker_preserved"]=true;report["model_settled"]=true;
        }catch(AssistantProviderException error){report["reason"]=error.Code;}catch(Exception error){report["reason"]=error.GetType().Name;}
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,report.ToString());Console.WriteLine(report.ToString());if((string?)report["result"]!="passed")throw new Exception("Production catalog live check failed");
    }
    sealed class SourceQueries:IAssistantQueryClient
    {
        readonly IAssistantQueryClient inner;public readonly List<string> Operations=new();
        public SourceQueries(IAssistantQueryClient inner){this.inner=inner;}
        public async Task<JToken> QueryAsync(AssistantStamp stamp,string? recordingId,string operation,JObject args,AssistantRecordingFacts? facts,CancellationToken ct)
        {var result=await inner.QueryAsync(stamp,recordingId,operation,args,facts,ct);Operations.Add(operation);return result;}
    }
    public static async Task QuestionLive(string resources,string output,string example="go2-moving")
    {
        var report=new JObject{["scope"]="Exact normal question with full production catalog, real bundled source knowledge and coordinator/model loop on host; Unity rendering and microphone excluded",["question"]="What am I seeing here?",["result"]="failed",["credentials_recorded"]=false};
        try{
            var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
            var local=new AssistantLocalQueryClient(registry,(resource,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json")));});
            var recording=local.Recordings.Single(entry=>entry.Resource.EndsWith("/"+example,StringComparison.Ordinal));
            var original=JObject.Parse(File.ReadAllText(Path.Combine(resources,example+".json")));var clock=(JObject)original["catalog"]!["timelines"]![0]!;
            var facts=new AssistantRecordingFacts(recording.StoreId,(string)clock["name"]!,long.Parse((string)clock["range"]![0]!,System.Globalization.CultureInfo.InvariantCulture),recording.SourceSha256,recording.PlaybackSha256,recording.SemanticSha256);
            var coordinator=new AssistantCoordinator();coordinator.OpenSource(1,facts);var stamp=coordinator.BeginListening();if(!coordinator.TryTranscriptReady(stamp))throw new Exception("Transcript admission failed");
            string keyPath=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            using var provider=new OpenAiAssistantModelClient(File.ReadAllText(keyPath).Trim());var tracked=new TrackedModel(provider){AllowAllTools=true,MaximumCalls=6};var queries=new SourceQueries(local);var tools=Create(queries,recording.RecordingId);
            report["catalog_tools"]=tools.Count;report["source_sha256"]=recording.SourceSha256;report["example_id"]=example;
            var overview=await queries.QueryAsync(stamp,recording.RecordingId,"overview",new JObject(),facts,CancellationToken.None);
            report["preloaded_verified_overview"]=true;report["overview_bytes"]=System.Text.Encoding.UTF8.GetByteCount(overview.ToString(Newtonsoft.Json.Formatting.None));
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var loop=new AssistantModelTurnLoop(tracked,tools,maximumRoundTrips:6,applicationFacts:()=>new JObject{["response_language"]="en",["conversation"]=new JArray(),["recommended_recording_id"]=null,["opening_recording_id"]=null,["last_open"]=null,["recording_overview"]=overview.DeepClone(),["active_recording"]=new JObject{["id"]=example,["title"]=example,["ready"]=true},["workspace_presentation"]=new JObject{["host_qualification"]=true,["renderer_visibility_observed"]=false},["compound_open_policy"]="Opening replaces the active source and retires the old turn. Ask the follow-up question after the new recording opens; old-source visualization actions never continue."});
            string answer=await loop.RunAsync(coordinator,stamp,"What am I seeing here?",null,deadline.Token);
            report["elapsed_model_seconds"]=elapsed.Elapsed.TotalSeconds;report["provider_calls"]=tracked.Calls;report["requested_tools"]=new JArray(tracked.Tools);report["successful_source_queries"]=new JArray(queries.Operations);report["answer"]=answer;report["model_settled"]=!coordinator.State.ModelPending;report["presentation_receipts_claimed"]=false;
            if(queries.Operations.Count==0||string.IsNullOrWhiteSpace(answer)||coordinator.State.ModelPending)throw new Exception("Source-grounded normal answer missing");
            report["result"]="passed";
        }catch(AssistantProviderException error){report["reason"]=error.Code;}catch(Exception error){report["reason"]=error.GetType().Name;}
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,report.ToString());Console.WriteLine(report.ToString());if((string?)report["result"]!="passed")throw new Exception("Production source question live check failed");
    }

}
