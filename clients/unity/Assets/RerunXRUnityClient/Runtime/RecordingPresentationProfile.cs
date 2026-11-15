using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Presentation
{
    /// <summary>Inclusive original-clock admission interval for an authored geometry source.</summary>
    public sealed class RecordingGeometryLifetime
    {
        public string Path {get;}
        public string Timeline {get;}
        public long Start {get;}
        public long End {get;}
        internal RecordingGeometryLifetime(JObject row)
        {
            Path=(string)row["path"];Timeline=(string)row["timeline"];
            if(string.IsNullOrEmpty(Path)||!Path.StartsWith("/",StringComparison.Ordinal)||Path.Length>1024||string.IsNullOrEmpty(Timeline)||Timeline.Length>128)throw new InvalidDataException("Invalid presentation geometry lifetime identity");
            Start=Clock(row["start"]);End=Clock(row["end"]);
            if(End<Start)throw new InvalidDataException("Invalid presentation geometry lifetime interval");
        }
        static long Clock(JToken token)
        {
            if(token?.Type!=JTokenType.String||!long.TryParse((string)token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var value)||value.ToString(CultureInfo.InvariantCulture)!=(string)token)throw new InvalidDataException("Presentation lifetime clock must be an exact integer string");
            return value;
        }
        public bool Contains(string timeline,long cursor)=>Timeline==timeline&&cursor>=Start&&cursor<=End;
    }
    /// <summary>Authored source-root floor datum, bound by its containing profile.
    /// This is a display alignment plane, not surveyed ground or sensor calibration.</summary>
    public sealed class RecordingSourceFloorPlane
    {
        public float NormalX {get;}
        public float NormalY {get;}
        public float NormalZ {get;}
        public float Height {get;}
        internal RecordingSourceFloorPlane(JToken token)
        {
            if(!(token is JObject row)||(string)row["coordinate_frame"]!="recorded_root"||!(row["normal"] is JArray normal)||normal.Count!=3)throw new InvalidDataException("Invalid source floor plane frame");
            double[] values=new double[4];
            for(int i=0;i<4;i++){
                var value=i==3?row["height"]:normal[i];
                if(value==null||(value.Type!=JTokenType.Float&&value.Type!=JTokenType.Integer))throw new InvalidDataException("Source floor plane value missing");
                values[i]=(double)value;
                if(double.IsNaN(values[i])||double.IsInfinity(values[i])||Math.Abs(values[i])>float.MaxValue)throw new InvalidDataException("Invalid source floor plane value");
            }
            double norm=values[0]*values[0]+values[1]*values[1]+values[2]*values[2];
            if(Math.Abs(norm-1)>1e-6)throw new InvalidDataException("Source floor plane normal is not normalized");
            NormalX=(float)values[0];NormalY=(float)values[1];NormalZ=(float)values[2];Height=(float)values[3];
        }
    }
    /// <summary>Authored display choices bound to the original source; never changes canonical entity identities.</summary>
    public sealed class RecordingPresentationProfile
    {
        public static readonly RecordingPresentationProfile Default=new RecordingPresentationProfile();
        public string SourceSha256 {get;private set;}="";
        public float InitialContentMultiplier {get;private set;}=1;
        public string SubjectAnchorPath {get;private set;}="";
        public bool DefaultPin {get;private set;}
        public bool PinAvailable {get;private set;}
        public bool PermanentLabel {get;private set;}=true;
        public RecordingSourceFloorPlane SourceFloorPlane {get;private set;}
        public IReadOnlyList<string> DefaultHiddenPaths {get;private set;}=Array.Empty<string>();
        public IReadOnlyList<RecordingGeometryLifetime> GeometryLifetimes {get;private set;}=Array.Empty<RecordingGeometryLifetime>();
        JObject sourceFacts=new JObject();
        /// <summary>A copy of source-bound authored presentation facts; callers cannot mutate catalogue policy.</summary>
        public JObject SourceFacts=>(JObject)sourceFacts.DeepClone();
        readonly Dictionary<string,string> aliases=new Dictionary<string,string>(StringComparer.Ordinal);
        public string DisplayName(string path){if(path==null)return "";if(aliases.TryGetValue(path,out var name))return name;var tail=path.TrimEnd('/');int slash=tail.LastIndexOf('/');return (slash>=0?tail.Substring(slash+1):tail).Replace('_',' ');}
        internal static RecordingPresentationProfile Read(JToken token,string sourceSha)
        {
            if(token==null||token.Type==JTokenType.Null)return Default;
            if(sourceSha==null||sourceSha.Length!=64||sourceSha.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f'))||!(token is JObject row)||(int?)row["schema"]!=1||(string)row["source_sha256"]!=sourceSha)throw new InvalidDataException("Recording presentation source binding differs");
            float scale=(float?)row["initial_content_multiplier"]??1;
            if(!float.IsFinite(scale)||scale<=0)throw new InvalidDataException("Invalid initial content multiplier");
            var profile=new RecordingPresentationProfile{SourceSha256=sourceSha,InitialContentMultiplier=scale,SubjectAnchorPath=(string)row["subject_anchor_path"]??"",DefaultPin=(bool?)row["default_pin"]??false,PinAvailable=(bool?)row["pin_available"]??false,PermanentLabel=(bool?)row["permanent_label"]??true};
            if(row["source_floor_plane"]!=null&&row["source_floor_plane"].Type!=JTokenType.Null)profile.SourceFloorPlane=new RecordingSourceFloorPlane(row["source_floor_plane"]);
            if(row["default_hidden_paths"]!=null&&row["default_hidden_paths"].Type!=JTokenType.Null){
                if(!(row["default_hidden_paths"] is JArray paths)||paths.Count>128)throw new InvalidDataException("Invalid initial hidden source inventory");
                var hidden=new HashSet<string>(StringComparer.Ordinal);
                foreach(var path in paths){
                    if(path.Type!=JTokenType.String||string.IsNullOrEmpty((string)path)||!((string)path).StartsWith("/",StringComparison.Ordinal)||((string)path).Length>1024||!hidden.Add((string)path))throw new InvalidDataException("Invalid initial hidden source path");
                }
                profile.DefaultHiddenPaths=Array.AsReadOnly(hidden.OrderBy(path=>path,StringComparer.Ordinal).ToArray());
            }
            if(profile.DefaultPin&&!profile.PinAvailable)throw new InvalidDataException("Default subject pin unavailable");
            if(row["display_aliases"] is JObject names)foreach(var pair in names){if(pair.Value.Type!=JTokenType.String||pair.Key.Length>1024||((string)pair.Value).Length>128)throw new InvalidDataException("Invalid display alias");profile.aliases.Add(pair.Key,(string)pair.Value);}
            if(row["geometry_lifetimes"]!=null){
                if(!(row["geometry_lifetimes"] is JArray lifetimes)||lifetimes.Count>16)throw new InvalidDataException("Invalid presentation geometry lifetimes");
                var parsed=lifetimes.Select(value=>new RecordingGeometryLifetime(value as JObject??throw new InvalidDataException("Invalid geometry lifetime"))).ToArray();
                if(parsed.Select(value=>value.Path).Distinct(StringComparer.Ordinal).Count()!=parsed.Length)throw new InvalidDataException("Duplicate geometry lifetime path");
                profile.GeometryLifetimes=Array.AsReadOnly(parsed);
            }
            if(row["source_facts"]!=null){
                if(!(row["source_facts"] is JObject facts)||facts.ToString(Newtonsoft.Json.Formatting.None).Length>65536)throw new InvalidDataException("Invalid presentation source facts");
                if(facts["binding"] is JObject binding&&(string)binding["source_sha256"]!=sourceSha)throw new InvalidDataException("Presentation facts source binding differs");
                profile.sourceFacts=(JObject)facts.DeepClone();
            }
            return profile;
        }
    }
}
