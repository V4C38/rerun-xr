#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>A safe, public error category. Provider response bodies and credentials are never retained.</summary>
    public sealed class AssistantProviderException:InvalidOperationException
    {
        public string Code{get;}
        public AssistantProviderException(string code):base("OpenAI assistant request failed: "+code){Code=code;}
    }

    /// <summary>Private APK model transport. Recording queries still use the paired source gateway.</summary>
    public sealed class OpenAiAssistantModelClient:IAssistantModelClient,IDisposable
    {
        const int MaximumBytes=2*1024*1024;
        static readonly Uri Endpoint=new Uri("https://api.openai.com/v1/responses");
        readonly HttpClient client;readonly string credential;readonly bool ownsClient;
        public string Model{get;}
        public OpenAiAssistantModelClient(string apiKey,string model="gpt-6.1-sol")
        {
            credential=ValidateCredential(apiKey);Model=ValidateModel(model);ownsClient=true;
            client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false}){Timeout=TimeSpan.FromSeconds(75)};
        }
        /// <summary>Injected test transport; the caller owns its TLS, redirect policy and lifetime.</summary>
        public OpenAiAssistantModelClient(HttpClient transport,string apiKey,string model="gpt-6.1-sol")
        {client=transport??throw new ArgumentNullException(nameof(transport));credential=ValidateCredential(apiKey);Model=ValidateModel(model);}
        static string ValidateCredential(string value)=>value!=null&&value.Length>=24&&value.Length<=512&&value.All(c=>c>='!'&&c<='~')?value:throw new ArgumentException("Invalid private OpenAI credential");
        static string ValidateModel(string value)=>value=="gpt-6.1-sol"||value=="gpt-6-astra"?value:throw new ArgumentException("Unsupported assistant model");
        public static OpenAiAssistantModelClient FromPrivateConfiguration(string json)
        {
            JObject value;try{value=AssistantServiceClient.ParseObject(json,2048);}catch{throw new ArgumentException("Invalid private assistant configuration");}
            if((string?)value["format"]!="rerun-xr-private-openai/1"||value.Properties().Any(p=>p.Name!="format"&&p.Name!="api_key"&&p.Name!="model")||value["api_key"]?.Type!=JTokenType.String||value["model"]?.Type!=JTokenType.String)throw new ArgumentException("Invalid private assistant configuration");
            return new OpenAiAssistantModelClient((string)value["api_key"]!,(string)value["model"]!);
        }
        public static JObject BuildRequest(string model,JArray input,JArray tools)
        {
            ValidateModel(model);
            if(input==null||input.Count<1||input.Count>128||tools==null||tools.Count>32)throw new ArgumentException("Assistant model request exceeds bounds");
            foreach(var token in input)
            {
                if(token is not JObject item||(string?)item["role"]=="system"||(string?)item["role"]=="developer")throw new ArgumentException("Invalid assistant input item");
                var type=item["type"];if(type!=null&&type.Type!=JTokenType.Null&&(type.Type!=JTokenType.String||!new[]{"message","function_call","function_call_output","reasoning"}.Contains((string)type!)))throw new ArgumentException("Unsupported assistant input item");
            }
            foreach(var token in tools)
            {
                if(token is not JObject tool||(string?)tool["type"]!="function"||tool["name"]?.Type!=JTokenType.String)throw new ArgumentException("Unsupported assistant tool");
                string name=(string)tool["name"]!;if(!name.StartsWith("xr_",StringComparison.Ordinal)||name.Length>64)throw new ArgumentException("Invalid assistant tool name");
            }
            return new JObject{["model"]=model,["instructions"]=AssistantModelPolicy.Instructions,["input"]=input.DeepClone(),["tools"]=tools.DeepClone(),["store"]=false,["max_output_tokens"]=4096,["reasoning"]=new JObject{["effort"]="low"},["include"]=new JArray("reasoning.encrypted_content")};
        }
        public async Task<JObject> CompleteAsync(AssistantStamp context,JArray input,JArray tools,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var bytes=Encoding.UTF8.GetBytes(BuildRequest(Model,input,tools).ToString(Formatting.None));if(bytes.Length>MaximumBytes)throw new ArgumentException("Assistant model request exceeds2MiB");
            using var request=new HttpRequestMessage(HttpMethod.Post,Endpoint);request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",credential);request.Content=new ByteArrayContent(bytes);request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            try
            {
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
                if(!response.IsSuccessStatusCode)throw new AssistantProviderException(StatusCode((int)response.StatusCode));
                if(response.Content.Headers.ContentLength>MaximumBytes)throw new AssistantProviderException("response_too_large");
                using var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);using var buffer=new MemoryStream();var block=new byte[8192];
                while(true){int count=await stream.ReadAsync(block,0,block.Length,cancellation).ConfigureAwait(false);if(count==0)break;if(buffer.Length+count>MaximumBytes)throw new AssistantProviderException("response_too_large");buffer.Write(block,0,count);}
                JObject value;
                try{value=AssistantServiceClient.ParseObject(new UTF8Encoding(false,true).GetString(buffer.ToArray()),MaximumBytes);}
                catch(Exception error)when(error is InvalidDataException||error is DecoderFallbackException){throw new AssistantProviderException("invalid_response");}
                if(value["output"] is not JArray output||output.Count>64)throw new AssistantProviderException("invalid_response");
                return value;
            }
            catch(HttpRequestException){throw new AssistantProviderException("connection_failed");}
            catch(OperationCanceledException)when(!cancellation.IsCancellationRequested){throw new AssistantProviderException("timeout");}
        }
        static string StatusCode(int status)=>status==401||status==403?"authentication_failed":status==429?"rate_limited":status>=500?"service_unavailable":"request_rejected";
        public void Dispose(){if(ownsClient)client.Dispose();}
    }
}
