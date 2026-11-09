using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>One source for authored UI copy and verified bundled PCM. No runtime inference dependency.</summary>
    public sealed class AuthoredNarrationCatalogue
    {
        public sealed class Line
        {
            public string Id{get;}public string Text{get;}public string Language{get;}public string Kind{get;}
            internal Line(JObject row){Id=(string)row["id"];Text=(string)row["text"];Language=(string)row["language"];Kind=(string)row["kind"];}
        }
        public sealed class Recording
        {
            public Line Line{get;}public AudioClip Clip{get;}public string PcmSha256{get;}
            internal Recording(Line line,AudioClip clip,string hash){Line=line;Clip=clip;PcmSha256=hash;}
        }
        static AuthoredNarrationCatalogue current;
        public static AuthoredNarrationCatalogue Current=>current??(current=new AuthoredNarrationCatalogue());
        readonly Dictionary<string,Line> lines=new Dictionary<string,Line>(StringComparer.Ordinal);
        readonly Dictionary<string,JObject> clips=new Dictionary<string,JObject>(StringComparer.Ordinal);
        readonly Dictionary<string,Recording> loaded=new Dictionary<string,Recording>(StringComparer.Ordinal);
        readonly Dictionary<string,string> byText=new Dictionary<string,string>(StringComparer.Ordinal);
        public string ManifestSha256{get;}
        public IEnumerable<Line> Lines=>lines.Values;
        AuthoredNarrationCatalogue()
        {
            var catalogue=Resources.Load<TextAsset>("RerunXR/Narration/Catalogue");var manifest=Resources.Load<TextAsset>("RerunXR/Narration/Manifest");
            if(catalogue==null||manifest==null)throw new InvalidDataException("Bundled authored narration assets are missing");
            var source=JObject.Parse(catalogue.text);var audio=JObject.Parse(manifest.text);ManifestSha256=Hash(manifest.bytes);
            var voice=Resources.Load<TextAsset>("RerunXR/SpeechPack");
            if(voice==null)throw new InvalidDataException("Authored voice binding is missing");
            var binding=JObject.Parse(voice.text);var expectedVoice=binding["authored_voice"] as JObject;
            if(expectedVoice==null||(string)audio["voice_pack_sha256"]!=(string)binding["manifest_sha256"]||(string)audio["voice_profile_sha256"]!=(string)binding["voice_profile_sha256"]||(string)audio["runtime_version"]!=(string)binding["authored_runtime_version"]||!JToken.DeepEquals(audio["voice_identity"],expectedVoice)||(int?)audio["speaker"]!=(int?)expectedVoice["speaker"]||(double?)audio["speed"]!=(double?)expectedVoice["speed"])throw new InvalidDataException("Authored voice identity differs");
            if((string)source["format"]!="rerun-xr-authored-catalogue/1"||(string)audio["format"]!="rerun-xr-authored-audio/1"||(string)audio["catalogue_sha256"]!=Hash(catalogue.bytes))throw new InvalidDataException("Authored narration catalogue identity differs");
            if((string)audio["synthesis_normalization_policy"]!=SpeechSynthesisText.Policy)throw new InvalidDataException("Authored synthesis normalization policy differs");
            foreach(var row in (JArray)source["lines"]){var line=new Line((JObject)row);if(string.IsNullOrWhiteSpace(line.Id)||string.IsNullOrWhiteSpace(line.Text)||line.Language!="en"&&line.Language!="zh"||lines.ContainsKey(line.Id))throw new InvalidDataException("Invalid authored narration line");lines.Add(line.Id,line);byText.Add(line.Language+"\0"+line.Text,line.Id);}
            foreach(var value in (JArray)audio["clips"]){var row=(JObject)value;string id=(string)row["id"];if(!lines.TryGetValue(id,out var line)||clips.ContainsKey(id)||(string)row["text_sha256"]!=Hash(Encoding.UTF8.GetBytes(line.Text))||(string)row["language"]!=line.Language)throw new InvalidDataException("Authored narration coverage or text identity differs");string spoken=SpeechSynthesisText.AuthoredSpokenSource(line.Text),synthesis=SpeechSynthesisText.Terminal(spoken,line.Language);if((string)row["spoken_text"]!=spoken||(string)row["spoken_text_sha256"]!=Hash(Encoding.UTF8.GetBytes(spoken))||(string)row["synthesis_text"]!=synthesis||(string)row["synthesis_text_sha256"]!=Hash(Encoding.UTF8.GetBytes(synthesis)))throw new InvalidDataException("Authored synthesis normalization differs: "+id);clips.Add(id,row);}
            if(clips.Count!=lines.Count)throw new InvalidDataException("Authored narration coverage is incomplete");
        }
        public Line Get(string id)=>lines.TryGetValue(id,out var line)?line:throw new KeyNotFoundException("Authored narration line is absent: "+id);
        public bool TryFind(string text,string language,out Line line)
        {
            if(byText.TryGetValue(language+"\0"+text,out var id)){line=lines[id];return true;}
            // Displayed authored copy determines its recorded language, independently of a previous spoken turn.
            foreach(var value in lines.Values)if(value.Text==text){line=value;return true;}
            line=null;return false;
        }
        public bool Contains(string text,string language)=>TryFind(text,language,out _);
        public bool TryGet(string text,string language,out Recording recording)
        {
            recording=null;if(!TryFind(text,language,out var authored))return false;string id=authored.Id;
            if(loaded.TryGetValue(id,out recording))return true;
            var row=clips[id];string resource=(string)row["resource"];if(resource!="RerunXR/Narration/Clips/"+id)throw new InvalidDataException("Invalid authored clip resource");
            var clip=Resources.Load<AudioClip>(resource);int frames=(int)row["frames"],rate=(int)row["sample_rate"];
            if(clip==null||clip.channels!=1||clip.frequency!=rate||clip.samples!=frames||frames<2400||frames>rate*30)throw new InvalidDataException("Authored PCM shape differs: "+id);
            if(clip.loadState!=AudioDataLoadState.Loaded)clip.LoadAudioData();
            var samples=new float[frames];if(!clip.GetData(samples,0))throw new InvalidDataException("Authored PCM is unavailable: "+id);
            var pcm=new byte[frames*2];for(int i=0;i<frames;i++){if(float.IsNaN(samples[i])||float.IsInfinity(samples[i]))throw new InvalidDataException("Invalid authored PCM sample");short value=(short)Mathf.Clamp(Mathf.RoundToInt(samples[i]*32768),short.MinValue,short.MaxValue);pcm[i*2]=(byte)value;pcm[i*2+1]=(byte)(value>>8);}
            string hash=Hash(pcm);if(hash!=(string)row["pcm_sha256"])throw new InvalidDataException("Imported authored PCM checksum differs: "+id);
            recording=new Recording(lines[id],clip,hash);loaded.Add(id,recording);return true;
        }
        static string Hash(byte[] bytes){using var digest=SHA256.Create();return BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
    }
}
