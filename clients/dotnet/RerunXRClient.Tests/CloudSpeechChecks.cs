using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class CloudSpeechChecks
{
    static int assertions;
    static void Need(bool value,string message){assertions++;if(!value)throw new Exception("Cloud speech: "+message);}
    sealed class Handler:HttpMessageHandler
    {
        public Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> Reply=null!;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation){Calls++;return Reply(request,cancellation);}
    }
    // Model the shipped Unity/Mono ownership rule: disposing request multipart content
    // independently before its request owner disposes it is a use-after-dispose error.
    sealed class RequestOwnedContent:HttpContent
    {
        readonly HttpContent inner;public int Disposals;
        public RequestOwnedContent(HttpContent inner){this.inner=inner;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>inner.CopyToAsync(stream);
        protected override bool TryComputeLength(out long length){length=0;return false;}
        protected override void Dispose(bool disposing)
        {
            if(disposing){Disposals++;if(Disposals!=1)throw new InvalidOperationException("Request content disposed twice");
                // HttpContent.CheckDisposed rejects this if a separate local form owner
                // already released it, even on modern .NET where Dispose is idempotent.
                inner.ReadAsByteArrayAsync().GetAwaiter().GetResult();inner.Dispose();}
            base.Dispose(disposing);
        }
    }
    sealed class WaitingStream:Stream
    {
        public bool ReadStarted;
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken cancellation){ReadStarted=true;await Task.Delay(Timeout.Infinite,cancellation);return 0;}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long value)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();public override void Flush(){}
    }
    sealed class ProbeModel:IAssistantModelClient
    {
        public int Calls;
        public Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken cancellation){
            Calls++;string instruction=(string)input[0]!["content"]!;string answer=instruction.Substring(instruction.IndexOf("Voice validation",StringComparison.Ordinal));
            return Task.FromResult(new JObject{["output"]=new JArray(new JObject{["type"]="message",["content"]=new JArray(new JObject{["type"]="output_text",["text"]=answer})})});
        }
    }
    sealed class CapturedModel:IAssistantModelClient
    {
        public string Received="";
        public Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken cancellation){
            OpenAiAssistantModelClient.BuildRequest("gpt-6.1-sol",input,tools);Received=(string)input[1]!["content"]!;
            return Task.FromResult(new JObject{["output"]=new JArray(new JObject{["type"]="message",["content"]=new JArray(new JObject{["type"]="output_text",["text"]="The headset heard your question."})})});
        }
    }
    static byte[] Wave(bool silence=false)
    {
        using var buffer=new MemoryStream();using var writer=new BinaryWriter(buffer);int frames=3200;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+frames*2);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(16000);writer.Write(32000);writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(frames*2);
        for(int i=0;i<frames;i++)writer.Write((short)(silence?0:Math.Sin(i*.1)*5000));return buffer.ToArray();
    }
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static async Task Run()
    {
        assertions=0;string fake=new('k',48);var settings=OpenAiVoiceSettings.Parse("{\"model\":\"gpt-4o-mini-tts\",\"voice\":\"alloy\",\"instructions\":\"Read the text naturally in English. Rerun XR is pronounced ree-run ex ar; Go2 is pronounced go two.\",\"speed\":1.0}");
        Need(settings.Model=="gpt-4o-mini-tts"&&settings.Voice=="alloy"&&settings.Speed==1.0,"selected Alloy audition settings differ");
        foreach(var invalid in new[]{"","Alloy","alloy\n","alloy-voice",new string('a',65)}){
            try{OpenAiVoiceSettings.Parse(new JObject{["model"]="gpt-4o-mini-tts",["voice"]=invalid,["instructions"]=settings.Instructions,["speed"]=1.0}.ToString());throw new Exception("Malformed voice accepted");}catch(ArgumentException){Need(true,"malformed voice rejected");}}
        var alternate=OpenAiVoiceSettings.Parse(new JObject{["model"]="gpt-4o-mini-tts",["voice"]="nova",["instructions"]=settings.Instructions,["speed"]=1.0}.ToString());
        Need(alternate.Voice=="nova"&&(string?)alternate.Request("Hello.")["voice"]=="nova","canonical configuration voice was replaced by a runtime selection");
        string raw="Go2 3.14 … Don’t normalize this.";var body=settings.Request(raw);
        Need((string?)body["voice"]=="alloy"&&(string?)body["instructions"]==settings.Instructions&&(double?)body["speed"]==1.0,"audition voice delivery changed in request");
        Need((string?)body["input"]==raw,"UI input was normalized");Need((string?)body["response_format"]=="pcm"&&(string?)body["stream_format"]=="audio","stream format differs");
        using var handler=new Handler();using var http=new HttpClient(handler);using var client=new OpenAiSpeechClient(http,fake,settings);
        handler.Reply=async(request,ct)=>{
            Need(request.RequestUri?.AbsoluteUri=="https://api.openai.com/v1/audio/transcriptions","transcription origin changed");Need(request.Headers.Authorization?.Parameter==fake,"credential missing");
            string payload=await request.Content!.ReadAsStringAsync(ct);Need(payload.Contains("gpt-transcribe")&&payload.Contains("recording.wav")&&!payload.Contains("gpt-4o-transcribe"),"transcription model or WAV metadata differs");
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"text\":\"Where is the robot?\"}")};};
        Need(await client.TranscribeAsync(Wave(),default)=="Where is the robot?","transcript text lost");
        RequestOwnedContent? owned=null;
        handler.Reply=(_,_)=>throw new InvalidOperationException("Handler not configured");
        handler.Reply=(request,_)=>{
            owned=new RequestOwnedContent(request.Content!);request.Content=owned;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"text\":\"A successful captured question.\"}")});};
        Need(await client.TranscribeAsync(Wave(),default)=="A successful captured question.","HTTP200 transcript failed during request-content disposal");
        Need(owned?.Disposals==1&&(bool?)client.SafeRequestDiagnostic["failed"]==false,"Multipart content must have one request owner through completed transcription");
        int before=handler.Calls;
        try{await client.TranscribeAsync(Wave(true),default);throw new Exception("Silent capture sent");}catch(AssistantProviderException error){Need(error.Code=="input_empty"&&handler.Calls==before,"empty audio made an API call");}
        foreach(var bad in new[]{Array.Empty<byte>(),new byte[OpenAiSpeechClient.MaximumCaptureBytes+1]}){try{await client.TranscribeAsync(bad,default);throw new Exception("Invalid capture sent");}catch(AssistantProviderException){Need(handler.Calls==before,"invalid audio made an API call");}}
        byte[] pcm={0,0,255,127,0,128,10,0};
        handler.Reply=async(request,ct)=>{Need(request.RequestUri?.AbsoluteUri=="https://api.openai.com/v1/audio/speech","TTS origin changed");var value=JObject.Parse(await request.Content!.ReadAsStringAsync(ct));Need(JToken.DeepEquals(value,body),"selected request differs");return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(pcm)};};
        var streamed=new AssistantPcmStreamBuffer();var receipt=await client.SpeakAsync(raw,streamed.Append,default);streamed.Complete(receipt);Need(receipt.Frames==4&&receipt.Sha256==Hash(pcm),"actual PCM receipt differs");
        Need(streamed.TryRead(out var decoded)&&decoded!.Length==4&&decoded[1]>0.99f&&decoded[2]==-1,"PCM endian or sign differs");Need(!streamed.TryRead(out _),"PCM duplicated");
        var fragments=new AssistantPcmStreamBuffer();foreach(byte value in pcm)fragments.Append(new[]{value},1);fragments.Complete(receipt);Need(fragments.TryRead(out var split)&&split!.SequenceEqual(decoded!),"odd network chunks changed samples");
        var unfinished=new AssistantPcmStreamBuffer();unfinished.Append(new byte[]{1},1);try{unfinished.Complete(receipt);throw new Exception("Odd EOF accepted");}catch(InvalidDataException){Need(true,"odd EOF rejected");}
        var canceledBuffer=new AssistantPcmStreamBuffer();canceledBuffer.Cancel();try{canceledBuffer.Append(pcm,pcm.Length);throw new Exception("Late data accepted");}catch(OperationCanceledException){Need(true,"late PCM fenced");}
        foreach(var status in new[]{HttpStatusCode.Unauthorized,HttpStatusCode.TooManyRequests,HttpStatusCode.TemporaryRedirect}){
            handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(status){Content=new StringContent("PRIVATE "+fake)});
            try{await client.SpeakAsync(raw,(_,_)=>{},default);throw new Exception("Provider error accepted");}catch(AssistantProviderException error){Need(!error.ToString().Contains(fake),"provider body leaked");}}
        try{OpenAiSpeechClient.FromPrivateConfiguration("{\"api_key\":\""+fake+"\",BROKEN",settings);throw new Exception("Malformed configuration accepted");}catch(ArgumentException error){Need(!error.ToString().Contains(fake),"private parse leaked credential");}
        handler.Reply=async(_,ct)=>{await Task.Delay(Timeout.Infinite,ct);return new HttpResponseMessage(HttpStatusCode.OK);};using var cancellation=new CancellationTokenSource(20);
        try{await client.SpeakAsync(raw,(_,_)=>{},cancellation.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){Need(cancellation.IsCancellationRequested,"caller cancellation lost");}
        var stalled=new WaitingStream();handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(stalled)});using var bodyCancellation=new CancellationTokenSource(20);
        try{await client.SpeakAsync(raw,(_,_)=>{},bodyCancellation.Token);throw new Exception("Streaming cancellation ignored");}catch(OperationCanceledException){Need(stalled.ReadStarted&&bodyCancellation.IsCancellationRequested,"body cancellation did not reach PCM read");}
        handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[]{1})});
        try{await client.SpeakAsync(raw,(_,_)=>{},default);throw new Exception("Odd HTTP PCM accepted");}catch(AssistantProviderException error){Need(error.Code=="invalid_audio","odd PCM receipt was produced");}
        handler.Reply=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest){Content=new StringContent("PRIVATE "+fake)});
        try{await client.TranscribeAsync(Wave(),default);throw new Exception("Rejected HTTP capture accepted");}catch(AssistantProviderException error){Need(error.Code=="request_rejected","HTTP rejection category lost");var audit=client.SafeRequestDiagnostic;Need((int?)audit["http_status"]==400&&(string?)audit["provider_code"]=="request_rejected"&&(string?)audit["stage"]=="headers","safe HTTP diagnostics lost actual numeric status");Need(!audit.ToString().Contains(fake)&&!audit.ToString().Contains("PRIVATE"),"safe diagnostics copied provider body or credential");}
        handler.Reply=(_,_)=>throw new HttpRequestException("PRIVATE "+fake,new System.Security.Authentication.AuthenticationException("PRIVATE "+fake));
        try{await client.TranscribeAsync(Wave(),default);throw new Exception("TLS failure accepted");}catch(AssistantProviderException error){Need(error.Code=="connection_failed","TLS failure category changed");var audit=client.SafeRequestDiagnostic;Need((int?)audit["http_status"]==0&&(string?)audit["transport_category"]=="tls_authentication"&&((string?)audit["exception_types"])!.Contains("AuthenticationException"),"safe diagnostics lost TLS exception types");Need(!audit.ToString().Contains(fake)&&!audit.ToString().Contains("PRIVATE"),"safe diagnostics copied exception message");}
        var fixture=new byte[4800];for(int i=0;i<2400;i++){short sample=(short)(Math.Sin(i*.1)*5000);fixture[2*i]=(byte)sample;fixture[2*i+1]=(byte)(sample>>8);}
        var capture=AssistantVoiceLiveProbe.CaptureWave(fixture);OpenAiSpeechClient.ValidateCapture(capture);
        Need(capture.Length==3244&&BitConverter.ToInt32(capture,24)==16000,"live probe resampling lost mono16k capture format");
        var calls=new List<string>();handler.Reply=(request,_)=>{
            string endpoint=request.RequestUri!.AbsolutePath;calls.Add(endpoint);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=endpoint.EndsWith("transcriptions",StringComparison.Ordinal)?new StringContent("{\"text\":\"Voice validation ready\"}"):new ByteArrayContent(fixture)});
        };
        var probeModel=new ProbeModel();var probe=await AssistantVoiceLiveProbe.RunAsync(client,probeModel,default);
        Need(probeModel.Calls==1&&calls.SequenceEqual(new[]{"/v1/audio/speech","/v1/audio/transcriptions","/v1/audio/speech"}),"live qualification bypassed a production endpoint");
        Need((bool?)probe.Evidence["authored_or_disk_cache_used"]==false&&(string?)probe.Evidence["result"]=="passed","live qualification accepted a cached/incomplete chain");
        calls.Clear();string humanWords="Where is the robot? Private spoken fixture.";
        handler.Reply=(request,_)=>{calls.Add(request.RequestUri!.AbsolutePath);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new JObject{["text"]=humanWords}.ToString())});};
        var capturedModel=new CapturedModel();var capturedProbe=await AssistantVoiceLiveProbe.RunCapturedAsync(client,capturedModel,Wave(),default);
        Need(capturedModel.Received==humanWords&&calls.SequenceEqual(new[]{"/v1/audio/transcriptions"}),"spoken qualification replaced real capture with generated speech");
        Need((bool?)capturedProbe.Evidence["captured_wav_transcribed"]==true&&!capturedProbe.Evidence.ToString().Contains(humanWords),"spoken qualification leaked utterance or omitted actual transcription evidence");
        before=handler.Calls;try{await AssistantVoiceLiveProbe.RunCapturedAsync(client,capturedModel,Wave(true),default);throw new Exception("Silent human capture accepted");}catch(AssistantProviderException error){Need(error.Code=="input_empty"&&handler.Calls==before,"spoken qualification synthesized or sent silent input");}
        Console.WriteLine("CLOUD_SPEECH_PASS assertions="+assertions+" transport=recorded-not-live empty=no-api pcm=actual-hash cancellation=fenced");
    }
}
