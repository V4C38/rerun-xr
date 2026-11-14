#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Real production speech player, imported PCM and Unity DSP capture; no network or runtime models.</summary>
    [InitializeOnLoad]
    public static class AuthoredNarrationVerification
    {
        const string Active="rerunxr.authored.verify",Deadline=Active+".deadline";
        static LocalSpeechClient speech;static int stage,frames,started,completed,cancelFrame,inventory;
        static float previousProgress,maxEnvelope,fadePreviousVolume;static bool fadeVerified,repeatedFadeVerified,hardCancelVerified;static AudioSource output;static bool initialized,audioStarted;static BinaryWriter captured;
        static readonly JArray receipts=new JArray();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("RERUN_XR_BUILDS is required"),"authored-narration");
        static AuthoredNarrationVerification(){EditorApplication.update+=Bootstrap;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(5).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Authored narration: "+why);}
        static void Bootstrap(){if(!initialized)Tick();}
        public static void Tick()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline");
                if(!initialized){
                    Time.captureDeltaTime=1f/30;PresentationTime.Capturing=true;PresentationTime.CaptureSeconds=0;
                    var node=new GameObject("Production authored speech player qualification");node.AddComponent<AudioListener>();var source=node.AddComponent<AudioSource>();output=source;speech=new LocalSpeechClient(source);source.spatialBlend=0;
                    foreach(var line in AuthoredNarrationCatalogue.Current.Lines){Need(speech.CanSpeak(line.Text,line.Language),"authored availability "+line.Id);Need(AuthoredNarrationCatalogue.Current.TryGet(line.Text,line.Language,out var clip)&&clip.Clip.samples>0,"imported PCM "+line.Id);inventory++;}
                    Need(inventory==72,"complete shipped English and Chinese inventory");Need(!speech.Ready,"no cloud credentials configured in this offline fixture");Need(!speech.CanSpeak("A dynamically generated answer absent from the catalogue.","en"),"unconfigured cloud speech is explicit for dynamic text");
                    speech.PlaybackStarted+=()=>{started++;receipts.Add(new JObject{["event"]="actual_pcm_started",["asset"]=speech.PlaybackAssetId,["frames"]=speech.PlaybackFrames,["total"]=speech.PlaybackFramesTotal,["origin"]=speech.PlaybackOrigin});};
                    speech.Completed+=()=>{completed++;Need(speech.PlaybackFrames==speech.PlaybackFramesTotal,"full PCM consumed");receipts.Add(new JObject{["event"]="actual_pcm_completed",["asset"]=speech.LastCompletedAssetId,["frames"]=speech.PlaybackFrames,["total"]=speech.PlaybackFramesTotal});};
                    speech.Failed+=reason=>throw new InvalidOperationException(reason);
                    captured=new BinaryWriter(File.Create(Path.Combine(Output,"actual-unity-dsp.f32")));audioStarted=AudioRenderer.Start();Need(audioStarted,"actual Unity AudioRenderer starts");
                    Need(speech.Speak(AuthoredNarrationCatalogue.Current.Get("tour.welcome").Text,"zh"),"authored playback works without cloud setup and uses displayed English copy");
                    Need(started==0&&speech.PlaybackStartReceipt==0,"Play acceptance is not a playback receipt");
                    var driver=node.AddComponent<AuthoredNarrationFrameDriver>();driver.Tick=Tick;initialized=true;return;
                }
                speech.Pump(1f/30);maxEnvelope=Mathf.Max(maxEnvelope,speech.Envelope);
                Need(speech.PlaybackProgress+.0001f>=previousProgress,"consumed cursor progress is monotonic");previousProgress=speech.PlaybackProgress;
                if(stage==0&&completed==1){Need(started==1&&maxEnvelope>.001f,"real audible PCM produced envelope");Need(speech.LastCompletedAssetId=="tour.welcome","exact completion identity");stage=1;previousProgress=0;Need(speech.Speak(AuthoredNarrationCatalogue.Current.Get("guidance.entities").Text,"en"),"second authored clip");}
                if(stage==1&&speech.PlaybackProgress>.15f){Need(started==2,"second actual start");speech.Cancel(.15f);cancelFrame=frames;stage=2;previousProgress=0;fadePreviousVolume=output.volume;Need(speech.FadingOut&&speech.Busy&&speech.PlaybackFrames==0,"interruption invalidates cue while its old audio fades");}
                if(stage==2){Need(completed==1,"fading canceled audio produced a completion");if(speech.FadingOut){Need(output.volume<=fadePreviousVolume+.0001f,"interruption fade increased gain");fadePreviousVolume=output.volume;if(frames-cancelFrame==2){speech.Cancel(.15f);Need(Mathf.Abs(output.volume-fadePreviousVolume)<.0001f,"repeated retirement changed current fade gain");repeatedFadeVerified=true;}}else if(!fadeVerified){Need(repeatedFadeVerified&&frames-cancelFrame<=6&&!output.isPlaying&&Mathf.Abs(output.volume-1)<.0001f,"150ms fade restarted or did not stop and restore output gain");fadeVerified=true;}}
                if(stage==2&&frames-cancelFrame>=20){Need(completed==1,"cancelled clip never reports completion");stage=3;previousProgress=0;Need(speech.Speak(AuthoredNarrationCatalogue.Current.Get("guidance.accumulated-map").Text,"en"),"fresh clip after cancellation");}
                if(stage==3){Need(Mathf.Abs(output.volume-1)<.0001f,"old fade altered new playback generation");}
                if(stage==3&&completed==2){Need(started==3&&speech.LastCompletedAssetId=="guidance.accumulated-map","fresh exact completion survives old cancellation");stage=4;PresentationTime.Capturing=false;previousProgress=0;Need(speech.Speak(AuthoredNarrationCatalogue.Current.Get("tour.welcome").Text,"en"),"ordinary runtime clock playback after capture playback");}
                if(stage==4&&completed==3){Need(started==4&&speech.PlaybackFrames==speech.PlaybackFramesTotal&&speech.LastCompletedAssetId=="tour.welcome","normal runtime requires full exact PCM completion");stage=5;previousProgress=0;Need(speech.Speak(AuthoredNarrationCatalogue.Current.Get("guidance.entities").Text,"en"),"hard cancellation test starts authored clip");}
                if(stage==5&&speech.PlaybackProgress>.15f){Need(started==5,"hard cancellation real playback start");speech.Cancel(.15f);Need(speech.FadingOut,"hard cancellation fixture starts a fade");typeof(LocalSpeechClient).GetProperty("Ready").SetValue(speech,true);speech.StartListening();Need(!speech.Listening&&speech.FadingOut,"capture started before outgoing fade retired");speech.Cancel();typeof(LocalSpeechClient).GetProperty("Ready").SetValue(speech,false);Need(!speech.Busy&&!speech.FadingOut&&!output.isPlaying&&Mathf.Abs(output.volume-1)<.0001f,"immediate shutdown did not supersede fade");hardCancelVerified=true;cancelFrame=frames;stage=6;previousProgress=0;}
                if(stage==6&&frames-cancelFrame>=10){Need(completed==3,"hard-canceled fade produced late completion");Finish(null);return;}
                int count=AudioRenderer.GetSampleCountForCaptureFrame();Need(count>0&&count<=AudioSettings.outputSampleRate,"bounded DSP capture frame");
                using(var samples=new NativeArray<float>(count*2,Allocator.Temp)){Need(AudioRenderer.Render(samples),"actual DSP frame captured");foreach(float sample in samples){Need(!float.IsNaN(sample)&&!float.IsInfinity(sample),"finite captured PCM");captured.Write(sample);}}
                frames++;PresentationTime.CaptureSeconds=frames/30.0;
            }catch(Exception error){Finish(error);}
        }
        static void Finish(Exception error)
        {
            SessionState.SetBool(Active,false);if(audioStarted)AudioRenderer.Stop();captured?.Dispose();speech?.Dispose();PresentationTime.Capturing=false;Time.captureDeltaTime=0;
            File.WriteAllText(Path.Combine(Output,"unity-playback-verification.json"),new JObject{["result"]=error==null?"passed":"failed",["scope"]="real imported authored PCM through production LocalSpeechClient and Unity AudioRenderer; not physical-headset qualification",["capture_and_normal_runtime_completion"]=completed==3,["interruption_fade_150ms"]=fadeVerified,["repeated_retirement_preserves_fade_deadline"]=repeatedFadeVerified,["hard_cancel_overrides_fade"]=hardCancelVerified,["inventory"]=inventory,["manifest_sha256"]=AuthoredNarrationCatalogue.Current.ManifestSha256,["started"]=started,["completed"]=completed,["cancelled"]=2,["capture_frames"]=frames,["sample_rate"]=AudioSettings.outputSampleRate,["max_envelope"]=maxEnvelope,["receipts"]=receipts,["error"]=error?.ToString()}.ToString());
            if(error!=null)Debug.LogException(error);else Debug.Log("RERUN_XR_AUTHORED_NARRATION_PASS "+Output);EditorApplication.Exit(error==null?0:1);
        }
    }
    public sealed class AuthoredNarrationFrameDriver:MonoBehaviour
    {
        public Action Tick;void LateUpdate()=>Tick?.Invoke();
    }
}
#endif
