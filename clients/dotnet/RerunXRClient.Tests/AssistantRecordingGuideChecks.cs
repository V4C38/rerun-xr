using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class AssistantRecordingGuideChecks
{
    static void Need(bool value,string message){if(!value)throw new Exception("Recording exploration guide: "+message);}
    public static async Task Run(string resources)
    {
        var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
        var client=new AssistantLocalQueryClient(registry,(resource,cancellation)=>Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json"))));
        int topics=0,queries=0,plots=0;
        foreach(var entry in client.Recordings)
        {
            var original=JObject.Parse(File.ReadAllText(Path.Combine(resources,entry.Resource.Split('/').Last()+".json")));
            var clock=(JObject)original["catalog"]!["timelines"]![0]!;
            var facts=new AssistantRecordingFacts(entry.StoreId,(string)clock["name"]!,long.Parse((string)clock["range"]![0]!),entry.SourceSha256,entry.PlaybackSha256,entry.SemanticSha256);
            var guide=await client.QueryAsync(new AssistantStamp(1,1,1,1),entry.RecordingId,"exploration_guide",new JObject(),facts,CancellationToken.None);
            facts.ValidateResultBinding(guide);
            var rows=(JArray)guide["topics"]!;Need(rows.Count>=2,"fewer than two actual source topics for "+entry.Resource);
            var known=((JArray)original["catalog"]!["entities"]!).Select(row=>(string)row["ref"]!).ToHashSet();
            foreach(var topic in rows.OfType<JObject>())
            {
                Need(((JArray)topic["evidence_refs"]!).Count>0&&((JArray)topic["evidence_refs"]!).All(reference=>known.Contains((string)reference!)),"invented source reference");
                Need(!string.IsNullOrWhiteSpace((string?)topic["question_en"])&&!string.IsNullOrWhiteSpace((string?)topic["question_zh"])&&!string.IsNullOrWhiteSpace((string?)topic["interpretation_limit"]),"missing accessible narration or interpretation limit");
                foreach(var query in ((JArray)topic["queries"]!).OfType<JObject>())
                {
                    string tool=(string)query["tool"]!;var args=(JObject)query["arguments"]!;string operation=tool=="xr_inspect"?"inspect":tool=="xr_query_measurements"?"query_measurements":"analyze";
                    if(operation=="analyze")args=new JObject{["spec"]=new JObject(args.Properties().Where(p=>p.Value.Type!=JTokenType.Null).Select(p=>new JProperty(p.Name,p.Value.DeepClone()))){["operation"]="scalar_statistics"}};
                    else args=new JObject(args.Properties().Where(p=>p.Value.Type!=JTokenType.Null).Select(p=>new JProperty(p.Name,p.Value.DeepClone())));
                    var result=await client.QueryAsync(new AssistantStamp(1,1,1,1),entry.RecordingId,operation,args,facts,CancellationToken.None);queries++;
                    if(operation=="query_measurements")Need(((JArray)result["rows"]!).Count>0,"recommended measurement has no rows");
                    if(operation=="analyze")Need((int)result["count"]!>0,"recommended analysis has no finite scalar observations");
                    if(tool=="xr_query_measurements"&&((JArray)topic["visualizations"]!).Any(v=>(string?)v["stream_ref"]==(string?)query["arguments"]!["stream_ref"]))
                    {
                        var artifacts=new AssistantArtifactRegistry();var captured=artifacts.Capture(tool,result,facts);Need(artifacts.TryGet((string)captured["artifact_ref"]!,out var artifact),"plot handle unavailable");
                        var projection=AssistantPlotProjection.Create(artifact!,facts);Need(projection.Points.Count>0,"suggested plot cannot render");plots++;
                    }
                }
                topics++;
            }
            Console.WriteLine("GUIDE "+(string)guide["example_id"]!+" topics="+rows.Count);
        }
        Need(client.Recordings.Count==6&&plots>=3,"six recording/real plot coverage missing");
        Console.WriteLine($"ASSISTANT_RECORDING_GUIDES_PASS recordings=6 topics={topics} executed_source_queries={queries} renderable_original_plots={plots}");
    }
    sealed class VisibilityActions:IAssistantPresentationActions
    {
        internal int Calls;
        public Task<PresentationReceipt> ExecuteAsync(AssistantToolContext context,AssistantPresentationRequest request,CancellationToken cancellation)
        {
            Need(request.Kind==AssistantPresentationKind.SetSourceVisibility&&request.Reference=="entity:verified-source"&&request.Visible.HasValue,"visibility dispatch lost source handle or desired state");
            Need(context.TryRegisterAction(request.ActionId),"visibility action was not admitted");Calls++;
            // Merely applying the browser filter in a closed menu is not rendered content.
            return Task.FromResult(new PresentationReceipt(request.ActionId,context.Stamp,PresentationStatus.Applied,evidence:new JObject{["visibility_applied"]=true,["source_content_presented"]=false}));
        }
    }
    static async Task SourceVisibilityContracts()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,new AssistantRecordingFacts("visibility-store","frame",0,new string('1',64),new string('2',64)));
        var actions=new VisibilityActions();var tools=new AssistantToolCatalog();AssistantPresentationTools.Register(tools,actions);
        foreach(bool visible in new[]{false,true})
        {
            var result=await tools.ExecuteAsync(app,app.Stamp,"xr_set_source_visibility",new JObject{["ref"]="entity:verified-source",["visible"]=visible},default);
            Need(result.Succeeded&&(bool?)result.Content["presented"]==false&&(string?)result.Content["status"]=="Applied"&&(bool?)result.Content["evidence"]?["visibility_applied"]==true,"applied filter falsely claimed visible data");
        }
        Need(actions.Calls==2,"show/hide requests were not routed");
        Need(app.State.Actions.Values.All(action=>action.Terminal)&&app.Phase==AssistantPhase.Idle&&app.State.LastError==null,"Applied visibility leaked pending action/error state");
        var applied=app.State.Actions.Values.Last();
        Need(!app.TryStartSpeech(app.Stamp,new NarrationCue("unshown-source","This source is visible.",NarrationSource.AgentResponse,requiredActionId:applied.ActionId)),"Applied filter was admitted as a visual narration prerequisite");
        var stamp=app.Stamp;
        Need(!(await tools.ExecuteAsync(app,stamp,"xr_set_source_visibility",new JObject{["ref"]="entity:verified-source",["visible"]="yes"},default)).Succeeded&&actions.Calls==2,"non-boolean visibility reached application");
        Need(!(await tools.ExecuteAsync(app,stamp,"xr_set_source_visibility",new JObject{["ref"]="entity:verified-source",["visible"]=true,["entity_idx"]=45},default)).Succeeded&&actions.Calls==2,"raw entity override reached application");
        for(int index=0;index<130;index++)Need((await tools.ExecuteAsync(app,app.Stamp,"xr_set_source_visibility",new JObject{["ref"]="entity:verified-source",["visible"]=true},default)).Succeeded,"terminal visibility actions were not evicted");
        Need(app.State.Actions.Count<=128&&app.State.Actions.Values.All(action=>action.Terminal)&&app.Phase==AssistantPhase.Idle,"Applied receipt leaked actions beyond the shared bound");
        int beforeStale=actions.Calls;
        app.UserInteraction();Need(!(await tools.ExecuteAsync(app,stamp,"xr_set_source_visibility",new JObject{["ref"]="entity:verified-source",["visible"]=true},default)).Succeeded&&actions.Calls==beforeStale,"stale intent changed source visibility");
    }
    public static async Task RunContracts()
    {
        // A guide cannot manufacture a matching source when a recording loses its evidence.
        var source=new JObject{["format"]="rerun-xr-local-recording/1",["recording_id"]="guide-test",["semantic_revision"]=new string('3',64),["binding"]=new JObject{["source_sha256"]=new string('1',64),["replay_manifest_sha256"]=new string('2',64),["store_id"]="guide-store"},["catalog"]=new JObject{["entities"]=new JArray()},["coverage"]=new JObject{["capabilities"]=new JArray()},["inspect"]=new JObject(),["measurements"]=new JObject(),["region_geometry"]=new JObject(),["trajectories"]=new JObject(),["aliases"]=new JArray(),["search_text"]=new JArray(),["knowledge"]=new JArray(),["regions"]=new JArray(),["streams"]=new JArray()};
        byte[] bytes=Encoding.UTF8.GetBytes(source.ToString(Formatting.None));
        string hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        foreach(string example in new[]{"go2-moving","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"})
        {
            var registry=new JObject{["format"]="rerun-xr-local-knowledge/1",["recordings"]=new JArray(new JObject{["recording_id"]="guide-test",["resource"]="RerunXR/AssistantKnowledge/"+example,["binding"]=source["binding"]!.DeepClone(),["semantic_revision"]=new string('3',64),["sha256"]=hash,["bytes"]=bytes.Length})};
            var client=new AssistantLocalQueryClient(registry,(resource,cancellation)=>Task.FromResult(bytes));var facts=new AssistantRecordingFacts("guide-store","frame",0,new string('1',64),new string('2',64),new string('3',64));
            var guide=await client.QueryAsync(new AssistantStamp(1,1,1,1),"guide-test","exploration_guide",new JObject(),facts,CancellationToken.None);
            Need(((JArray)guide["topics"]!).Count==0,"missing source evidence was replaced by fabricated topics");
            try{await client.QueryAsync(new AssistantStamp(1,1,1,1),"guide-test","exploration_guide",new JObject{["source_path"]="invented"},facts,CancellationToken.None);throw new Exception("untrusted source override accepted");}catch(ArgumentException){}
            facts.ValidateResultBinding(guide);
        }
        await SourceVisibilityContracts();
        Console.WriteLine("ASSISTANT_RECORDING_GUIDE_CONTRACTS_PASS evidence_required=true source_bound=true source_visibility_receipts=true");
    }
}
