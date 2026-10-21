#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class PlotChannelStyle
    {
        public uint SeriesIndex {get;private set;} public uint EntityIndex {get;private set;} public uint Column {get;private set;}
        public string EntityPath {get;private set;}=""; public string Name {get;private set;}=""; public string Unit {get;private set;}="";
        public byte[] Rgba {get;private set;}=Array.Empty<byte>(); public float Width {get;private set;} public float MarkerSize {get;private set;}
        public bool Visible {get;private set;} public bool Points {get;private set;} public int Interpolation {get;private set;} public int Marker {get;private set;} public int Aggregation {get;private set;}
        public bool SameAs(PlotChannelStyle other)=>SeriesIndex==other.SeriesIndex&&EntityIndex==other.EntityIndex&&Column==other.Column&&EntityPath==other.EntityPath&&Name==other.Name&&Unit==other.Unit&&Width==other.Width&&MarkerSize==other.MarkerSize&&Visible==other.Visible&&Points==other.Points&&Interpolation==other.Interpolation&&Marker==other.Marker&&Aggregation==other.Aggregation&&Rgba[0]==other.Rgba[0]&&Rgba[1]==other.Rgba[1]&&Rgba[2]==other.Rgba[2]&&Rgba[3]==other.Rgba[3];
        public static PlotChannelStyle[] Read(JToken value)
        {
            if(value is not JArray array||array.Count>1024)throw new InvalidDataException("Invalid plot channel metadata");
            var output=new PlotChannelStyle[array.Count];var ids=new HashSet<uint>();
            for(int i=0;i<output.Length;i++)
            {
                var row=array[i];var style=row["style"]??throw new InvalidDataException("Missing plot style");
                var channel=new PlotChannelStyle {SeriesIndex=PanelJson.UInt(row["series_idx"]),EntityIndex=PanelJson.UInt(row["entity_idx"]),Column=PanelJson.UInt(row["column"]),EntityPath=PanelJson.Text(row["entity_path"],4096),Name=PanelJson.Text(style["name"],4096),Unit=PanelJson.Text(style["unit"],256),Width=PanelJson.Float(style["width"],0,float.MaxValue),MarkerSize=PanelJson.Float(style["marker_size"],0,float.MaxValue),Visible=PanelJson.Bool(style["visible"]),Points=PanelJson.Bool(style["points"]),Interpolation=PanelJson.Int(style["interpolation"],1,4),Marker=PanelJson.Int(style["marker"],1,10),Aggregation=PanelJson.Int(style["aggregation"],1,6)};
                if(!ids.Add(channel.SeriesIndex)||channel.Column>=64)throw new InvalidDataException("Duplicate plot channel or excessive columns");
                if(style["rgba"] is not JArray rgba||rgba.Count!=4)throw new InvalidDataException("Invalid plot RGBA");
                channel.Rgba=new byte[4];for(int c=0;c<4;c++)channel.Rgba[c]=(byte)PanelJson.Int(rgba[c],0,255);
                output[i]=channel;
            }
            return output;
        }
    }
    public sealed class RecordedLogRow
    {
        public long Time {get;internal set;} public string RowId {get;internal set;}=""; public uint EntityIndex {get;internal set;}
        public string EntityPath {get;internal set;}=""; public string Text {get;internal set;}=""; public string Level {get;internal set;}="";
        public byte[]? Rgba {get;internal set;} public bool Truncated {get;internal set;}
        public JObject Cursor()=>new JObject { ["t"]=Time,["row_id"]=RowId,["entity_idx"]=EntityIndex };
    }
    public sealed class RecordedLogPage
    {
        public uint ViewId {get;private set;} public ulong RequestId {get;private set;} public RecordedLogRow[] Rows {get;private set;}=Array.Empty<RecordedLogRow>();
        public bool HasBefore {get;private set;} public bool HasAfter {get;private set;}
        public static RecordedLogPage Read(JObject message)
        {
            var page=new RecordedLogPage{ViewId=PanelJson.UInt(message["view_id"]),RequestId=StrictJson.Unsigned64(message["request_id"])};
            var data=message;page.HasBefore=PanelJson.Bool(data["has_before"]);page.HasAfter=PanelJson.Bool(data["has_after"]);
            if(data["rows"] is not JArray rows||rows.Count>256)throw new InvalidDataException("Invalid log page row count");
            var output=new RecordedLogRow[rows.Count];int bytes=0;var seen=new HashSet<string>();
            for(int i=0;i<output.Length;i++)
            {
                var row=rows[i];var key=row;
                var value=new RecordedLogRow{Time=PanelJson.Long(key["t"]),RowId=PanelJson.Text(key["row_id"],128),EntityIndex=PanelJson.UInt(key["entity_idx"]),EntityPath=PanelJson.Text(row["entity_path"],4096),Text=PanelJson.Text(row["text"],16*1024),Level=PanelJson.Text(row["level"],64),Truncated=PanelJson.Bool(row["truncated"])};
                var hex=value.RowId.StartsWith("row_",StringComparison.Ordinal)?value.RowId.Substring(4):value.RowId;
                if(hex.Length!=32)throw new InvalidDataException("Invalid source log RowId");foreach(char digit in hex)if(!Uri.IsHexDigit(digit))throw new InvalidDataException("Invalid source log RowId");
                if(!seen.Add(value.Time+":"+value.RowId.ToUpperInvariant()+":"+value.EntityIndex))throw new InvalidDataException("Duplicate source log row");
                if(i>0&&(value.Time<output[i-1].Time||value.Time==output[i-1].Time&&string.CompareOrdinal(value.RowId.ToUpperInvariant(),output[i-1].RowId.ToUpperInvariant())<0))throw new InvalidDataException("Unordered log page");
                if(row["rgba"]?.Type!=JTokenType.Null && row["rgba"]!=null) {if(row["rgba"] is not JArray color||color.Count!=4)throw new InvalidDataException("Invalid log RGBA");value.Rgba=new byte[4];for(int c=0;c<4;c++)value.Rgba[c]=(byte)PanelJson.Int(color[c],0,255);}
                bytes=checked(bytes+Encoding.UTF8.GetByteCount(value.Text)+Encoding.UTF8.GetByteCount(value.EntityPath)+128);if(bytes>1024*1024)throw new InvalidDataException("Log page exceeds1MiB");output[i]=value;
            }
            page.Rows=output;return page;
        }
    }
    public sealed class RecordedDocument
    {
        public uint EntityIndex {get;private set;} public string EntityPath {get;private set;}=""; public string Text {get;private set;}=""; public string MediaType {get;private set;}=""; public bool Truncated {get;private set;}
        public static RecordedDocument Read(JToken value)=>new RecordedDocument{EntityIndex=PanelJson.UInt(value["entity_idx"]),EntityPath=PanelJson.Text(value["entity_path"],4096),Text=PanelJson.Text(value["text"],256*1024),MediaType=PanelJson.Text(value["media_type"],256),Truncated=PanelJson.Bool(value["truncated"])};
    }
    public static class RecordedPanelText
    {
        public static string Bounded(string text,int bytes){if(bytes<0)throw new ArgumentOutOfRangeException(nameof(bytes));int end=text.Length;while(PanelJson.Utf8Size(text.Substring(0,end))>bytes){end--;if(end>0&&char.IsHighSurrogate(text[end-1]))end--;}return end==text.Length?text:text.Substring(0,end);}
    }
    internal static class PanelJson
    {
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal static int Utf8Size(string text){try{return Utf8.GetByteCount(text);}catch(EncoderFallbackException error){throw new InvalidDataException("Panel contains invalid Unicode",error);}}
        internal static long Long(JToken? t){if(t?.Type!=JTokenType.Integer||!long.TryParse(t.ToString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value))throw new InvalidDataException("Expected signed i64");return value;}
        internal static uint UInt(JToken? t){var value=StrictJson.Unsigned64(t);if(value>uint.MaxValue)throw new InvalidDataException("Expected u32");return(uint)value;}
        internal static int Int(JToken? t,int min,int max){var value=Long(t);if(value<min||value>max)throw new InvalidDataException("Integer outside panel range");return(int)value;}
        internal static float Float(JToken? t,float min,float max){if(t==null||(t.Type!=JTokenType.Float&&t.Type!=JTokenType.Integer)||!double.TryParse(t.ToString(Newtonsoft.Json.Formatting.None),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)||double.IsNaN(value)||double.IsInfinity(value)||value<min||value>max)throw new InvalidDataException("Invalid panel float");return(float)value;}
        internal static bool Bool(JToken? t){if(t?.Type!=JTokenType.Boolean)throw new InvalidDataException("Expected panel boolean");return t.Value<bool>();}
        internal static string Text(JToken? t,int bytes){if(t?.Type!=JTokenType.String)throw new InvalidDataException("Expected panel text");var value=t.Value<string>()!;if(Utf8Size(value)>bytes)throw new InvalidDataException("Panel text limit exceeded");return value;}
    }
}
