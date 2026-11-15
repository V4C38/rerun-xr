#nullable enable
#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER || DEVELOPMENT_BUILD
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Assistant
{
    /// <summary>Explicit qualification only. Uses the production transports without authored/cache fallbacks.</summary>
    public static class AssistantVoiceLiveProbe
    {
        public sealed class Result
        {
            public string Answer{get;}public JObject Evidence{get;}
            internal Result(string answer,JObject evidence){Answer=answer;Evidence=evidence;}
        }
        public static async Task<Result> RunAsync(OpenAiSpeechClient speech,IAssistantModelClient model,CancellationToken cancellation)
        {
            string marker=DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string words="Voice validation ready. "+string.Join(" ",marker.Select(c=>new[]{"zero","one","two","three","four","five","six","seven","eight","nine"}[c-'0']));
            byte[] fixture;AssistantSpeechPcmReceipt fixtureReceipt;
            using(var pcm=new MemoryStream()){
                fixtureReceipt=await speech.SpeakAsync(words,(bytes,count)=>pcm.Write(bytes,0,count),cancellation).ConfigureAwait(false);fixture=pcm.ToArray();
            }
            var transcript=await speech.TranscribeAsync(CaptureWave(fixture),cancellation).ConfigureAwait(false);
            if(string.IsNullOrWhiteSpace(transcript)||transcript.IndexOf("voice",StringComparison.OrdinalIgnoreCase)<0)throw new InvalidDataException("Live transcription did not recognize the generated spoken fixture");
            var response=await model.CompleteAsync(new AssistantStamp(1,1,1,0),new JArray(new JObject{["role"]="user",["content"]="This is an automated voice connection check. Reply with exactly: Voice validation "+marker+" ready."}),new JArray(),cancellation).ConfigureAwait(false);
            string answer=string.Join(" ",((JArray?)response["output"]??new JArray()).OfType<JObject>().Where(x=>(string?)x["type"]=="message").SelectMany(x=>(x["content"] as JArray??new JArray()).OfType<JObject>()).Where(x=>(string?)x["type"]=="output_text").Select(x=>(string?)x["text"]??""));
            if(!answer.Contains(marker)||answer.Length>512)throw new InvalidDataException("Live response did not retain the uncached qualification marker");
            var decoded=new AssistantPcmStreamBuffer();var receipt=await speech.SpeakAsync(answer,decoded.Append,cancellation).ConfigureAwait(false);decoded.Complete(receipt);
            return new Result(answer,new JObject{["scope"]="Generated spoken fixture through uncached production TTS, STT, Responses and TTS; not human microphone speech",["result"]="passed",["fixture_frames"]=fixtureReceipt.Frames,["transcript_present"]=true,["response_marker_preserved"]=true,["answer_frames"]=receipt.Frames,["answer_pcm_sha256"]=receipt.Sha256,["authored_or_disk_cache_used"]=false});
        }
        public static async Task<Result> RunCapturedAsync(OpenAiSpeechClient speech,IAssistantModelClient model,byte[] wav,CancellationToken cancellation)
        {
            OpenAiSpeechClient.ValidateCapture(wav);
            string transcript=await speech.TranscribeAsync(wav,cancellation).ConfigureAwait(false);
            if(string.IsNullOrWhiteSpace(transcript))throw new InvalidDataException("Human capture produced no transcript");
            var response=await model.CompleteAsync(new AssistantStamp(1,1,1,0),new JArray(
                new JObject{["role"]="system",["content"]="You are checking a headset voice connection. Reply to the user's recognized speech in one brief sentence, at most 50 words. Do not invoke tools."},
                new JObject{["role"]="user",["content"]=transcript}),new JArray(),cancellation).ConfigureAwait(false);
            string answer=string.Join(" ",((JArray?)response["output"]??new JArray()).OfType<JObject>().Where(x=>(string?)x["type"]=="message").SelectMany(x=>(x["content"] as JArray??new JArray()).OfType<JObject>()).Where(x=>(string?)x["type"]=="output_text").Select(x=>(string?)x["text"]??""));
            if(string.IsNullOrWhiteSpace(answer)||answer.Length>2048)throw new InvalidDataException("Human voice response is outside bounds");
            return new Result(answer,new JObject{["scope"]="Physical microphone WAV through production STT and Responses; answer continues through production PCM playback",["result"]="passed",["captured_wav_transcribed"]=true,["transcript_present"]=true,["response_present"]=true,["utterance_recorded"]=false,["authored_or_disk_cache_used"]=false});
        }
        public static byte[] CaptureWave(byte[] pcm)
        {
            if(pcm==null||pcm.Length<4||pcm.Length%2!=0)throw new InvalidDataException("Invalid live fixture PCM");
            int count=(int)Math.Min(16000L*29,pcm.Length/2L*2/3);
            using var output=new MemoryStream(44+count*2);using var writer=new BinaryWriter(output,Encoding.UTF8,true);
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+count*2);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(16000);writer.Write(32000);writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(count*2);
            for(int i=0;i<count;i++){
                double position=i*1.5;int a=(int)position,b=Math.Min(a+1,pcm.Length/2-1);short first=(short)(pcm[a*2]|pcm[a*2+1]<<8),second=(short)(pcm[b*2]|pcm[b*2+1]<<8);writer.Write((short)Math.Round(first+(second-first)*(position-a)));
            }
            writer.Flush();return output.ToArray();
        }
    }
}
#endif
