#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class OpenAiVoiceSettings
    {
        public string Model{get;}public string Voice{get;}public string Instructions{get;}public double Speed{get;}
        OpenAiVoiceSettings(string model,string voice,string instructions,double speed){Model=model;Voice=voice;Instructions=instructions;Speed=speed;}
        public static OpenAiVoiceSettings Parse(string json)
        {
            JObject value;try{value=AssistantServiceClient.ParseObject(json,16384);}catch{throw new ArgumentException("Invalid cloud voice configuration");}
            if((string?)value["model"]!="gpt-4o-mini-tts"||value["voice"]?.Type!=JTokenType.String||value["instructions"]?.Type!=JTokenType.String||value["speed"]?.Type is not (JTokenType.Float or JTokenType.Integer))throw new ArgumentException("Invalid cloud voice configuration");
            var selectedVoice=(string)value["voice"]!;var instructions=(string)value["instructions"]!;double speed=(double)value["speed"]!;
            if(selectedVoice.Length<1||selectedVoice.Length>64||!selectedVoice.All(c=>c>='a'&&c<='z')||instructions.Length<1||instructions.Length>4096||double.IsNaN(speed)||double.IsInfinity(speed)||speed!=1.0)throw new ArgumentException("Invalid cloud voice configuration");
            return new OpenAiVoiceSettings("gpt-4o-mini-tts",selectedVoice,instructions,speed);
        }
        public JObject Request(string text)
        {
            if(string.IsNullOrWhiteSpace(text)||text.Length>4096)throw new ArgumentException("Speech text exceeds its bounds");
            return new JObject{["model"]=Model,["voice"]=Voice,["instructions"]=Instructions,["speed"]=Speed,["input"]=text,["response_format"]="pcm",["stream_format"]="audio"};
        }
    }

    public sealed class AssistantSpeechPcmReceipt
    {
        public int Frames{get;}public string Sha256{get;}
        public AssistantSpeechPcmReceipt(int frames,string sha256){if(frames<1||frames>OpenAiSpeechClient.MaximumPcmFrames||sha256==null||sha256.Length!=64||!sha256.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f'))throw new ArgumentException("Invalid PCM receipt");Frames=frames;Sha256=sha256;}
    }

    /// <summary>Fixed OpenAI audio endpoints; credentials and provider error bodies never leave this owner.</summary>
    public sealed class OpenAiSpeechClient:IDisposable
    {
        public const int SampleRate=24000,MaximumPcmFrames=SampleRate*45,MaximumCaptureBytes=16000*2*30+44;
        static readonly Uri Transcriptions=new Uri("https://api.openai.com/v1/audio/transcriptions"),Speech=new Uri("https://api.openai.com/v1/audio/speech");
        readonly HttpClient client;readonly string credential;readonly OpenAiVoiceSettings voice;readonly bool ownsClient;
        public OpenAiSpeechClient(string key,OpenAiVoiceSettings settings):this(new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false}){Timeout=TimeSpan.FromSeconds(75)},key,settings,true){}
        public OpenAiSpeechClient(HttpClient transport,string key,OpenAiVoiceSettings settings):this(transport,key,settings,false){}
        OpenAiSpeechClient(HttpClient transport,string key,OpenAiVoiceSettings settings,bool owns)
        {
            if(key==null||key.Length<24||key.Length>512||!key.All(c=>c>='!'&&c<='~'))throw new ArgumentException("Invalid private speech credential");
            client=transport??throw new ArgumentNullException(nameof(transport));voice=settings??throw new ArgumentNullException(nameof(settings));credential=key;ownsClient=owns;
        }
        public static OpenAiSpeechClient FromPrivateConfiguration(string json,OpenAiVoiceSettings settings)
        {
            JObject value;try{value=AssistantServiceClient.ParseObject(json,2048);}catch{throw new ArgumentException("Invalid private speech configuration");}
            if((string?)value["format"]!="rerun-xr-private-openai/1"||value["api_key"]?.Type!=JTokenType.String)throw new ArgumentException("Invalid private speech configuration");
            return new OpenAiSpeechClient((string)value["api_key"]!,settings);
        }
        HttpRequestMessage Request(Uri endpoint){var request=new HttpRequestMessage(HttpMethod.Post,endpoint);request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",credential);return request;}
        static void RequireSuccess(HttpResponseMessage response)
        {
            if(response.IsSuccessStatusCode)return;int code=(int)response.StatusCode;
            throw new AssistantProviderException(code==401||code==403?"authentication_failed":code==429?"rate_limited":code>=500?"service_unavailable":"request_rejected");
        }
        public async Task<string> TranscribeAsync(byte[] wav,CancellationToken cancellation)
        {
            ValidateCapture(wav);cancellation.ThrowIfCancellationRequested();
            var callerCancellation=cancellation;using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(75));cancellation=deadline.Token;
            using var request=Request(Transcriptions);using var form=new MultipartFormDataContent();
            form.Add(new StringContent("gpt-transcribe"),"model");form.Add(new StringContent("json"),"response_format");
            var audio=new ByteArrayContent(wav);audio.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");form.Add(audio,"file","recording.wav");request.Content=form;
            try{
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);RequireSuccess(response);
                if(response.Content.Headers.ContentLength>65536)throw new AssistantProviderException("response_too_large");
                using var registration=cancellation.Register(response.Dispose);using var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);using var output=new MemoryStream();var block=new byte[4096];
                while(true){int count=await input.ReadAsync(block,0,block.Length,cancellation).ConfigureAwait(false);if(count==0)break;if(output.Length+count>65536)throw new AssistantProviderException("response_too_large");output.Write(block,0,count);}
                cancellation.ThrowIfCancellationRequested();JObject value;
                try{value=AssistantServiceClient.ParseObject(new UTF8Encoding(false,true).GetString(output.ToArray()),65536);}catch(Exception error)when(error is InvalidDataException||error is DecoderFallbackException){throw new AssistantProviderException("invalid_response");}
                if(value["text"]?.Type!=JTokenType.String)throw new AssistantProviderException("invalid_response");var text=((string)value["text"]!).Trim();if(text.Length>4096)throw new AssistantProviderException("response_too_large");return text;
            }catch(OperationCanceledException)when(!callerCancellation.IsCancellationRequested){throw new AssistantProviderException("timeout");}
            catch(Exception error)when(error is HttpRequestException||error is IOException||error is ObjectDisposedException){if(callerCancellation.IsCancellationRequested)throw new OperationCanceledException(callerCancellation);if(cancellation.IsCancellationRequested)throw new AssistantProviderException("timeout");throw new AssistantProviderException("connection_failed");}
        }
        public static void ValidateCapture(byte[] wav)
        {
            if(wav==null||wav.Length<44||wav.Length>MaximumCaptureBytes)throw new AssistantProviderException("invalid_audio");
            using var reader=new BinaryReader(new MemoryStream(wav));
            if(new string(reader.ReadChars(4))!="RIFF"||reader.ReadInt32()!=wav.Length-8||new string(reader.ReadChars(4))!="WAVE"||new string(reader.ReadChars(4))!="fmt "||reader.ReadInt32()!=16||reader.ReadInt16()!=1||reader.ReadInt16()!=1||reader.ReadInt32()!=16000||reader.ReadInt32()!=32000||reader.ReadInt16()!=2||reader.ReadInt16()!=16||new string(reader.ReadChars(4))!="data")throw new AssistantProviderException("invalid_audio");
            int count=reader.ReadInt32();if(count!=wav.Length-44||count%2!=0)throw new AssistantProviderException("invalid_audio");if(count<3200)throw new AssistantProviderException("input_empty");
            double energy=0;while(reader.BaseStream.Position<reader.BaseStream.Length){double value=reader.ReadInt16()/32768.0;energy+=value*value;}if(Math.Sqrt(energy/(count/2))<.0001)throw new AssistantProviderException("input_empty");
        }
        public async Task<AssistantSpeechPcmReceipt> SpeakAsync(string text,Action<byte[],int> consume,CancellationToken cancellation)
        {
            var callerCancellation=cancellation;using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(75));cancellation=deadline.Token;
            if(consume==null)throw new ArgumentNullException(nameof(consume));using var request=Request(Speech);
            request.Content=new StringContent(voice.Request(text).ToString(Formatting.None),Encoding.UTF8,"application/json");
            try{
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);RequireSuccess(response);
                if(response.Content.Headers.ContentLength>MaximumPcmFrames*2)throw new AssistantProviderException("response_too_large");
                using var registration=cancellation.Register(response.Dispose);using var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);using var hash=SHA256.Create();var bytes=new byte[16384];int total=0;
                while(true){int count=await input.ReadAsync(bytes,0,bytes.Length,cancellation).ConfigureAwait(false);if(count==0)break;cancellation.ThrowIfCancellationRequested();if(total+count>MaximumPcmFrames*2)throw new AssistantProviderException("response_too_large");hash.TransformBlock(bytes,0,count,bytes,0);total+=count;consume(bytes,count);}
                cancellation.ThrowIfCancellationRequested();if(total==0||total%2!=0)throw new AssistantProviderException("invalid_audio");hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                return new AssistantSpeechPcmReceipt(total/2,BitConverter.ToString(hash.Hash!).Replace("-","").ToLowerInvariant());
            }catch(OperationCanceledException)when(!callerCancellation.IsCancellationRequested){throw new AssistantProviderException("timeout");}
            catch(Exception error)when(error is HttpRequestException||error is IOException||error is ObjectDisposedException){if(callerCancellation.IsCancellationRequested)throw new OperationCanceledException(callerCancellation);if(cancellation.IsCancellationRequested)throw new AssistantProviderException("timeout");throw new AssistantProviderException("connection_failed");}
        }
        public void Dispose(){if(ownsClient)client.Dispose();}
    }
}
