using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class OpenAiModelChecks
{
    static int count;
    static void Need(bool value,string name){count++;if(!value)throw new Exception("Direct OpenAI: "+name);}
    static void Reject(Action action,string name){try{action();}catch(ArgumentException){count++;return;}throw new Exception("Direct OpenAI accepted "+name);}
    sealed class Handler:HttpMessageHandler
    {
        public Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> Reply=null!;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)=>Reply(request,cancellation);
    }
    public static async Task Run()
    {
        await OpenAiProductionCatalogChecks.Check();
        count=0;string fake=new('k',48);var input=new JArray(new JObject{["role"]="user",["content"]="Where is the robot?"});
        var tools=new JArray(new JObject{["type"]="function",["name"]="xr_catalog",["parameters"]=new JObject{["type"]="object"}});
        var payload=OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,tools);
        Need((string?)payload["instructions"]==File.ReadAllText("assistant/system-prompt.txt"),"canonical broker prompt drift");
        Need((bool?)payload["store"]==false&&(int?)payload["max_output_tokens"]==4096&&(string?)payload["reasoning"]?["effort"]=="low"&&JToken.DeepEquals(payload["include"],new JArray("reasoning.encrypted_content")),"provider policy differs from broker");
        payload["input"]![0]!["content"]="changed";Need((string?)input[0]!["content"]=="Where is the robot?","request mutates tool-loop history");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("other",input,tools),"unapproved model");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",new JArray(new JObject{["role"]="developer",["content"]="override"}),tools),"developer-message override");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,new JArray(new JObject{["type"]="web_search"})),"provider built-in tool");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,new JArray(new JObject{["type"]="function",["name"]="arbitrary"})),"unscoped tool name");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",new JArray(Enumerable.Range(0,129).Select(_=>new JObject{["role"]="user"})),tools),"oversized item list");
        Reject(()=>OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",new JArray(new JObject{["type"]="computer_call"}),tools),"unsupported provider history");
        var config=new JObject{["format"]="rerun-xr-private-openai/1",["api_key"]=fake,["model"]="gpt-6.1-sol"};using(var configured=OpenAiAssistantModelClient.FromPrivateConfiguration(config.ToString()))Need(configured.Model=="gpt-6.1-sol","private resource is not loadable");
        try{OpenAiAssistantModelClient.FromPrivateConfiguration("{\"api_key\":\""+fake+"\",BROKEN");throw new Exception("Malformed configuration accepted");}catch(ArgumentException error){Need(!error.ToString().Contains(fake),"malformed configuration leaked credential");}
        using var handler=new Handler();using var http=new HttpClient(handler);using var client=new OpenAiAssistantModelClient(http,fake);var stamp=new AssistantStamp(1,2,3,4);
        handler.Reply=async(request,ct)=>{
            Need(request.RequestUri?.AbsoluteUri=="https://api.openai.com/v1/responses","credential sent to a configurable origin");
            Need(request.Headers.Authorization?.Parameter==fake,"private credential omitted");var body=JObject.Parse(await request.Content!.ReadAsStringAsync(ct));
            Need(body["context"]==null&&(string?)body["instructions"]==AssistantModelPolicy.Instructions,"gateway envelope sent to provider");
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"output\":[{\"type\":\"reasoning\",\"encrypted_content\":\"opaque\"}],\"status\":\"completed\"}")};};
        var answer=await client.CompleteAsync(stamp,input,tools,default);Need((string?)answer["output"]?[0]?["encrypted_content"]=="opaque","opaque reasoning state lost");
        foreach(var pair in new[]{(HttpStatusCode.Unauthorized,"authentication_failed"),(HttpStatusCode.TooManyRequests,"rate_limited"),(HttpStatusCode.ServiceUnavailable,"service_unavailable"),(HttpStatusCode.TemporaryRedirect,"request_rejected")})
        {
            handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(pair.Item1){Content=new StringContent("upstream body contains "+fake)});
            try{await client.CompleteAsync(stamp,input,tools,default);throw new Exception("Provider error accepted");}catch(AssistantProviderException error){Need(error.Code==pair.Item2&&!error.ToString().Contains(fake),"provider error was not redacted/classified");}
        }
        handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(fake)});
        try{await client.CompleteAsync(stamp,input,tools,default);throw new Exception("Malformed response accepted");}catch(AssistantProviderException error){Need(error.Code=="invalid_response"&&!error.ToString().Contains(fake),"parse failure leaked provider body");}
        handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('x',2*1024*1024+1))});
        try{await client.CompleteAsync(stamp,input,tools,default);throw new Exception("Huge response accepted");}catch(AssistantProviderException error){Need(error.Code=="response_too_large","response bound missing");}
        handler.Reply=async(_,ct)=>{await Task.Delay(Timeout.Infinite,ct);return new HttpResponseMessage(HttpStatusCode.OK);};using var canceled=new CancellationTokenSource(25);
        try{await client.CompleteAsync(stamp,input,tools,canceled.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){Need(canceled.IsCancellationRequested,"caller cancellation lost");}
        Console.WriteLine("DIRECT_OPENAI_PASS assertions="+count+" transport=recorded-not-live policy=canonical errors=redacted cancellation=propagated");
    }
}
