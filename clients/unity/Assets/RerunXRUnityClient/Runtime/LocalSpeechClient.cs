using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed class LocalSpeechTranscriptTiming
    {
        public string[] Tokens{get;}public double[] TokenStarts{get;}public double CaptureStartedAt{get;}public double UncertaintySeconds{get;}
        internal LocalSpeechTranscriptTiming(string[] tokens,double[] starts,double captured,double uncertainty){Tokens=tokens;TokenStarts=starts;CaptureStartedAt=captured;UncertaintySeconds=uncertainty;}
    }
    /// <summary>One Unity PCM playback owner for authored cloud recordings and live cloud speech.</summary>
    public sealed class LocalSpeechClient:IDisposable
    {
        public bool Ready{get;private set;}public bool Listening{get;private set;}public bool Transcribing{get;private set;}
        public bool Busy=>generating||playing||FadingOut||Listening||Transcribing||segments.Count!=0;
        public bool FadingOut=>fadeRemaining>0;
        public bool FinishRequested{get;private set;}
        bool nativeListening;string lastNativeEvent="none",lastFailureCategory="none";long lastNativeGeneration=-1;bool lastNativeConfigurationMatches,lastNativeGenerationMatches,lastCaptureError;
        double microphoneStartDeadline;
        public string CaptureStage=>Transcribing?"transcribing":Listening?FinishRequested?"finishing":nativeListening?"listening":"starting":"idle";
        public JObject CaptureDiagnosticStatus=>new JObject{["stage"]=CaptureStage,["generation"]=generation,["ready"]=Ready,["listening"]=Listening,["transcribing"]=Transcribing,["finish_requested"]=FinishRequested,["last_native_event"]=lastNativeEvent,["last_native_generation"]=lastNativeGeneration,["last_native_configuration_matches"]=lastNativeConfigurationMatches,["last_native_generation_matches"]=lastNativeGenerationMatches,["last_error_present"]=lastCaptureError,["failure_category"]=lastFailureCategory,["transcription_task"]=transcription?.Status.ToString()??"none",["provider_diagnostic"]=cloud?.SafeRequestDiagnostic,["capture_admissions"]=CaptureAdmissionReceipt};
        void TraceCapture(string stage){
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            Debug.Log("RERUN_XR_VOICE stage="+stage+" generation="+generation+" listening="+Listening+" transcribing="+Transcribing);
#endif
        }
        string status="Voice is not configured in this build";
        public string Status{get=>UiLocalization.Text(status);private set=>status=UiLocalization.Original(value);}
        public string PartialTranscript{get;private set;}="";
        public LocalSpeechTranscriptTiming LastTranscriptTiming{get;private set;}
        public float Envelope{get;private set;}
        long validatedCaptures;int capturedSamples;
        public long CaptureAdmissionReceipt=>Interlocked.Read(ref validatedCaptures);
        public int CapturedSamplesLatest=>Volatile.Read(ref capturedSamples);
        public float PlaybackProgress=>PlaybackFramesTotal>0?Mathf.Clamp01((float)PlaybackFrames/PlaybackFramesTotal):0;
        public int PlaybackFrames{get;private set;}public int PlaybackFramesTotal{get;private set;}public int PlaybackSampleRate{get;private set;}
        public string PlaybackText=>currentSegment??"";public string PlaybackOrigin{get;private set;}="";public string PlaybackAssetId{get;private set;}="";public string PlaybackPcmSha256{get;private set;}="";public string LastCompletedAssetId{get;private set;}="";
        public long AuthoredColdStartReceipt{get;private set;}public long AuthoredResumeReceipt{get;private set;}
        public bool AuthoredPaused{get;private set;}int authoredPauseFrame;
        public long PlaybackStartReceipt{get;private set;}public long PlaybackCompletionReceipt{get;private set;}
        public bool CanSpeak(string text,string language)=>!disposed&&!string.IsNullOrWhiteSpace(text)&&(AuthoredNarrationCatalogue.Current.Contains(text,language)||cloud!=null);
        public event Action<string> Transcript;public event Action CaptureStopped;public event Action PlaybackStarted;public event Action PlaybackPaused;public event Action<string> PlaybackSegmentStarted;public event Action Completed;public event Action<string> Failed;
        readonly AudioSource output;readonly float[] envelope=new float[256];readonly Queue<string> segments=new Queue<string>();
        OpenAiSpeechClient cloud;CancellationTokenSource operation;Task<string> transcription;Task producer;AssistantPcmStreamBuffer stream;
        AudioClip ownedClip;long generation;bool generating,playing,disposed,playbackReported,buffering,resumePending;int writtenFrames;double playbackDeadline,playbackDspStart;
        string cacheRoot,captureIdentity,currentSegment;double captureDeadline,transcriptionDeadline;bool listenAfterFade;float fadeRemaining,fadeDuration,fadeStartVolume,unfadedVolume;long fadeGeneration;
        const int PrebufferFrames=4800;
#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject bridge;
#endif
        public LocalSpeechClient(AudioSource source)
        {
            output=source;unfadedVolume=output.volume;output.playOnAwake=false;output.loop=false;output.spatialBlend=.65f;output.rolloffMode=AudioRolloffMode.Linear;output.minDistance=1;output.maxDistance=8;
            ConfigureCloud();
        }
        public void Configure(string unusedRoot,string unusedManifest)=>ConfigureCloud();
        void ConfigureCloud()
        {
            if(disposed)throw new ObjectDisposedException(nameof(LocalSpeechClient));
            Cancel();cloud?.Dispose();cloud=null;Ready=false;
            try{
                var settings=Resources.Load<TextAsset>("RerunXR/OpenAIVoice");var privateConfiguration=Resources.Load<TextAsset>("RerunXRPrivate/OpenAI");
                if(settings==null||privateConfiguration==null){Status=UiLocalization.Text("Voice is not configured in this build");return;}
                cloud=OpenAiSpeechClient.FromPrivateConfiguration(privateConfiguration.text,OpenAiVoiceSettings.Parse(settings.text));
#if UNITY_ANDROID && !UNITY_EDITOR
                EnsureBridge();bridge.Call("configure");cacheRoot=bridge.Call<string>("captureRoot");captureIdentity=bridge.Call<string>("captureIdentity");
#endif
                Ready=true;Status=UiLocalization.Text("Voice ready");
            }catch(Exception){cloud?.Dispose();cloud=null;Status=UiLocalization.Text("Voice configuration is unavailable");}
        }
        public void StartListening()
        {
            if(!Ready){Error(Status);return;}if(FadingOut){listenAfterFade=true;return;}Cancel();operation=new CancellationTokenSource();Listening=true;FinishRequested=nativeListening=lastCaptureError=false;lastFailureCategory="none";microphoneStartDeadline=Time.realtimeSinceStartupAsDouble+8;captureDeadline=Time.realtimeSinceStartupAsDouble+35;TraceCapture("start_requested");PartialTranscript="";Status=UiLocalization.Text("Listening");
#if UNITY_ANDROID && !UNITY_EDITOR
            try{EnsureBridge();bridge.Call("listen",generation);}catch(Exception){Error(UiLocalization.Text("The microphone is unavailable"));}
#else
            Error("Voice capture requires the headset microphone");
#endif
        }
        public void FinishListening()
        {
            if(!Listening||FinishRequested)return;
            FinishRequested=true;captureDeadline=Math.Min(captureDeadline,Time.realtimeSinceStartupAsDouble+5);Status=UiLocalization.Text("Finishing recording");TraceCapture("finish_requested");
#if UNITY_ANDROID && !UNITY_EDITOR
            try{bridge?.Call("finishListening",generation);}catch(Exception){Error("Microphone capture transport failed");}
#endif
        }
        public bool PauseAuthored()
        {
            if(disposed||PlaybackOrigin!="authored"||!playing||output.clip==null)return false;
            if(AuthoredPaused)return true;
            authoredPauseFrame=Mathf.Clamp(output.timeSamples,0,output.clip.samples-1);PlaybackFrames=Math.Max(PlaybackFrames,authoredPauseFrame);
            output.Pause();AuthoredPaused=true;PlaybackPaused?.Invoke();return true;
        }
        public bool ResumeAuthored()
        {
            if(!AuthoredPaused||disposed||output.clip==null||PlaybackOrigin!="authored")return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            try{EnsureBridge();if(!bridge.Call<bool>("requestAudioFocus",generation)){Error("Speech audio focus is unavailable");return false;}}catch(Exception){Error("Speech audio focus is unavailable");return false;}
#endif
            output.timeSamples=authoredPauseFrame;output.UnPause();AuthoredPaused=false;AuthoredResumeReceipt++;
            playbackDspStart=AudioSettings.dspTime-authoredPauseFrame/(double)output.clip.frequency;playbackDeadline=PlaybackClock+2;
            // This is the same PCM owner, not another cold-start receipt.
            if(playbackReported)PlaybackStarted?.Invoke();return true;
        }
        public bool Speak(string text,string language)
        {
            if(disposed||string.IsNullOrWhiteSpace(text))return false;
            if(language!="en"&&language!="zh")throw new ArgumentException("Unsupported speech language");
            try{if(AuthoredNarrationCatalogue.Current.TryGet(text,language,out var authored)){
                Cancel();currentSegment=authored.Line.Text;PlaybackOrigin="authored";PlaybackAssetId=authored.Line.Id;PlaybackPcmSha256=authored.PcmSha256;
                return PlayClip(authored.Clip,authored.Clip.samples);
            }}catch(Exception){Error(UiLocalization.Text("Bundled narration is unavailable"));return false;}
            if(cloud==null)return false;Cancel();PlaybackOrigin="openai";
            if(text.Length>16384){Error("Speech reply exceeds the voice limit");return false;}
            int start=0;
            while(start<text.Length){int count=Math.Min(4096,text.Length-start);if(start+count<text.Length){int boundary=text.LastIndexOfAny(new[]{'.','!','?',',','。','！','？','，',' ','\n'},start+count-1,count);if(boundary>=start+2048)count=boundary-start+1;else if(char.IsHighSurrogate(text[start+count-1]))count--;}
                segments.Enqueue(text.Substring(start,count));start+=count;}
            NextSegment();return true;
        }
        void NextSegment()
        {
            if(segments.Count==0){ReleaseAudioFocus();Completed?.Invoke();return;}
            generation++;operation?.Dispose();operation=new CancellationTokenSource();currentSegment=segments.Dequeue();PlaybackFrames=PlaybackFramesTotal=0;PlaybackSampleRate=OpenAiSpeechClient.SampleRate;PlaybackPcmSha256="";
            generating=true;stream=new AssistantPcmStreamBuffer();writtenFrames=0;buffering=resumePending=false;producer=Produce(cloud,currentSegment,stream,operation.Token);
        }
        static async Task Produce(OpenAiSpeechClient client,string text,AssistantPcmStreamBuffer buffer,CancellationToken cancellation)
        {var receipt=await client.SpeakAsync(text,buffer.Append,cancellation).ConfigureAwait(false);cancellation.ThrowIfCancellationRequested();buffer.Complete(receipt);}
        public void Pump(float dt)
        {
            if(disposed)return;
            if(FadingOut){
                if(fadeGeneration!=generation){StopCanceledOutput();}
                else{fadeRemaining=Mathf.Max(0,fadeRemaining-Mathf.Max(0,dt));output.volume=fadeStartVolume*Mathf.SmoothStep(0,1,fadeRemaining/fadeDuration);if(fadeRemaining<=0||!output.isPlaying){bool startCapture=listenAfterFade;listenAfterFade=false;StopCanceledOutput();if(startCapture)StartListening();}}
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            if(bridge!=null)for(int i=0;i<8;i++){
                string value;try{value=bridge.Call<string>("poll");}catch(Exception){Error("Microphone capture transport failed");break;}
                if(string.IsNullOrEmpty(value))break;
                JObject decoded;try{decoded=DecodeCaptureEvent(value);}catch(Exception){Error("Microphone result decoding failed");break;}
                try{Receive(decoded);}catch(InvalidDataException){Error("Microphone capture admission failed","capture_admission_failed");}catch(Exception){Error("Microphone result callback failed","capture_callback_failed");}
            }
#endif
            if(Listening&&!nativeListening&&!FinishRequested&&Time.realtimeSinceStartupAsDouble>microphoneStartDeadline)Error("Microphone did not start. Please try again.","capture_start_timeout");
            if(Listening&&Time.realtimeSinceStartupAsDouble>captureDeadline)Error("Microphone capture timed out","capture_timeout");
            if(Transcribing&&Time.realtimeSinceStartupAsDouble>transcriptionDeadline)Error("Speech recognition timed out","transcription_timeout");
            if(transcription!=null&&transcription.IsCompleted){var work=transcription;transcription=null;Transcribing=false;
                if(work.IsFaulted)Error(ProviderMessage(work.Exception),"transcription_failed");else if(work.IsCanceled)Error("Speech recognition was canceled");else if(string.IsNullOrWhiteSpace(work.Result))Error(UiLocalization.Text("No speech was heard. Click the sphere to try again."));else{TraceCapture("transcript_ready");PartialTranscript=work.Result;LastTranscriptTiming=null;try{Transcript?.Invoke(work.Result);}catch(Exception){Error("Speech transcript callback failed");}}}
            if(stream!=null)PumpStream();else PumpAuthored();
            float level=0;if(output.isPlaying){output.GetOutputData(envelope,0);foreach(float sample in envelope)level+=sample*sample;level=Mathf.Clamp01(Mathf.Sqrt(level/envelope.Length)*5);}
            Envelope=Mathf.Lerp(Envelope,level,1-Mathf.Exp(-Mathf.Max(0,dt)*20));
        }
        void PumpStream()
        {
            if(producer.IsFaulted){Error(ProviderMessage(producer.Exception));return;}if(producer.IsCanceled){Error("Speech generation was canceled");return;}
            int position=playing?output.timeSamples:0;
            if(playing&&!buffering){PlaybackFrames=Math.Max(PlaybackFrames,Math.Min(position,writtenFrames));
                var known=stream.CompletedReceipt();if(position>writtenFrames&&(known==null||writtenFrames<known.Frames)){PauseStream();output.timeSamples=writtenFrames;position=writtenFrames;}}
            for(int i=0;i<16&&stream.TryRead(out var block);i++){
                if(ownedClip==null)ownedClip=AudioClip.Create("Cloud narrator speech",OpenAiSpeechClient.MaximumPcmFrames,1,OpenAiSpeechClient.SampleRate,false);
                if(writtenFrames+block.Length>OpenAiSpeechClient.MaximumPcmFrames||!ownedClip.SetData(block,writtenFrames)){Error("Speech audio could not be buffered");return;}writtenFrames+=block.Length;
            }
            var receipt=stream.CompletedReceipt();if(receipt!=null){PlaybackFramesTotal=receipt.Frames;PlaybackPcmSha256=receipt.Sha256;}
            if(!playing&&ownedClip!=null&&stream.Audible()&&(writtenFrames>=PrebufferFrames||receipt!=null)){
                if(!PlayClip(ownedClip,receipt?.Frames??0))return;
            }
            if(!playing)return;
            if(playbackReported&&!buffering&&!output.isPlaying){
                if(receipt!=null&&receipt.Frames==OpenAiSpeechClient.MaximumPcmFrames&&writtenFrames==receipt.Frames&&output.isActiveAndEnabled&&!AudioListener.pause&&AudioSettings.dspTime+.01>=playbackDspStart+receipt.Frames/(double)OpenAiSpeechClient.SampleRate)PlaybackFrames=receipt.Frames;
                else{Error("Speech playback stopped before completion");return;}
            }
            if(receipt!=null&&writtenFrames==receipt.Frames&&playbackReported&&PlaybackFrames>=receipt.Frames&&AudioSettings.dspTime+.01>=playbackDspStart+receipt.Frames/(double)OpenAiSpeechClient.SampleRate){output.Stop();FinishPlayback();return;}
            if(buffering){if(writtenFrames-PlaybackFrames>=PrebufferFrames||receipt!=null&&writtenFrames>PlaybackFrames){output.timeSamples=PlaybackFrames;output.UnPause();buffering=false;resumePending=true;playbackDspStart=AudioSettings.dspTime-PlaybackFrames/(double)OpenAiSpeechClient.SampleRate;}return;}
            ObserveStart();
            if(!playing)return;
            if(receipt!=null&&writtenFrames==receipt.Frames&&PlaybackFrames>=receipt.Frames&&AudioSettings.dspTime+.01>=playbackDspStart+receipt.Frames/(double)OpenAiSpeechClient.SampleRate){output.Stop();FinishPlayback();return;}
            if(playbackReported&&receipt==null&&writtenFrames-output.timeSamples<PrebufferFrames)PauseStream();
        }
        void PauseStream(){if(buffering)return;output.Pause();buffering=true;if(playbackReported)PlaybackPaused?.Invoke();}
        void ObserveStart()
        {
            if(playing&&output.isPlaying)PlaybackFrames=Math.Max(PlaybackFrames,Math.Min(output.timeSamples,stream!=null?writtenFrames:PlaybackFramesTotal));
            if(playing&&output.isPlaying&&PlaybackFrames>0&&(!playbackReported||resumePending)){
                if(!playbackReported&&PlaybackOrigin=="authored")AuthoredColdStartReceipt++;playbackReported=true;resumePending=false;playbackDspStart=AudioSettings.dspTime-PlaybackFrames/(double)output.clip.frequency;PlaybackStartReceipt++;PlaybackStarted?.Invoke();PlaybackSegmentStarted?.Invoke(currentSegment);
            }
            if(playing&&!playbackReported&&PlaybackClock>playbackDeadline)Error("Speech playback did not start");
        }
        void PumpAuthored()
        {
            if(!playing||AuthoredPaused)return;ObserveStart();if(!playing)return;
            if(playbackReported&&!output.isPlaying){
                if(!output.isActiveAndEnabled||AudioListener.pause||AudioSettings.dspTime+.01<playbackDspStart+PlaybackFramesTotal/(double)output.clip.frequency){Error("Speech playback stopped before completion");return;}
                FinishPlayback();
            }
        }
        void FinishPlayback()
        {
            PlaybackFrames=PlaybackFramesTotal;playing=generating=false;PlaybackCompletionReceipt++;LastCompletedAssetId=PlaybackAssetId;
            if(segments.Count>0)PlaybackPaused?.Invoke();output.clip=null;if(ownedClip!=null){UnityEngine.Object.Destroy(ownedClip);ownedClip=null;}stream=null;producer=null;NextSegment();
        }
        static double PlaybackClock=>PresentationTime.Capturing?AudioSettings.dspTime:Time.realtimeSinceStartupAsDouble;
        bool PlayClip(AudioClip clip,int frames)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try{EnsureBridge();if(!bridge.Call<bool>("requestAudioFocus",generation)){Error("Speech audio is unavailable while another app has focus");return false;}}catch(Exception){Error("Speech audio focus is unavailable");return false;}
#endif
            output.clip=clip;PlaybackFrames=0;PlaybackFramesTotal=frames;PlaybackSampleRate=clip.frequency;output.Play();playing=true;playbackReported=false;playbackDeadline=PlaybackClock+2;generating=false;return true;
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        void EnsureBridge()
        {
            if(bridge!=null)return;using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");bridge=new AndroidJavaObject("io.rerun.xr.assistant.SpeechBridge",activity);
            cacheRoot=bridge.Call<string>("captureRoot");captureIdentity=bridge.Call<string>("captureIdentity");
        }
#endif
        static JObject DecodeCaptureEvent(string text)
        {
            if(string.IsNullOrEmpty(text)||text.Length>4096)throw new InvalidDataException("Microphone event exceeds bounds");
            var value=JObject.Parse(text);
            if(value["configuration_id"]?.Type!=JTokenType.String||((string)value["configuration_id"]).Length>64||value["type"]?.Type!=JTokenType.String||((string)value["type"]).Length>48||value["generation"]?.Type!=JTokenType.Integer||!long.TryParse(value["generation"].ToString(),out _))throw new InvalidDataException("Microphone event schema is invalid");
            return value;
        }
        void Receive(JObject value)
        {
            string type=(string)value["type"];long id=(long?)value["generation"]??-1;
            lastNativeEvent=type=="ready"||type=="listening"||type=="recording"||type=="input_empty"||type=="error"||type=="unavailable"||type=="configuration_error"||type=="transport_error"||type=="decoding_error"?type:"unknown";
            lastNativeGeneration=id;lastNativeConfigurationMatches=(string)value["configuration_id"]==captureIdentity;lastNativeGenerationMatches=id==generation;
            TraceCapture("native_"+lastNativeEvent);
            if(!lastNativeConfigurationMatches)return;
            if(type=="ready")return;
            if(type=="unavailable"||type=="configuration_error"){
                if(id==generation&&Listening)Error(UiLocalization.Text("The microphone is unavailable"));
                else if(id<0&&!Listening&&!Transcribing)Status=UiLocalization.Text("The microphone is unavailable");
                return;
            }
            if(id!=generation){if(type=="recording")DeleteCapture((string)value["path"],id);return;}
            if(type=="transport_error"){Error("Microphone capture transport failed");return;}
            if(type=="decoding_error"){Error("Microphone result decoding failed");return;}
            if(type=="listening"){if(Listening){nativeListening=true;Status=UiLocalization.Text("Listening");TraceCapture("capture_started");}return;}
            if(type=="error"){Error(UiLocalization.Text("The microphone is unavailable"));return;}
            if(type=="input_empty"){if(!Listening||Transcribing)return;Listening=false;CaptureStopped?.Invoke();Error(UiLocalization.Text("No speech was heard. Click the sphere to try again."));return;}
            if(type=="recording"){
                if(!Listening||Transcribing)return;
                try{
                if(!long.TryParse(value["samples"]?.ToString(),out long samples)||!long.TryParse(value["speech_frames"]?.ToString(),out long voiced))throw new InvalidDataException("Capture frame metadata is invalid");
                if(value["sample_rate"]?.Type!=JTokenType.Integer||value["samples"]?.Type!=JTokenType.Integer||value["speech_frames"]?.Type!=JTokenType.Integer||value["has_speech"]?.Type!=JTokenType.Boolean||value["sample_rate"].ToString()!="16000"||samples<1600||samples>480000||voiced<0||voiced>samples)throw new InvalidDataException("Capture metadata is outside bounds");
                string path=CheckedCapture((string)value["path"],id);Listening=false;
                if((bool?)value["has_speech"]!=true||(long?)value["speech_frames"]<1600){DeleteCapture(path);CaptureStopped?.Invoke();Error(UiLocalization.Text("No speech was heard. Click the sphere to try again."));return;}
                Transcribing=true;nativeListening=false;TraceCapture("transcription_started");transcriptionDeadline=Time.realtimeSinceStartupAsDouble+90;Status=UiLocalization.Text("Understanding your question");long expected=generation;try{CaptureStopped?.Invoke();}catch(Exception){DeleteCapture(path,expected);throw;}if(expected!=generation||disposed){DeleteCapture(path,expected);return;}
                transcription=TranscribeCapture(cloud,path,expected,operation.Token);
                }catch{DeleteCapture(value["path"]?.Type==JTokenType.String?(string)value["path"]:null,id);throw;}
            }
        }
        async Task<string> TranscribeCapture(OpenAiSpeechClient provider,string path,long captureGeneration,CancellationToken cancellation)
        {
            // Admission captures immutable ownership before asynchronous work or reconfiguration.
            var owned=new OwnedCapture(cacheRoot,captureIdentity,path,captureGeneration);
            try{var bytes=await Task.Run(()=>ReadCapture(owned.Path),cancellation).ConfigureAwait(false);cancellation.ThrowIfCancellationRequested();Volatile.Write(ref capturedSamples,(bytes.Length-44)/2);Interlocked.Increment(ref validatedCaptures);return await provider.TranscribeAsync(bytes,cancellation).ConfigureAwait(false);}finally{owned.Delete();}
        }
        sealed class OwnedCapture
        {
            readonly string root,identity;readonly long generation;
            internal readonly string Path;
            internal OwnedCapture(string root,string identity,string path,long generation){this.root=root;this.identity=identity;this.generation=generation;Path=CheckedCapturePath(root,identity,path,generation);}
            internal void Delete(){try{File.Delete(CheckedCapturePath(root,identity,Path,generation));}catch(Exception){}}
        }
        internal static byte[] ReadCapture(string path)
        {
            var info=new FileInfo(path);if(!info.Exists||info.Length<44||info.Length>OpenAiSpeechClient.MaximumCaptureBytes)throw new InvalidDataException("Capture exceeds its bounds");
            var bytes=File.ReadAllBytes(path);OpenAiSpeechClient.ValidateCapture(bytes);return bytes;
        }
        string CheckedCapture(string path,long captureGeneration)=>CheckedCapturePath(cacheRoot,captureIdentity,path,captureGeneration);
        internal static string CheckedCapturePath(string cacheRoot,string captureIdentity,string path,long captureGeneration)
        {
            if(captureGeneration<0||string.IsNullOrEmpty(cacheRoot)||string.IsNullOrEmpty(captureIdentity)||string.IsNullOrEmpty(path))throw new InvalidDataException("Capture has no owner");
            string expected=Path.Combine(cacheRoot,"capture-"+captureIdentity+"-"+captureGeneration+".wav");
            if(!string.Equals(path,expected,StringComparison.Ordinal)||!string.Equals(Path.GetFullPath(path),expected,StringComparison.Ordinal))throw new InvalidDataException("Capture escaped its owner");
            var info=new FileInfo(path);if(info.Exists&&(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Capture is a link");
            return path;
        }
        void DeleteCapture(string path,long? captureGeneration=null){try{File.Delete(CheckedCapture(path,captureGeneration??generation));}catch(Exception){}}
        static string ProviderMessage(Exception error)
        {
            if(error is AggregateException aggregate)error=aggregate.Flatten().InnerException;
            if(error is InvalidDataException||error is IOException)return UiLocalization.Text("Microphone audio content is invalid");
            if(error is AssistantProviderException provider){if(provider.Code=="invalid_audio")return UiLocalization.Text("Microphone audio content is invalid");if(provider.Code=="authentication_failed")return UiLocalization.Text("Voice access was rejected. Update the private app configuration.");if(provider.Code=="rate_limited")return UiLocalization.Text("The voice service is busy. Please try again shortly.");if(provider.Code=="input_empty")return UiLocalization.Text("No speech was heard. Click the sphere to try again.");if(provider.Code=="request_rejected")return UiLocalization.Text("The voice service rejected the request. Please try again.");if(provider.Code=="service_unavailable")return UiLocalization.Text("The voice service is temporarily unavailable. Please try again shortly.");if(provider.Code=="invalid_response")return UiLocalization.Text("The voice service returned an invalid response. Please try again.");if(provider.Code=="timeout")return UiLocalization.Text("The voice service took too long. Please try again.");}
            // Provider errors derive from InvalidOperationException; preserve their actionable categories first.
            if(error is NullReferenceException||error is InvalidOperationException&&error is not AssistantProviderException)return UiLocalization.Text("Voice processing failed. Please try again.");
            return UiLocalization.Text("Cannot reach the voice service. Check your internet connection.");
        }
        static void ObserveFailure(Task task){if(task!=null)_=task.ContinueWith(value=>{_ = value.Exception;},TaskContinuationOptions.OnlyOnFaulted);}
        /// <summary>Invalidates pending work immediately. A deliberate interruption may retain only its old output for a short fade.</summary>
        public void Cancel(float fadeSeconds=0)
        {
            listenAfterFade=false;bool wasFading=FadingOut;if(!wasFading)unfadedVolume=output.volume;
            AuthoredPaused=false;authoredPauseFrame=0;generation++;FinishRequested=nativeListening=false;operation?.Cancel();operation?.Dispose();operation=null;stream?.Cancel();stream=null;ObserveFailure(transcription);ObserveFailure(producer);transcription=null;producer=null;segments.Clear();generating=playing=Listening=Transcribing=playbackReported=buffering=resumePending=false;PlaybackFrames=PlaybackFramesTotal=PlaybackSampleRate=0;PlaybackOrigin=PlaybackAssetId=PlaybackPcmSha256="";currentSegment=null;PartialTranscript="";LastTranscriptTiming=null;Envelope=0;
            if(fadeSeconds>0&&output.isPlaying&&output.clip!=null){
                if(!wasFading){fadeStartVolume=output.volume;fadeRemaining=fadeDuration=Mathf.Min(.15f,fadeSeconds);}fadeGeneration=generation;
            }else StopCanceledOutput();
#if UNITY_ANDROID && !UNITY_EDITOR
            try{bridge?.Call("cancel");}catch(Exception){TraceCapture("cancel_transport_failed");}
#endif
        }
        void StopCanceledOutput()
        {
            listenAfterFade=false;fadeRemaining=0;output.Stop();output.clip=null;output.volume=unfadedVolume;ReleaseAudioFocus();
            if(ownedClip!=null){UnityEngine.Object.Destroy(ownedClip);ownedClip=null;}
        }
        void ReleaseAudioFocus(){
#if UNITY_ANDROID && !UNITY_EDITOR
            try{bridge?.Call("releaseAudioFocus");}catch(Exception){TraceCapture("focus_release_transport_failed");}
#endif
        }
        void Error(string reason,string category="voice_failure"){TraceCapture("failed_"+category);Cancel();lastCaptureError=true;lastFailureCategory=category;Status=reason;try{Failed?.Invoke(Status);}catch(Exception){Status="Speech error callback failed";}}
        public void Dispose(){if(disposed)return;Cancel();disposed=true;cloud?.Dispose();cloud=null;
#if UNITY_ANDROID && !UNITY_EDITOR
            try{bridge?.Call("dispose");}catch(Exception){TraceCapture("dispose_transport_failed");}bridge?.Dispose();bridge=null;
#endif
        }
    }
}
