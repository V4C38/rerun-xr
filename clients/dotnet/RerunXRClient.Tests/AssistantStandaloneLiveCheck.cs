using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

/// <summary>Explicit opt-in live acceptance of the same provider/local-query path used by the private APK.</summary>
static class AssistantStandaloneLiveCheck
{
    sealed class TrackedQueries:IAssistantQueryClient
    {
        readonly IAssistantQueryClient inner;readonly HashSet<string> issued=new(StringComparer.Ordinal);
        public readonly List<string> Operations=new();public int InvalidReferences;
        public TrackedQueries(IAssistantQueryClient inner){this.inner=inner;}
        void Remember(JToken token)
        {
            if(token is JObject obj)foreach(var property in obj.Properties())
            {if((property.Name=="ref"||property.Name.EndsWith("_ref",StringComparison.Ordinal))&&property.Value.Type==JTokenType.String)issued.Add((string)property.Value);Remember(property.Value);}
            else if(token is JArray array)foreach(var item in array)Remember(item);
        }
        public async Task<JToken> QueryAsync(AssistantStamp stamp,string? recordingId,string operation,JObject args,AssistantRecordingFacts? facts,CancellationToken cancellation)
        {
            foreach(var key in new[]{"ref","entity_ref","stream_ref"})if(args[key]?.Type==JTokenType.String&&!issued.Contains((string)args[key]!)){InvalidReferences++;throw new ArgumentException("Reference was not issued by source evidence");}
            if(args["spec"] is JObject spec)foreach(var key in new[]{"stream_ref","x_stream_ref","y_stream_ref"})if(spec[key]?.Type==JTokenType.String&&!issued.Contains((string)spec[key]!)){InvalidReferences++;throw new ArgumentException("Analysis reference was not issued by source evidence");}
            if(Operations.Count>=12)throw new InvalidOperationException("Live query budget reached");
            var value=await inner.QueryAsync(stamp,recordingId,operation,args,facts,cancellation);Remember(value);Operations.Add(operation);return value;
        }
    }
    sealed class TrackedModel:IAssistantModelClient
    {
        readonly IAssistantModelClient inner;
        public int Calls;public readonly JObject Usage=new(){["input_tokens"]=0L,["output_tokens"]=0L,["total_tokens"]=0L};
        public readonly List<string> Tools=new();public bool OpaqueReasoningPreserved;public string? Status;
        static readonly HashSet<string> Allowed=new(new[]{"xr_catalog","xr_coverage","xr_search","xr_inspect","xr_anatomy_regions","xr_measurement_streams","xr_scalar_statistics"},StringComparer.Ordinal);
        public TrackedModel(IAssistantModelClient inner){this.inner=inner;}
        public async Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken cancellation)
        {
            if(++Calls>3)throw new InvalidOperationException("Live provider round budget reached");
            if(input.OfType<JObject>().Any(item=>(string?)item["type"]=="reasoning"&&item["encrypted_content"]?.Type==JTokenType.String))OpaqueReasoningPreserved=true;
            var permitted=new JArray(tools.OfType<JObject>().Where(tool=>Allowed.Contains((string)tool["name"]!)).Select(tool=>tool.DeepClone()));
            var response=await inner.CompleteAsync(stamp,input,permitted,cancellation);Status=(string?)response["status"];
            foreach(var name in new[]{"input_tokens","output_tokens","total_tokens"})if(response["usage"]?[name]?.Type==JTokenType.Integer)Usage[name]=(long)Usage[name]!+(long)response["usage"]![name]!;
            foreach(var item in ((JArray)response["output"]!).OfType<JObject>())if((string?)item["type"]=="function_call")
            {string name=(string)item["name"]!;if(!Allowed.Contains(name))throw new InvalidDataException("Provider requested undeclared action");Tools.Add(name);}
            return response;
        }
    }
    public static async Task Run(string resources,string output)
    {
        var report=new JObject{["scope"]="Live private-APK C# model transport + production standalone source queries; no paired PC, microphone, headset or presentation fixture claims",["model"]="gpt-6.1-sol",["maximum_turns"]=4,["maximum_rounds_per_turn"]=3,["result"]="failed",["cases"]=new JArray()};
        try
        {
            string keyPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            if(new FileInfo(keyPath).Length>1024)throw new InvalidDataException("Private configuration exceeds bound");
            string credential=File.ReadAllText(keyPath).Trim();
            using var provider=new OpenAiAssistantModelClient(credential,"gpt-6.1-sol");
            var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
            var local=new AssistantLocalQueryClient(registry,(resource,cancel)=>{cancel.ThrowIfCancellationRequested();return Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json")));});
            int index=0;
            foreach(var row in ((JArray)registry["recordings"]!).OfType<JObject>())
            {
                string example=(string)row["example_id"]!;var entry=local.Recordings.First(item=>item.RecordingId==(string)row["recording_id"]!);
                var raw=JObject.Parse(File.ReadAllText(Path.Combine(resources,example+".json")));var timeline=(JObject)raw["catalog"]!["timelines"]![0]!;
                var facts=new AssistantRecordingFacts(entry.StoreId,(string)timeline["name"]!,long.Parse((string)timeline["range"]![0]!,CultureInfo.InvariantCulture),entry.SourceSha256,entry.PlaybackSha256,entry.SemanticSha256);
                var coordinator=new AssistantCoordinator();coordinator.OpenSource(++index,facts);var listening=coordinator.BeginListening();if(!coordinator.TryTranscriptReady(listening))throw new InvalidOperationException("Turn admission failed");
                var queries=new TrackedQueries(local);var tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(queries,()=>entry.RecordingId);var model=new TrackedModel(provider);
                string question=example switch{
                    "go2-moving"=>"Use xr_search to look up lidar in this recording. Briefly explain in plain words what this sensor data represents. Do not claim any visual action happened.",
                    "arkit-scenes"=>"Use xr_search to look up chair in this recording. Briefly explain what the furniture markings represent; do not assume they are exact segmented mesh surfaces.",
                    "urdf"=>"Use xr_search to look up URDF. Is this example a measured physical grasp or an authored animation? Give a brief plain-language answer based on the source.",
                    "dicom-mri"=>"Use xr_search to look up hippocampus. Can you find its regions in this MRI, and are those inferred labels reviewed? Answer briefly; no visualization has been executed.",
                    _=>throw new InvalidDataException("Unexpected acceptance source")};
                var loop=new AssistantModelTurnLoop(model,tools,3);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                string answer=await loop.RunAsync(coordinator,coordinator.Stamp,question,null,timeout.Token);
                if(queries.Operations.Count==0||queries.InvalidReferences!=0||coordinator.State.Actions.Count!=0)throw new InvalidDataException("Source grounding/action acceptance failed");
                string[] unsupportedClaims={"I've highlighted","I have highlighted","I highlighted","I've opened","I have opened","I moved the","I've shown"};
                if(unsupportedClaims.Any(claim=>answer.IndexOf(claim,StringComparison.OrdinalIgnoreCase)>=0))throw new InvalidDataException("Unacknowledged presentation claim");
                string safe=answer.Contains(credential,StringComparison.Ordinal)?"[credential-redacted]":answer;
                ((JArray)report["cases"]!).Add(new JObject{["example_id"]=example,["result"]="passed",["query_operations"]=new JArray(queries.Operations),["model_tools"]=new JArray(model.Tools),["provider_calls"]=model.Calls,["usage"]=model.Usage,["response_status"]=model.Status,["opaque_reasoning_preserved"]=model.OpaqueReasoningPreserved,["unissued_references"]=queries.InvalidReferences,["presentation_actions"]=0,["answer"]=safe});
                Console.WriteLine("LIVE_STANDALONE_SOURCE_PASS "+example+" provider_calls="+model.Calls);
            }
            if(((JArray)report["cases"]!).Count!=4)throw new InvalidDataException("All4 sources were not covered");
            report["result"]="passed";report["credential_values_or_hashes_saved"]=false;report["paired_host_required"]=false;
        }
        catch(AssistantProviderException error){report["reason"]=error.Code;}
        catch(OperationCanceledException){report["reason"]="bounded_timeout_or_cancellation";}
        catch{report["reason"]="source_or_model_contract_failed";}
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,report.ToString(Formatting.Indented));Console.WriteLine("LIVE_STANDALONE_RESULT "+(string?)report["result"]);
        if((string?)report["result"]!="passed")Environment.ExitCode=1;
    }
}
