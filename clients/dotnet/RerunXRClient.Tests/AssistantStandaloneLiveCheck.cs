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
        var report=new JObject{["scope"]="Live uncached production TTS/STT/Responses/TTS + standalone source queries; no microphone, Android or headset claim",["model"]="gpt-6.1-sol",["maximum_turns"]=16,["maximum_rounds_per_turn"]=3,["result"]="failed",["cases"]=new JArray()};
        try
        {
            string keyPath=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            if(new FileInfo(keyPath).Length>1024)throw new InvalidDataException("Private configuration exceeds bound");
            string credential=File.ReadAllText(keyPath).Trim();
            using var provider=new OpenAiAssistantModelClient(credential,"gpt-6.1-sol");
            var voice=OpenAiVoiceSettings.Parse(File.ReadAllText(Path.Combine(resources,"..","OpenAIVoice.json")));
            using var speech=new OpenAiSpeechClient(credential,voice);using var voiceTimeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            report["voice_chain"]=(await AssistantVoiceLiveProbe.RunAsync(speech,provider,voiceTimeout.Token)).Evidence;
            var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
            var recordings=(JArray)registry["recordings"]!;if(recordings.Count<1||recordings.Count>16)throw new InvalidDataException("Live source count exceeds qualification bound");
            // Qualification follows the canonical app selection, not an independently maintained source roster.
            var selection=(JArray)JObject.Parse(File.ReadAllText(Path.Combine("preparation","selection-six","catalogue.json")))["recordings"]!;
            var expectedSources=selection.OfType<JObject>().ToDictionary(row=>(string)row["id"]!,row=>(string)row["source_sha256"]!,StringComparer.Ordinal);
            var expectedIds=expectedSources.Keys.ToHashSet(StringComparer.Ordinal);
            var actualIds=recordings.OfType<JObject>().Select(row=>(string)row["example_id"]!).ToHashSet(StringComparer.Ordinal);
            if(expectedIds.Count!=selection.Count||actualIds.Count!=recordings.Count||!actualIds.SetEquals(expectedIds))throw new InvalidDataException("Live knowledge registry differs from the canonical recording selection");
            report["expected_sources"]=new JArray(expectedIds.OrderBy(id=>id,StringComparer.Ordinal));
            var local=new AssistantLocalQueryClient(registry,(resource,cancel)=>{cancel.ThrowIfCancellationRequested();return Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json")));});
            int index=0;
            foreach(var row in ((JArray)registry["recordings"]!).OfType<JObject>())
            {
                string example=(string)row["example_id"]!;var entry=local.Recordings.First(item=>item.RecordingId==(string)row["recording_id"]!);
                if(!string.Equals(entry.SourceSha256,expectedSources[example],StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Live knowledge source differs from its canonical recording identity");
                var raw=JObject.Parse(File.ReadAllText(Path.Combine(resources,example+".json")));var timeline=(JObject)raw["catalog"]!["timelines"]![0]!;
                var facts=new AssistantRecordingFacts(entry.StoreId,(string)timeline["name"]!,long.Parse((string)timeline["range"]![0]!,CultureInfo.InvariantCulture),entry.SourceSha256,entry.PlaybackSha256,entry.SemanticSha256);
                var coordinator=new AssistantCoordinator();coordinator.OpenSource(++index,facts);var listening=coordinator.BeginListening();if(!coordinator.TryTranscriptReady(listening))throw new InvalidOperationException("Turn admission failed");
                var queries=new TrackedQueries(local);var tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(queries,()=>entry.RecordingId);var model=new TrackedModel(provider);
                string topic=example switch{
                    "go2-moving"=>"Use xr_search to find LiDAR. Explain how the recorded accumulated map and latest sensor scans differ.",
                    "ur5-hanoi"=>"Use xr_search to find depth. Explain what the RGB-D workbench recording shows and whether a camera-to-robot registration is verified.",
                    "nuscenes"=>"Use xr_search to find LiDAR. Explain the recorded street sensors and how static history differs from moving scene data.",
                    "hocap"=>"Use xr_search to find hand. Explain the camera, hand-joint and object-pose data using only supplied source evidence.",
                    "openneuro-mri"=>"Use xr_search to find MRI. Explain the structural scan and its slice views without inventing inferred anatomy labels.",
                    "mast3r-slam"=>"Use xr_search to find camera. Explain the estimated reconstruction and whether verified metric scale is supplied.",
                    _=>throw new InvalidDataException("Missing live grounding question for an admitted recording")};
                string responseMarker="["+example+"]";
                string question="Start your answer with exactly "+responseMarker+". "+topic+" Keep the explanation brief and do not claim any visual action happened.";
                var loop=new AssistantModelTurnLoop(model,tools,3);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                string answer=await loop.RunAsync(coordinator,coordinator.Stamp,question,null,timeout.Token);
                if(queries.Operations.Count==0||queries.InvalidReferences!=0||coordinator.State.Actions.Count!=0)throw new InvalidDataException("Source grounding/action acceptance failed");
                if(!answer.TrimStart().StartsWith(responseMarker,StringComparison.Ordinal))throw new InvalidDataException("Live answer did not retain its recording marker");
                string[] unsupportedClaims={"I've highlighted","I have highlighted","I highlighted","I've opened","I have opened","I moved the","I've shown"};
                if(unsupportedClaims.Any(claim=>answer.IndexOf(claim,StringComparison.OrdinalIgnoreCase)>=0))throw new InvalidDataException("Unacknowledged presentation claim");
                string safe=answer.Contains(credential,StringComparison.Ordinal)?"[credential-redacted]":answer;
                ((JArray)report["cases"]!).Add(new JObject{["example_id"]=example,["source_sha256"]=entry.SourceSha256,["source_identity_verified_against_catalogue"]=true,["playback_sha256"]=entry.PlaybackSha256,["expected_response_marker"]=responseMarker,["response_marker_preserved"]=true,["result"]="passed",["query_operations"]=new JArray(queries.Operations),["model_tools"]=new JArray(model.Tools),["provider_calls"]=model.Calls,["usage"]=model.Usage,["response_status"]=model.Status,["opaque_reasoning_preserved"]=model.OpaqueReasoningPreserved,["unissued_references"]=queries.InvalidReferences,["presentation_actions"]=0,["answer"]=safe});
                Console.WriteLine("LIVE_STANDALONE_SOURCE_PASS "+example+" provider_calls="+model.Calls);
            }
            if(((JArray)report["cases"]!).Count!=recordings.Count)throw new InvalidDataException("All registered sources were not covered");
            report["result"]="passed";report["credential_values_or_hashes_saved"]=false;report["paired_host_required"]=false;
        }
        catch(AssistantProviderException error){report["reason"]=error.Code;}
        catch(OperationCanceledException){report["reason"]="bounded_timeout_or_cancellation";}
        catch{report["reason"]="source_or_model_contract_failed";}
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,report.ToString(Formatting.Indented));Console.WriteLine("LIVE_STANDALONE_RESULT "+(string?)report["result"]);
        if((string?)report["result"]!="passed")Environment.ExitCode=1;
    }
}
