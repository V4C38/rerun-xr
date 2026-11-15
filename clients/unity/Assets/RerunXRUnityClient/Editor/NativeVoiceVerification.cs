#if UNITY_EDITOR
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Explicit network qualification, never part of ordinary/offline unit tests.</summary>
    public static class NativeVoiceVerification
    {
        static Task running;
        static CancellationTokenSource deadline;
        static DateTime started;
        static string output;
        static OpenAiSpeechClient activeSpeech;
        public static void Run()
        {
            output=Environment.GetEnvironmentVariable("RERUN_XR_NATIVE_VOICE_REPORT")??throw new InvalidOperationException("Report path required");
            started=DateTime.UtcNow;
            deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            EditorApplication.update+=Pump;
            try
            {
                UiLocalizationVerification.Prepare();
                UnityOpenAiHttpTransport.Install();
                var voice=OpenAiVoiceSettings.Parse(Resources.Load<TextAsset>("RerunXR/OpenAIVoice").text);
                string path=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
                string key=File.ReadAllText(path).Trim();
                running=Check(key,voice,deadline.Token);
            }
            catch(Exception error){running=Task.FromException(error);}
        }
        static async Task Check(string key,OpenAiVoiceSettings voice,CancellationToken token)
        {
            using(var client=UnityOpenAiHttpTransport.CreateClient())
            {
                using(var request=new HttpRequestMessage(HttpMethod.Post,"https://example.com/v1/responses"))
                {try{await client.SendAsync(request,token);throw new InvalidOperationException("Scope accepted");}catch(HttpRequestException){}}
                using(var request=new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/responses"))
                using(var canceled=new CancellationTokenSource())
                {canceled.Cancel();try{await client.SendAsync(request,canceled.Token);throw new InvalidOperationException("Cancellation ignored");}catch(OperationCanceledException){}}
                using(var request=new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/responses"))
                {
                    request.Content=new ByteArrayContent(new byte[UnityOpenAiHttpTransport.MaximumUploadBytes+1]);
                    try{await client.SendAsync(request,token);throw new InvalidOperationException("Upload cap ignored");}catch(AssistantProviderException error) when(error.Code=="request_too_large"){}
                }
                using(var request=new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/responses"))
                {
                    request.Content=new StringContent("{}");
                    using(var response=await client.SendAsync(request,token))if(response.StatusCode!=HttpStatusCode.Unauthorized)throw new InvalidOperationException("HTTP status not preserved");
                }
            }
            // Task.Run deliberately exercises worker-to-main dispatch used by the production coordinator.
            using(var speech=new OpenAiSpeechClient(key,voice))
            using(var model=new OpenAiAssistantModelClient(key))
            {
                activeSpeech=speech;
                var result=await Task.Run(()=>AssistantVoiceLiveProbe.RunAsync(speech,model,token),token);
                var report=result.Evidence;
                report["transport"]="UnityWebRequest native HTTPS with default platform certificate validation";
                report["environment"]="Unity Editor; no physical headset or microphone qualification";
                report["policy_checks"]=new JArray("endpoint admission","pre-cancellation","upload limit","HTTP 401 propagation","worker-to-main dispatch");
                report["elapsed_seconds"]=(DateTime.UtcNow-started).TotalSeconds;
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllText(output,report.ToString());
            }
        }
        static void Pump()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            if(running==null||!running.IsCompleted)
            {
                if((DateTime.UtcNow-started).TotalMinutes<6)return;
                deadline.Cancel();Finish(false,"deadline");return;
            }
            if(running.IsCompletedSuccessfully)Finish(true,null);
            else
            {
                var error=running.Exception?.GetBaseException();
                Finish(false,error is AssistantProviderException provider?provider.Code:error?.GetType().Name??"canceled");
            }
        }
        static void Finish(bool passed,string category)
        {
            EditorApplication.update-=Pump;deadline.Dispose();
            if(!passed){Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllText(output,new JObject{["result"]="failed",["error_category"]=category,["credential_or_body_recorded"]=false,["speech_diagnostic"]=activeSpeech?.SafeRequestDiagnostic}.ToString());}
            Debug.Log("RERUN_XR_NATIVE_VOICE "+(passed?"passed":"failed: "+category));
            EditorApplication.Exit(passed?0:1);
        }
    }
}
#endif
