using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed class LocalSpeechTranscriptTiming
    {
        public string[] Tokens{get;}
        public double[] TokenStarts{get;}
        public double CaptureStartedAt{get;}
        public double UncertaintySeconds{get;}
        internal LocalSpeechTranscriptTiming(string[] tokens,double[] starts,double captured,double uncertainty){Tokens=tokens;TokenStarts=starts;CaptureStartedAt=captured;UncertaintySeconds=uncertainty;}
    }
    /// <summary>Real local speech transport. Editor/non-Android never substitutes fake speech.</summary>
    public sealed class LocalSpeechClient : IDisposable
    {
        public bool Ready { get; private set; }
        public bool Listening { get; private set; }
        public bool Busy => generating || output != null && output.isPlaying || segments.Count != 0;
        public string Status { get; private set; } = "Connect to a trusted host once to set up local voice";
        public string PartialTranscript { get; private set; } = "";
        public LocalSpeechTranscriptTiming LastTranscriptTiming{get;private set;}
        public float Envelope { get; private set; }
        public event Action<string> Transcript;
        public event Action PlaybackStarted;
        public event Action PlaybackPaused;
        public event Action<string> PlaybackSegmentStarted;
        public event Action Completed;
        public event Action<string> Failed;
        readonly AudioSource output;
        readonly float[] envelope = new float[256];
        readonly Queue<string> segments = new Queue<string>();
        AudioClip ownedClip;
        long generation;
        bool generating, playing, disposed,playbackReported;
        double playbackDeadline;
        string language="en",cacheRoot,currentSegment;
        Task<DecodedSpeech> decoding;
        long decodingGeneration;
        double androidClockOffset,clockUncertainty;bool calibrated;
        sealed class DecodedSpeech { internal float[] Samples; internal int Rate; }
#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject bridge;
#endif
        public LocalSpeechClient(AudioSource source)
        {
            output=source;output.playOnAwake=false;output.loop=false;output.spatialBlend=.65f;output.rolloffMode=AudioRolloffMode.Linear;output.minDistance=1;output.maxDistance=8;
        }
        public void Configure(string root,string expectedManifestSha256)
        {
            if(disposed)throw new ObjectDisposedException(nameof(LocalSpeechClient));
            Cancel();Ready=false;
#if UNITY_ANDROID && !UNITY_EDITOR
            try {
                using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");
                bridge?.Call("dispose");bridge?.Dispose();bridge=new AndroidJavaObject("io.rerun.xr.assistant.SpeechBridge",activity);
                using(var cache=activity.Call<AndroidJavaObject>("getCacheDir"))cacheRoot=Path.Combine(cache.Call<string>("getCanonicalPath"),"assistant-speech");
                if(string.IsNullOrEmpty(root)){using var files=activity.Call<AndroidJavaObject>("getFilesDir");root=Path.Combine(files.Call<string>("getCanonicalPath"),"Speech");}
                bridge.Call("configure",root,expectedManifestSha256);Status="Preparing local voice";
            } catch(Exception error){Error("Local voice unavailable: "+error.GetType().Name);}
#else
            Status="Local voice requires Android and a verified speech pack";
#endif
        }
        public void StartListening()
        {
            if(!Ready){Error(Status);return;}Cancel();Listening=true;PartialTranscript="";
#if UNITY_ANDROID && !UNITY_EDITOR
            double before=Time.realtimeSinceStartupAsDouble;double android=bridge.Call<double>("monotonicSeconds");double after=Time.realtimeSinceStartupAsDouble;
            androidClockOffset=(before+after)*.5-android;clockUncertainty=(after-before)*.5+.005;calibrated=(!double.IsNaN(androidClockOffset)&&!double.IsInfinity(androidClockOffset))&&after>=before&&after-before<.15;
            bridge.Call("listen",generation);
#endif
        }
        public void FinishListening()
        {
            if(!Listening)return;
#if UNITY_ANDROID && !UNITY_EDITOR
            bridge?.Call("finishListening",generation);
#endif
        }
        public bool Speak(string text,string speechLanguage)
        {
            if(!Ready||string.IsNullOrWhiteSpace(text))return false;
            if(speechLanguage!="en"&&speechLanguage!="zh")throw new ArgumentException("Unsupported speech language");
            Cancel();speechLanguage=SpeechLanguagePolicy.Resolve(text,speechLanguage);language=speechLanguage;
            // Bound native work per sentence. All text is spoken; long replies are split, never truncated.
            int start=0;
            int captionLimit=speechLanguage=="zh"||System.Linq.Enumerable.Any(text,c=>c>=0x4e00&&c<=0x9fff)?60:110;
            while(start<text.Length){int count=Math.Min(captionLimit,text.Length-start);if(start+count<text.Length){int end=text.LastIndexOfAny(new[]{'.','!','?',',','。','！','？','，',' ','\n'},start+count-1,count);if(end>=start+20)count=end-start+1;}var part=text.Substring(start,count).Trim();if(part.Length>0)segments.Enqueue(part);start+=count;}
            if(segments.Count>256){Cancel();Error("Speech reply exceeds the local voice limit");return false;}
            NextSegment();return true;
        }
        void NextSegment()
        {
            if(segments.Count==0){ReleaseAudioFocus();Completed?.Invoke();return;}
            generating=true;generation++;
#if UNITY_ANDROID && !UNITY_EDITOR
            currentSegment=segments.Dequeue();bridge.Call("speak",generation,currentSegment,language);
#else
            segments.Clear();generating=false;
#endif
        }
        public void Pump(float dt)
        {
            if(disposed)return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if(bridge!=null)for(int i=0;i<8;i++){var json=bridge.Call<string>("poll");if(string.IsNullOrEmpty(json))break;try{Receive(JObject.Parse(json));}catch(Exception){Error("Invalid local voice result");}}
#endif
            if(decoding!=null&&decoding.IsCompleted){var work=decoding;decoding=null;if(work.IsFaulted){Error("Local voice audio could not be read");}else if(!work.IsCanceled&&decodingGeneration==generation){
#if UNITY_ANDROID && !UNITY_EDITOR
                if(bridge==null||!bridge.Call<bool>("requestAudioFocus",generation)){Error("Speech audio is unavailable while another app has focus");return;}
#endif
                var audio=work.Result;if(ownedClip!=null)UnityEngine.Object.Destroy(ownedClip);ownedClip=AudioClip.Create("Local narrator speech",audio.Samples.Length,1,audio.Rate,false);ownedClip.SetData(audio.Samples,0);output.clip=ownedClip;output.Play();playing=true;playbackReported=false;playbackDeadline=Time.realtimeSinceStartupAsDouble+2;generating=false;}}
            if(playing&&!playbackReported&&output.isPlaying&&output.timeSamples>0){playbackReported=true;PlaybackStarted?.Invoke();PlaybackSegmentStarted?.Invoke(currentSegment);}
            if(playing&&!playbackReported&&Time.realtimeSinceStartupAsDouble>playbackDeadline){Error("Speech playback did not start");return;}
            if(playing&&playbackReported&&!output.isPlaying){playing=false;if(segments.Count>0)PlaybackPaused?.Invoke();output.clip=null;if(ownedClip!=null){UnityEngine.Object.Destroy(ownedClip);ownedClip=null;}NextSegment();}
            float level=0;if(output.isPlaying){output.GetOutputData(envelope,0);foreach(var sample in envelope)level+=sample*sample;level=Mathf.Clamp01(Mathf.Sqrt(level/envelope.Length)*5);}
            Envelope=Mathf.Lerp(Envelope,level,1-Mathf.Exp(-Mathf.Max(0,dt)*20));
        }
        void Receive(JObject value)
        {
            string kind=(string)value["type"];long id=(long?)value["generation"]??-1;
            if(kind=="ready"){Ready=true;Status="Local voice ready";return;}
            if(kind=="unavailable"||kind=="configuration_error"){Ready=false;Error((string)value["message"]??"Local voice unavailable");return;}
            if(kind=="error"){if(id==-1||id==generation)Error((string)value["message"]??"Local voice failed");return;}
            if(id!=generation){if(kind=="audio")DeleteOwnedOutput((string)value["path"]);return;}
            if(kind=="partial"){PartialTranscript=(string)value["message"]??"";return;}
            if(kind=="transcript"){Listening=false;PartialTranscript=(string)value["text"]??"";LastTranscriptTiming=ReadTiming(value);if(string.IsNullOrWhiteSpace(PartialTranscript)){Error("No speech was heard");return;}Transcript?.Invoke(PartialTranscript);return;}
            if(kind=="audio"){
                string path=CheckedOutput((string)value["path"]);decodingGeneration=id;
                if(decoding!=null)throw new InvalidOperationException("Overlapping local speech decode");
                decoding=Task.Run(()=>{try{return ReadWave(path);}finally{File.Delete(path);}});
            }
        }
        LocalSpeechTranscriptTiming ReadTiming(JObject value)
        {
            // Only an actual microphone frame clock can refine the activation-locked reference.
            double nativeUncertainty=(double?)value["capture_uncertainty_seconds"]??1;
            if(!calibrated||(string)value["capture_timing_kind"]!="hardware_frame_clock"||double.IsNaN(nativeUncertainty)||double.IsInfinity(nativeUncertainty)||nativeUncertainty<0||nativeUncertainty>.1||!long.TryParse((string)value["capture_started_ns"],out var nativeStart)||nativeStart<=0||!(value["tokens"] is JArray tokens)||!(value["token_seconds"] is JArray offsets)||tokens.Count==0||tokens.Count>2048||tokens.Count!=offsets.Count)return null;
            double captured=nativeStart/1e9+androidClockOffset;if(captured>Time.realtimeSinceStartupAsDouble||captured<Time.realtimeSinceStartupAsDouble-35)return null;
            var words=new string[tokens.Count];var starts=new double[tokens.Count];double previous=-1;
            for(int i=0;i<tokens.Count;i++){double offset=(double)offsets[i];if((double.IsNaN(offset)||double.IsInfinity(offset))||offset<previous||offset<0||offset>32)return null;words[i]=(string)tokens[i];starts[i]=captured+offset;previous=offset;}
            return new LocalSpeechTranscriptTiming(words,starts,captured,clockUncertainty+nativeUncertainty);
        }
        string CheckedOutput(string path)
        {
            if(string.IsNullOrEmpty(cacheRoot)||string.IsNullOrEmpty(path)||!Path.GetFullPath(path).StartsWith(Path.GetFullPath(cacheRoot)+Path.DirectorySeparatorChar,StringComparison.Ordinal)||Path.GetExtension(path)!=".wav")throw new InvalidDataException("Speech output escaped its cache");
            return path;
        }
        void DeleteOwnedOutput(string path){try{File.Delete(CheckedOutput(path));}catch(Exception){}}
        static DecodedSpeech ReadWave(string path)
        {
            var file=new FileInfo(path);if(!file.Exists||file.Length<44||file.Length>9*1024*1024)throw new InvalidDataException("Speech WAV exceeds bound");
            using var reader=new BinaryReader(File.OpenRead(path));
            if(new string(reader.ReadChars(4))!="RIFF"){throw new InvalidDataException("Invalid speech WAV");}reader.ReadUInt32();if(new string(reader.ReadChars(4))!="WAVE")throw new InvalidDataException("Invalid speech WAV type");
            int rate=0,bits=0,format=0,channels=0;
            while(reader.BaseStream.Position+8<=reader.BaseStream.Length){string type=new string(reader.ReadChars(4));uint length=reader.ReadUInt32();long next=reader.BaseStream.Position+length+(length&1);if(next>reader.BaseStream.Length)throw new InvalidDataException("Truncated speech WAV");
                if(type=="fmt "){if(length<16)throw new InvalidDataException("Short speech format");format=reader.ReadUInt16();channels=reader.ReadUInt16();rate=reader.ReadInt32();reader.ReadUInt32();reader.ReadUInt16();bits=reader.ReadUInt16();}
                else if(type=="data"){if(format!=1||channels!=1||bits!=16||rate<8000||rate>96000||length%2!=0||length==0||length/2>rate*45)throw new InvalidDataException("Unsupported speech WAV format");var samples=new float[length/2];for(int i=0;i<samples.Length;i++)samples[i]=reader.ReadInt16()/32768f;return new DecodedSpeech{Samples=samples,Rate=rate};}
                reader.BaseStream.Position=next;
            }throw new InvalidDataException("Missing speech samples");
        }
        public void Cancel()
        {
            generation++;segments.Clear();generating=playing=Listening=playbackReported=false;PartialTranscript="";LastTranscriptTiming=null;calibrated=false;Envelope=0;output.Stop();output.clip=null;ReleaseAudioFocus();
            var obsolete=decoding;decoding=null;if(obsolete!=null)_=obsolete.ContinueWith(task=>{_ = task.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            if(ownedClip!=null){UnityEngine.Object.Destroy(ownedClip);ownedClip=null;}
#if UNITY_ANDROID && !UNITY_EDITOR
            bridge?.Call("cancel");
#endif
        }
        void ReleaseAudioFocus(){
#if UNITY_ANDROID && !UNITY_EDITOR
            bridge?.Call("releaseAudioFocus");
#endif
        }
        void Error(string reason){Cancel();Status=reason;Failed?.Invoke(reason);}
        public void Dispose(){if(disposed)return;Cancel();disposed=true;
#if UNITY_ANDROID && !UNITY_EDITOR
            bridge?.Call("dispose");bridge?.Dispose();bridge=null;
#endif
        }
    }
}
