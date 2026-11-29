using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Assistant;
using UnityEngine;
using UnityEngine.Networking;

namespace RerunXR.Spikes
{
    /// <summary>Direct OpenAI HTTPS uses Unity's native platform trust/proxy path, not Mono HttpClient TLS.</summary>
    public static class UnityOpenAiHttpTransport
    {
        public const int MaximumUploadBytes=2*1024*1024,MaximumResponseBytes=4*1024*1024;
        static SynchronizationContext context;
        static readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void Install()
        {
            context=SynchronizationContext.Current??throw new InvalidOperationException("Unity main context unavailable");
            OpenAiHttpClientFactory.NativeFactory=CreateClient;
            Application.quitting-=Quit;Application.quitting+=Quit;
        }
        static void Quit(){lifetime.Cancel();OpenAiHttpClientFactory.NativeFactory=null;}
        public static HttpClient CreateClient()=>new HttpClient(new NativeHandler(context??throw new InvalidOperationException("Native transport not installed"))){Timeout=TimeSpan.FromSeconds(75)};
        sealed class BoundedDownload:DownloadHandlerScript
        {
            internal readonly MemoryStream Bytes=new MemoryStream();
            internal bool Exceeded;
            internal BoundedDownload():base(new byte[65536]){}
            protected override bool ReceiveData(byte[] data,int length)
            {
                if(length<0||Bytes.Length+length>MaximumResponseBytes){Exceeded=true;return false;}
                if(data!=null&&length>0)Bytes.Write(data,0,length);return true;
            }
        }
        sealed class NativeHandler:HttpMessageHandler
        {
            readonly SynchronizationContext main;
            internal NativeHandler(SynchronizationContext main){this.main=main;}
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken cancellation)
            {
                var uri=message.RequestUri;
                if(uri==null||uri.Scheme!="https"||uri.Host!="api.openai.com"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||message.Method!=HttpMethod.Post||
                    (uri.AbsolutePath!="/v1/audio/transcriptions"&&uri.AbsolutePath!="/v1/audio/speech"&&uri.AbsolutePath!="/v1/responses"))throw new HttpRequestException("Native OpenAI endpoint rejected");
                byte[] payload=Array.Empty<byte>();
                if(message.Content!=null)
                {
                    if(message.Content.Headers.ContentLength>MaximumUploadBytes)throw new AssistantProviderException("request_too_large");
                    // Existing producers construct bounded JSON/WAV payloads; also cap unknown-length content while reading.
                    // HttpContent owns its serialized stream; consume it without closing the
                    // borrowed stream before the request/content owner releases it.
                    var input=await message.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using(var output=new MemoryStream())
                    {var buffer=new byte[65536];int count;while((count=await input.ReadAsync(buffer,0,buffer.Length,cancellation).ConfigureAwait(false))>0){if(output.Length+count>MaximumUploadBytes)throw new AssistantProviderException("request_too_large");output.Write(buffer,0,count);}payload=output.ToArray();}
                }
                cancellation.ThrowIfCancellationRequested();
                var result=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
                main.Post(_=>
                {
                    UnityWebRequest request=null;BoundedDownload download=null;CancellationTokenRegistration registration=default;bool finished=false;
                    void Finish(bool canceled)
                    {
                        if(finished)return;finished=true;
                        try
                        {
                            if(canceled){request?.Abort();result.TrySetCanceled();}
                            else if(download.Exceeded)result.TrySetException(new AssistantProviderException("response_too_large"));
                            else if(request.result==UnityWebRequest.Result.ConnectionError||request.result==UnityWebRequest.Result.DataProcessingError)result.TrySetException(new HttpRequestException("Native HTTPS transport failed"));
                            else
                            {
                                var response=new HttpResponseMessage((HttpStatusCode)request.responseCode){Content=new ByteArrayContent(download.Bytes.ToArray()),RequestMessage=message};
                                var headers=request.GetResponseHeaders();if(headers!=null)foreach(var header in headers)if(!response.Headers.TryAddWithoutValidation(header.Key,header.Value))response.Content.Headers.TryAddWithoutValidation(header.Key,header.Value);
                                result.TrySetResult(response);
                            }
                        }
                        catch(Exception){result.TrySetException(new HttpRequestException("Native HTTPS completion failed"));}
                        finally{registration.Dispose();request?.Dispose();download?.Bytes.Dispose();linked.Dispose();}
                    }
                    try
                    {
                        if(linked.IsCancellationRequested){Finish(true);return;}
                        download=new BoundedDownload();request=new UnityWebRequest(uri.AbsoluteUri,"POST"){uploadHandler=new UploadHandlerRaw(payload),downloadHandler=download,redirectLimit=0,timeout=80};
                        // No custom certificate handler: Unity performs platform certificate validation.
                        foreach(var header in message.Headers)
                        {if(header.Key!="Authorization"&&header.Key!="Accept")throw new HttpRequestException("Native request header rejected");request.SetRequestHeader(header.Key,string.Join(",",header.Value));}
                        if(message.Content?.Headers.ContentType!=null)request.SetRequestHeader("Content-Type",message.Content.Headers.ContentType.ToString());
                        registration=linked.Token.Register(()=>main.Post(unused=>Finish(true),null));
                        if(linked.IsCancellationRequested){Finish(true);return;}
                        request.SendWebRequest().completed+=operation=>Finish(false);
                    }
                    catch(Exception){if(!finished){result.TrySetException(new HttpRequestException("Native HTTPS startup failed"));finished=true;registration.Dispose();request?.Dispose();download?.Bytes.Dispose();linked.Dispose();}}
                },null);
                return await result.Task.ConfigureAwait(false);
            }
        }
    }
}
