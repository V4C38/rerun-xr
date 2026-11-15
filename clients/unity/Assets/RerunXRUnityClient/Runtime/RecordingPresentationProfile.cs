using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RerunXR.Presentation
{
    /// <summary>Authored display choices bound to the original source; never changes canonical entity identities.</summary>
    public sealed class RecordingPresentationProfile
    {
        public static readonly RecordingPresentationProfile Default=new RecordingPresentationProfile();
        public float InitialContentMultiplier {get;private set;}=1;
        public string SubjectAnchorPath {get;private set;}="";
        public bool DefaultPin {get;private set;}
        public bool PinAvailable {get;private set;}
        public bool PermanentLabel {get;private set;}=true;
        readonly Dictionary<string,string> aliases=new Dictionary<string,string>(StringComparer.Ordinal);
        public string DisplayName(string path){if(path==null)return "";if(aliases.TryGetValue(path,out var name))return name;var tail=path.TrimEnd('/');int slash=tail.LastIndexOf('/');return (slash>=0?tail.Substring(slash+1):tail).Replace('_',' ');}
        internal static RecordingPresentationProfile Read(JToken token,string sourceSha)
        {
            if(token==null||token.Type==JTokenType.Null)return Default;
            if(!(token is JObject row)||(int?)row["schema"]!=1||(string)row["source_sha256"]!=sourceSha)throw new InvalidDataException("Recording presentation source binding differs");
            float scale=(float?)row["initial_content_multiplier"]??1;
            if(!float.IsFinite(scale)||scale<=0)throw new InvalidDataException("Invalid initial content multiplier");
            var profile=new RecordingPresentationProfile{InitialContentMultiplier=scale,SubjectAnchorPath=(string)row["subject_anchor_path"]??"",DefaultPin=(bool?)row["default_pin"]??false,PinAvailable=(bool?)row["pin_available"]??false,PermanentLabel=(bool?)row["permanent_label"]??true};
            if(profile.DefaultPin&&!profile.PinAvailable)throw new InvalidDataException("Default subject pin unavailable");
            if(row["display_aliases"] is JObject names)foreach(var pair in names){if(pair.Value.Type!=JTokenType.String||pair.Key.Length>1024||((string)pair.Value).Length>128)throw new InvalidDataException("Invalid display alias");profile.aliases.Add(pair.Key,(string)pair.Value);}
            return profile;
        }
    }
}
