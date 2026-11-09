#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Connectivity;

namespace RerunXR.Client.Assistant
{
    public interface IAssistantModelClient
    {
        Task<JObject> CompleteAsync(AssistantStamp context,JArray input,JArray tools,CancellationToken cancellation);
    }
    public interface IAssistantQueryClient
    {
        Task<JToken> QueryAsync(AssistantStamp context,string? recordingId,string operation,JObject arguments,AssistantRecordingFacts? expectedRecording,CancellationToken cancellation);
    }

    /// <summary>Authenticated host gateway. Owns no provider API key and follows no redirects.</summary>
    public sealed class AssistantServiceClient : IAssistantModelClient,IAssistantQueryClient,IDisposable
    {
        const int MaximumBytes=2*1024*1024;
        readonly HttpClient client;readonly Uri origin;readonly string token;readonly bool ownsClient;
        public string Model { get; }
        public AssistantServiceClient(ConnectionCredentials credentials,string model="gpt-6.1-sol")
        {
            if(credentials==null||credentials.BootstrapCode!=null)throw new ArgumentException("Resolved pairing credentials required");
            Model=ValidateModel(model);origin=new UriBuilder("https",credentials.Endpoint.IdnHost,credentials.Endpoint.Port,"/").Uri;token=credentials.Token;ownsClient=true;
            var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false};
            handler.ServerCertificateCustomValidationCallback=(request,certificate,chain,errors)=>certificate!=null&&request.RequestUri?.GetLeftPart(UriPartial.Authority)==origin.GetLeftPart(UriPartial.Authority)&&credentials.ValidateLeaf(certificate,DateTime.UtcNow);
            client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(75)};
        }
        /// <summary>Injected transport for hosted gateways/tests; the caller owns its TLS and redirect policy.</summary>
        public AssistantServiceClient(HttpClient transport,Uri origin,string backendToken,string model="gpt-6.1-sol")
        {
            client=transport??throw new ArgumentNullException(nameof(transport));
            if(origin==null||!origin.IsAbsoluteUri||origin.UserInfo.Length!=0||origin.Query.Length!=0||origin.Fragment.Length!=0||(origin.Scheme!="https"&&!(origin.Scheme=="http"&&origin.IsLoopback)))throw new ArgumentException("HTTPS assistant origin required (HTTP permitted on loopback only)");
            if(backendToken==null||backendToken.Length<24||backendToken.Length>256||backendToken.Any(c=>c<'!'||c>'~'))throw new ArgumentException("Invalid backend credential");
            this.origin=new Uri(origin.GetLeftPart(UriPartial.Authority)+"/");token=backendToken;Model=ValidateModel(model);
        }
        static string ValidateModel(string value)=>value=="gpt-6.1-sol"||value=="gpt-6-astra"?value:throw new ArgumentException("Unsupported assistant model");
        public async Task<JObject> CompleteAsync(AssistantStamp context,JArray input,JArray tools,CancellationToken cancellation)
        {
            if(input==null||input.Count<1||input.Count>128||tools==null||tools.Count>32)throw new ArgumentException("Assistant model request exceeds bounds");
            var envelope=await SendAsync("v1/assistant/responses",new JObject{["context"]=context.ToJson(),["model"]=Model,["input"]=input.DeepClone(),["tools"]=tools.DeepClone()},context,cancellation);
            if(envelope["response"] is not JObject response||response["output"] is not JArray output||output.Count>64)throw new InvalidDataException("Invalid assistant model response");
            return (JObject)response.DeepClone();
        }
        public async Task<JToken> QueryAsync(AssistantStamp context,string? recordingId,string operation,JObject arguments,AssistantRecordingFacts? expectedRecording,CancellationToken cancellation)
        {
            AssistantValidation.Text(operation,64,nameof(operation));
            if(arguments==null)throw new ArgumentNullException(nameof(arguments));
            if(operation!="recordings"&&(string.IsNullOrWhiteSpace(recordingId)||expectedRecording?.SourceSha256==null||expectedRecording.PlaybackSha256==null))throw new NotSupportedException("Exact active source/package binding is required for remote recording queries");
            var envelope=await SendAsync("v1/assistant/query",new JObject{["context"]=context.ToJson(),["recording_id"]=recordingId,["operation"]=operation,["arguments"]=arguments.DeepClone()},context,cancellation);
            var result=envelope["result"]??throw new InvalidDataException("Missing assistant query result");
            if(operation!="recordings")ValidateBinding(result,expectedRecording!);
            return result.DeepClone();
        }
        public static void ValidateBinding(JToken result,AssistantRecordingFacts recording)
        {
            if(recording==null)throw new ArgumentNullException(nameof(recording));recording.ValidateResultBinding(result);
        }
        public async Task<byte[]> GetSpeechManifestAsync(string expectedSha256,CancellationToken cancellation)
        {
            if(AssistantValidation.OptionalHash(expectedSha256)==null)throw new ArgumentException("Trusted speech manifest hash required");
            var result=await SendAsync("v1/assistant/speech",new JObject{["operation"]="manifest"},null,cancellation);
            if((string?)result["sha256"]!=expectedSha256||result["manifest_base64"]?.Type!=JTokenType.String)throw new InvalidDataException("Speech manifest identity mismatch");
            byte[] bytes;
            try{bytes=Convert.FromBase64String((string)result["manifest_base64"]!);}catch(FormatException error){throw new InvalidDataException("Invalid speech manifest encoding",error);}
            using var hash=System.Security.Cryptography.SHA256.Create();string actual=string.Concat(hash.ComputeHash(bytes).Select(value=>value.ToString("x2",CultureInfo.InvariantCulture)));
            if(bytes.Length>1048576||actual!=expectedSha256)throw new InvalidDataException("Speech manifest checksum mismatch");return bytes;
        }
        public async Task<byte[]> GetSpeechChunkAsync(string relativePath,long offset,int limit,CancellationToken cancellation)
        {
            AssistantValidation.Text(relativePath,512,nameof(relativePath));
            if(relativePath.StartsWith("/",StringComparison.Ordinal)||relativePath.Contains("\\")||relativePath.Split('/').Any(part=>part==".."||part=="."||part.Length==0)||offset<0||limit<1||limit>262144)throw new ArgumentException("Invalid speech chunk request");
            var result=await SendAsync("v1/assistant/speech",new JObject{["operation"]="chunk",["path"]=relativePath,["offset"]=offset,["limit"]=limit},null,cancellation);
            if((string?)result["path"]!=relativePath||result["offset"]?.Type!=JTokenType.Integer||(long?)result["offset"]!=offset||result["total_bytes"]?.Type!=JTokenType.Integer||(long?)result["total_bytes"]<offset||result["bytes_base64"]?.Type!=JTokenType.String)throw new InvalidDataException("Speech chunk response mismatch");
            byte[] bytes;
            try{bytes=Convert.FromBase64String((string)result["bytes_base64"]!);}catch(FormatException error){throw new InvalidDataException("Invalid speech chunk encoding",error);}
            long total=(long)result["total_bytes"]!;
            if(bytes.Length>limit||bytes.Length!=Math.Min((long)limit,total-offset))throw new InvalidDataException("Speech chunk length mismatch");return bytes;
        }
        async Task<JObject> SendAsync(string path,JObject body,AssistantStamp? expected,CancellationToken cancellation)
        {
            var bytes=Encoding.UTF8.GetBytes(body.ToString(Formatting.None));if(bytes.Length>MaximumBytes)throw new ArgumentException("Assistant request exceeds2MiB");
            using var request=new HttpRequestMessage(HttpMethod.Post,new Uri(origin,path));
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);request.Content=new ByteArrayContent(bytes);request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength>MaximumBytes)throw new InvalidDataException("Assistant response exceeds2MiB");
            using var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);using var buffer=new MemoryStream();var block=new byte[8192];
            while(true){int count=await stream.ReadAsync(block,0,block.Length,cancellation).ConfigureAwait(false);if(count==0)break;if(buffer.Length+count>MaximumBytes)throw new InvalidDataException("Assistant response exceeds2MiB");buffer.Write(block,0,count);}
            if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Assistant service request failed ("+((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)+")");
            var value=ParseObject(new UTF8Encoding(false,true).GetString(buffer.ToArray()),MaximumBytes);
            if(expected.HasValue&&(value["context"] is not JObject echoed||!SameStamp(echoed,expected.Value)))throw new InvalidDataException("Assistant context echo mismatch");
            return value;
        }
        internal static bool SameStamp(JObject json,AssistantStamp expected)
        {
            bool Same(string key,long value)=>json[key]?.Type==JTokenType.Integer&&long.TryParse(json[key]!.ToString(Formatting.None),NumberStyles.None,CultureInfo.InvariantCulture,out long found)&&found==value;
            return Same("source_generation",expected.SourceGeneration)&&Same("intent_revision",expected.IntentRevision)&&Same("turn_id",expected.TurnId)&&Same("focus_revision",expected.FocusRevision);
        }
        internal static JObject ParseObject(string json,int maximum)
        {
            if(Encoding.UTF8.GetByteCount(json)>maximum)throw new InvalidDataException("Assistant JSON exceeds bound");
            try
            {
                using var reader=new JsonTextReader(new StringReader(json)){DateParseHandling=DateParseHandling.None,MaxDepth=32};
                var value=JObject.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
                if(reader.Read())throw new InvalidDataException("Assistant JSON has trailing content");return value;
            }
            catch(JsonException error){throw new InvalidDataException("Malformed assistant JSON",error);}
        }
        public void Dispose(){if(ownsClient)client.Dispose();}
    }
}
