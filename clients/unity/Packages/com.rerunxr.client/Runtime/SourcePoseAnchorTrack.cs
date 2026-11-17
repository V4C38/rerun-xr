#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Bounded original pose samples, with exact integer clocks and explicit latest-at expiry.</summary>
    public sealed class SourcePoseAnchorTrack
    {
        readonly long[] times;readonly float[][] positions;readonly long maximumGap;
        public string Timeline {get;}public string EntityPath {get;}
        public int Count=>times.Length;
        public SourcePoseAnchorTrack(JObject value,string sourceSha,string manifestSha,string storeId){
            if((string?)value["format"]!="rerun-xr-source-pose-anchors/1"||value["binding"] is not JObject binding||(string?)binding["source_sha256"]!=sourceSha||(string?)binding["replay_manifest_sha256"]!=manifestSha||(string?)binding["store_id"]!=storeId)throw new InvalidDataException("Source pose anchor binding differs");
            Timeline=(string?)value["timeline"]??throw new InvalidDataException("Source pose clock missing");EntityPath=(string?)value["entity_path"]??throw new InvalidDataException("Source pose path missing");
            if(Timeline!="timestamp"||EntityPath!="/world/ego"||(string?)value["source_frame"]!="world")throw new InvalidDataException("Unqualified source pose frame");
            maximumGap=Tick(value["maximum_gap_ticks"]);if(maximumGap<1||maximumGap>1000000000)throw new InvalidDataException("Source pose lifetime exceeds bound");
            if(value["samples"] is not JArray samples||samples.Count<1||samples.Count>1024||(int?)value["evidence"]?["rrd_rows_verified"]!=samples.Count)throw new InvalidDataException("Original pose proof/sample count differs");
            times=new long[samples.Count];positions=new float[samples.Count][];
            for(int i=0;i<samples.Count;i++){
                var row=samples[i];times[i]=Tick(row["time"]);if(i>0&&times[i]<=times[i-1])throw new InvalidDataException("Source pose clock is not strictly increasing");
                if(!Regex.IsMatch((string?)row["source_row_id"]??"","^[0-9a-f]{32}$")||row["translation"] is not JArray xyz||xyz.Count!=3)throw new InvalidDataException("Original pose row identity/vector missing");
                positions[i]=xyz.Select(component=>{if(component.Type!=JTokenType.Float&&component.Type!=JTokenType.Integer)throw new InvalidDataException("Non-numeric source pose");double x=component.Value<double>();if(double.IsNaN(x)||double.IsInfinity(x)||Math.Abs(x)>float.MaxValue)throw new InvalidDataException("Non-finite source pose");return (float)x;}).ToArray();
            }
            if(value["range"] is not JArray range||range.Count!=2||Tick(range[0])!=times[0]||Tick(range[1])!=times[times.Length-1])throw new InvalidDataException("Source pose range differs");
        }
        static long Tick(JToken? value){string? text=value?.Type==JTokenType.String?value.Value<string>():null;if(text==null||!Regex.IsMatch(text,"^-?(0|[1-9][0-9]*)$")||!long.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var tick))throw new InvalidDataException("Exact source clock required");return tick;}
        /// <summary>Presentation-only interpolation; original latest-at queries remain unchanged.</summary>
        public bool TryInterpolatedAt(long tick,out float[] position){
            if(!TryAt(tick,out position))return false;
            int i=Array.BinarySearch(times,tick);
            if(i>=0)return true;
            i=~i-1;
            if(i+1>=times.Length||(decimal)times[i+1]-times[i]>maximumGap)return true;
            double fraction=(double)(((decimal)tick-times[i])/((decimal)times[i+1]-times[i]));
            for(int axis=0;axis<3;axis++)position[axis]=(float)(positions[i][axis]+((double)positions[i+1][axis]-positions[i][axis])*fraction);
            return true;
        }
        public bool TryAt(long tick,out float[] position){
            position=Array.Empty<float>();if(tick<times[0]||tick>times[times.Length-1])return false;
            int i=Array.BinarySearch(times,tick);if(i<0)i=~i-1;
            if(i<0||(decimal)tick-times[i]>maximumGap)return false;
            position=(float[])positions[i].Clone();return true;
        }
    }
}
