#nullable enable
using System;
using System.Net.Http;
using System.Threading;
namespace RerunXR.Client.Assistant
{
    /// <summary>Platform transport for direct public OpenAI requests only; injected transports remain caller owned.</summary>
    public static class OpenAiHttpClientFactory
    {
        static Func<HttpClient>? nativeFactory;
        public static Func<HttpClient>? NativeFactory {get=>Volatile.Read(ref nativeFactory);set=>Volatile.Write(ref nativeFactory,value);}
        public static HttpClient Create()=>NativeFactory?.Invoke()??new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false}){Timeout=TimeSpan.FromSeconds(75)};
    }
}
