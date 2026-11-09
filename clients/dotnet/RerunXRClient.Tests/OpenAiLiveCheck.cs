using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class OpenAiLiveCheck
{
    public static async Task Run(string output)
    {
        var report=new JObject{["scope"]="One live OpenAI request through the production C# direct model transport; no headset or semantic tool claim",["model"]="gpt-6.1-sol",["result"]="failed"};
        try
        {
            string path=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            if(new FileInfo(path).Length>1024)throw new ArgumentException();
            using var client=new OpenAiAssistantModelClient(File.ReadAllText(path).Trim());using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(80));
            var response=await client.CompleteAsync(new AssistantStamp(1,1,1,0),new JArray(new JObject{["role"]="user",["content"]="Reply with the single word Ready."}),new JArray(),cancellation.Token);
            bool text=response["output"] is JArray items&&items.OfType<JObject>().Any(item=>(string?)item["type"]=="message"&&item["content"] is JArray content&&content.OfType<JObject>().Any(part=>(string?)part["type"]=="output_text"&&!string.IsNullOrWhiteSpace((string?)part["text"])));
            if(!text)throw new AssistantProviderException("invalid_response");
            report["result"]="passed";report["response_status"]=(string?)response["status"];var usage=new JObject();foreach(var name in new[]{"input_tokens","output_tokens","total_tokens"})if(response["usage"]?[name]?.Type==JTokenType.Integer)usage[name]=(long)response["usage"]![name]!;report["usage"]=usage;report["answer_text_present"]=true;
        }
        catch(AssistantProviderException error){report["reason"]=error.Code;}
        catch(OperationCanceledException){report["reason"]="canceled_or_timed_out";}
        catch{report["reason"]="private_configuration_or_transport_failed";}
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,report.ToString(Formatting.Indented));Console.WriteLine(report.ToString(Formatting.None));
        if((string?)report["result"]!="passed")Environment.ExitCode=1;
    }
}
