using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Explicit private development intent: real microphone samples, uncached APIs and production playback.</summary>
    public sealed class AndroidPrivateVoiceSmoke:MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
        CancellationTokenSource lifetime;LocalSpeechClient playback;AndroidJavaObject microphone;JObject evidence;string stage="initializing",runId;bool spokenCapture;OpenAiSpeechClient diagnosticSpeech;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize(){
            using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_verify_private_voice",false))return;
            // A public build cannot turn this into a credential provisioning endpoint.
            if(Resources.Load<TextAsset>("RerunXRPrivate/OpenAI")==null)return;
            if(FindFirstObjectByType<AndroidPrivateVoiceSmoke>()!=null)return;
            var host=new GameObject("Private voice diagnostic");DontDestroyOnLoad(host);var smoke=host.AddComponent<AndroidPrivateVoiceSmoke>();smoke.spokenCapture=intent.Call<bool>("getBooleanExtra","rerun_xr_verify_spoken_capture",false);smoke.runId=intent.Call<string>("getStringExtra","rerun_xr_private_voice_run_id");
        }
        void Report(string result,string reason=null){
            if(evidence==null)evidence=new JObject();evidence["result"]=result;evidence["stage"]=stage;evidence["reason"]=reason==null?JValue.CreateNull():new JValue(reason);
            evidence["provider_diagnostic"]=diagnosticSpeech?.SafeRequestDiagnostic;
            evidence["run_id"]=runId;evidence["spoken_capture_requested"]=spokenCapture;
            evidence["scope"]=spokenCapture?"Physical microphone spoken WAV through canonical admission, production STT, Responses and PCM playback; human speech required":"Android production microphone service samples plus generated spoken fixture through uncached API chain and production playback; not human/acoustic end-to-end speech";
            evidence["android_runtime_verified"]=result=="passed";evidence["hardware_verified"]=spokenCapture&&result=="passed";evidence["credentials_recorded"]=false;
            File.WriteAllText(Path.Combine(Application.persistentDataPath,"private-voice-smoke.json"),evidence.ToString(Formatting.Indented));
        }
        sealed class CheckFailure:Exception{public CheckFailure(string reason):base(reason){}}
        void Need(bool condition,string reason){if(!condition)throw new CheckFailure(reason);}
        async Task Tick(){lifetime.Token.ThrowIfCancellationRequested();await Task.Yield();}
        async Task<JObject> Event(string type,double seconds){
            double deadline=Time.realtimeSinceStartupAsDouble+seconds;
            while(Time.realtimeSinceStartupAsDouble<deadline){
                var raw=microphone.Call<string>("poll");if(!string.IsNullOrEmpty(raw)){
                    var value=JObject.Parse(raw);string received=(string)value["type"];
                    if(received==type)return value;
                    if(received=="error"||received=="transport_error"||received=="decoding_error"||received=="unavailable"||received=="configuration_error")throw new InvalidOperationException("microphone_service_failed");
                }await Tick();
            }throw new InvalidOperationException("microphone_service_timeout");
        }
        async void Start(){
            lifetime=new CancellationTokenSource(TimeSpan.FromMinutes(6));Report("running");
            try{
                stage="permission";const string permission="android.permission.RECORD_AUDIO";
                if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission)){
                    UnityEngine.Android.Permission.RequestUserPermission(permission);double until=Time.realtimeSinceStartupAsDouble+45;Report("running");
                    while(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission)&&Time.realtimeSinceStartupAsDouble<until)await Tick();
                }
                Need(UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission),"microphone_permission_missing");
                stage="waiting_for_primary_voice_owner";Report("running");double primaryDeadline=Time.realtimeSinceStartupAsDouble+30;
                while(Time.realtimeSinceStartupAsDouble<primaryDeadline){var primary=FindFirstObjectByType<NarratorCoordinator>();if((string)primary?.VoiceDiagnosticStatus?["capture"]?["last_native_event"]=="ready")break;await Tick();}
                Need(Time.realtimeSinceStartupAsDouble<primaryDeadline,"primary_voice_owner_not_ready");
                stage="microphone_samples";Report("running");using(var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer")){using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");microphone=new AndroidJavaObject("io.rerun.xr.assistant.SpeechBridge",activity);}
                microphone.Call("configure");await Event("ready",30);microphone.Call("listen",1L);await Event("listening",15);
                if(spokenCapture){stage="awaiting_spoken_capture";evidence["speech_window_seconds"]=8;Report("running");Debug.Log("RERUN_XR_PRIVATE_VOICE_SPEAK_NOW");}
                double finish=Time.realtimeSinceStartupAsDouble+(spokenCapture?8:.75);while(Time.realtimeSinceStartupAsDouble<finish)await Tick();microphone.Call("finishListening",1L);
                JObject captured=null;double untilCapture=Time.realtimeSinceStartupAsDouble+15;
                while(captured==null&&Time.realtimeSinceStartupAsDouble<untilCapture){var raw=microphone.Call<string>("poll");if(!string.IsNullOrEmpty(raw)){var value=JObject.Parse(raw);if((string)value["type"]=="recording"||(string)value["type"]=="input_empty")captured=value;else if((string)value["type"]=="error"||(string)value["type"]=="transport_error"||(string)value["type"]=="decoding_error")throw new InvalidOperationException("microphone_capture_failed");}await Tick();}
                Need(captured!=null&&(int?)captured["samples"]>0,"microphone_samples_missing");evidence["microphone_samples"]=(int)captured["samples"];
                byte[] capturedWave=null;string capturePath=(string)captured["path"];
                evidence["microphone_recording_event"]=(string)captured["type"]=="recording";
                if(spokenCapture)Need((string)captured["type"]=="recording"&&capturePath!=null,"spoken_recording_required");
                if(capturePath!=null){
                    string canonicalRoot=microphone.Call<string>("captureRoot"),identity=microphone.Call<string>("captureIdentity");
                    Need((long?)captured["generation"]==1L&&(string)captured["configuration_id"]==identity,"microphone_capture_owner_invalid");
                    Need((int?)captured["sample_rate"]==16000&&(long?)captured["speech_frames"]>=1600&&(bool?)captured["has_speech"]==true,"microphone_capture_metadata_invalid");
                    string admitted=LocalSpeechClient.CheckedCapturePath(canonicalRoot,identity,capturePath,1L);
                    try{capturedWave=LocalSpeechClient.ReadCapture(admitted);}finally{File.Delete(admitted);}
                    evidence["canonical_capture_path_admitted"]=true;evidence["capture_configuration_generation_owned"]=true;evidence["captured_wav_validated"]=true;
                    string legacyRoot=Path.GetFullPath(Path.Combine(Application.temporaryCachePath,"assistant-speech"));
                    evidence["legacy_temporary_cache_root_matches_java_canonical"]=string.Equals(legacyRoot,canonicalRoot,StringComparison.Ordinal);
                    evidence["temporary_cache_root_differs_from_java_canonical"]=!string.Equals(legacyRoot,canonicalRoot,StringComparison.Ordinal);
                    using(var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer")){using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");using var cache=activity.Call<AndroidJavaObject>("getCacheDir");
                        string legacyNativeRoot=Path.Combine(cache.Call<string>("getPath"),"assistant-speech");
                        evidence["legacy_native_getpath_root_matches_java_canonical"]=string.Equals(legacyNativeRoot,canonicalRoot,StringComparison.Ordinal);
                        evidence["legacy_native_path_alias_mismatch_observed"]=!string.Equals(legacyNativeRoot,canonicalRoot,StringComparison.Ordinal);
                        evidence["legacy_native_capture_would_fail_exact_canonical_admission"]=!string.Equals(Path.Combine(legacyNativeRoot,Path.GetFileName(admitted)),admitted,StringComparison.Ordinal);
                    }
                    evidence["path_alias_causality_proven"]=false;
                }
                microphone.Call("dispose");microphone.Dispose();microphone=null;
                stage="uncached_api_chain";Report("running");var config=Resources.Load<TextAsset>("RerunXRPrivate/OpenAI");var profile=Resources.Load<TextAsset>("RerunXR/OpenAIVoice");Need(config!=null&&profile!=null,"private_configuration_missing");
                using var speech=OpenAiSpeechClient.FromPrivateConfiguration(config.text,OpenAiVoiceSettings.Parse(profile.text));diagnosticSpeech=speech;using var model=OpenAiAssistantModelClient.FromPrivateConfiguration(config.text);
                var result=spokenCapture?await AssistantVoiceLiveProbe.RunCapturedAsync(speech,model,capturedWave,lifetime.Token):await AssistantVoiceLiveProbe.RunAsync(speech,model,lifetime.Token);evidence["api_chain"]=result.Evidence;
                stage="uncached_playback";Report("running");var source=gameObject.AddComponent<AudioSource>();playback=new LocalSpeechClient(source);Need(playback.Ready,"live_speech_not_configured");Need(!AuthoredNarrationCatalogue.Current.Contains(result.Answer,"en"),"live_answer_matches_authored_fixture");
                bool complete=false;string failed=null;playback.Completed+=()=>complete=true;playback.Failed+=_=>failed="live_playback_failed";
                Need(playback.Speak(result.Answer,"en"),"live_playback_not_admitted");double deadline=Time.realtimeSinceStartupAsDouble+90;
                while(!complete&&failed==null&&Time.realtimeSinceStartupAsDouble<deadline){playback.Pump(Time.unscaledDeltaTime);await Tick();}
                Need(complete&&failed==null&&playback.PlaybackStartReceipt>0&&playback.PlaybackCompletionReceipt>0&&playback.PlaybackFrames==playback.PlaybackFramesTotal&&playback.PlaybackOrigin=="openai","live_pcm_completion_missing");
                evidence["playback_frames"]=playback.PlaybackFrames;evidence["playback_completed"]=true;stage="complete";Report("passed");Debug.Log("RERUN_XR_PRIVATE_VOICE_PASS");
            }catch(AssistantProviderException error){Report("failed",error.Code);Debug.LogError("RERUN_XR_PRIVATE_VOICE_FAILED "+stage+" "+error.Code);}
            catch(CheckFailure error){Report("failed",error.Message);Debug.LogError("RERUN_XR_PRIVATE_VOICE_FAILED "+stage);}
            catch(OperationCanceledException){Report("failed","bounded_timeout_or_suspension");}
            catch{Report("failed","configuration_service_or_playback_failed");Debug.LogError("RERUN_XR_PRIVATE_VOICE_FAILED "+stage);}
            finally{playback?.Dispose();playback=null;if(microphone!=null){microphone.Call("dispose");microphone.Dispose();microphone=null;}}
        }
        void OnDisable(){lifetime?.Cancel();}
        void OnDestroy(){lifetime?.Cancel();lifetime?.Dispose();}
#endif
    }
}
