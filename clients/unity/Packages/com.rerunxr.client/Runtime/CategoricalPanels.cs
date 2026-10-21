#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    internal static class CategoryJson
    {
        internal static long I64(JToken? value,string field) {if(value?.Type!=JTokenType.Integer||!long.TryParse(value.ToString(),NumberStyles.Integer,CultureInfo.InvariantCulture,out long n))throw new InvalidDataException(field+" must be exact i64");return n;}
        internal static uint U32(JToken? value,string field) {long n=I64(value,field);if(n<0||n>uint.MaxValue)throw new InvalidDataException(field+" exceeds u32");return(uint)n;}
        internal static double F64(JToken? value,string field) {if((value?.Type!=JTokenType.Integer&&value?.Type!=JTokenType.Float)||!double.TryParse(value.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double n)||double.IsNaN(n)||double.IsInfinity(n))throw new InvalidDataException(field+" must be finite");return n;}
        internal static bool Bool(JToken? value,string field){if(value?.Type!=JTokenType.Boolean)throw new InvalidDataException(field+" must be boolean");return(bool)value;}
        internal static string Text(JToken? value,string field,int limit=4096) {if(value?.Type!=JTokenType.String)throw new InvalidDataException(field+" must be text");string text=(string?)value??throw new InvalidDataException(field+" missing text");if(PanelJson.Utf8Size(text)>limit)throw new InvalidDataException(field+" text limit");return text;}
        internal static JArray Array(JToken? value,string field,int max){if(!(value is JArray a)||a.Count>max)throw new InvalidDataException(field+" allocation limit");return a;}
        internal static uint[] NonInteractive(JObject value){if(value["non_interactive_sources"]==null)return System.Array.Empty<uint>();var ids=Array(value["non_interactive_sources"],"non-interactive sources",64).Select(v=>U32(v,"source id")).ToArray();if(ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Duplicate interactive source id");return ids;}
        internal static byte[] Color(JToken? value){var a=Array(value,"color",4);if(a.Count!=4)throw new InvalidDataException("Color channels");return a.Select(v=>{uint c=U32(v,"channel");if(c>255)throw new InvalidDataException("Color channel range");return(byte)c;}).ToArray();}
    }
    public sealed class StateTimelinePanel
    {
        public sealed class Content {public string Value="",Label="";public byte[] Color=System.Array.Empty<byte>();}
        public sealed class Phase {public long Start,End;public long? SourceStart,SourceEnd;public Content? Content;}
        public sealed class Lane {public uint EntityIndex,SourceInstance;public string EntityPath="";public bool Static;public Phase[] Phases=System.Array.Empty<Phase>();}
        public uint[] NonInteractiveSources=System.Array.Empty<uint>();public uint ViewId,Owner;public long WindowStart,WindowEnd;public long[]? SourceExtent;public uint LaneOffset,TotalLanes;public string Epoch="";public Lane[] Lanes=System.Array.Empty<Lane>();
        public static StateTimelinePanel Parse(uint view,uint owner,JObject? value)
        {
            if(value==null||CategoryJson.U32(value["version"],"states version")!=1)throw new InvalidDataException("Unsupported states version");
            var window=CategoryJson.Array(value["window"],"state window",2);if(window.Count!=2)throw new InvalidDataException("State window cardinality");
            var result=new StateTimelinePanel{NonInteractiveSources=CategoryJson.NonInteractive(value),ViewId=view,Owner=owner,Epoch=CategoryJson.Text(value["epoch"],"state epoch",128),WindowStart=CategoryJson.I64(window[0],"state start"),WindowEnd=CategoryJson.I64(window[1],"state end"),LaneOffset=CategoryJson.U32(value["lane_offset"],"lane offset"),TotalLanes=CategoryJson.U32(value["total_lanes"],"total lanes")};
            if(result.WindowStart>result.WindowEnd||result.TotalLanes>8192||result.LaneOffset>result.TotalLanes)throw new InvalidDataException("Invalid state range");
            if(value["source_extent"]!=null&&value["source_extent"]!.Type!=JTokenType.Null&&!(value["source_extent"] is JArray))throw new InvalidDataException("State source extent must be null or a range");
            if(value["source_extent"] is JArray extent){if(extent.Count!=2)throw new InvalidDataException("State extent cardinality");result.SourceExtent=new[]{CategoryJson.I64(extent[0],"state source extent"),CategoryJson.I64(extent[1],"state source extent")};if(result.SourceExtent[0]>result.SourceExtent[1])throw new InvalidDataException("State source extent reversed");}
            var groups=CategoryJson.Array(value["groups"],"state groups",64);var lanes=new List<Lane>();var identities=new HashSet<string>();int phases=0,text=0;
            foreach(var group in groups){uint id=CategoryJson.U32(group["entity_idx"],"state entity");string path=CategoryJson.Text(group["entity_path"],"state path");bool stat=CategoryJson.Bool(group["static_data"],"state static");uint count=CategoryJson.U32(group["source_instance_count"],"source lanes");if(count<1||count>128)throw new InvalidDataException("State source lane bound");
                foreach(var row in CategoryJson.Array(group["lanes"],"state lanes",128)){
                    uint instance=CategoryJson.U32(row["source_instance"],"state instance");if(instance>=count||!identities.Add(id+":"+instance)||lanes.Count>=8)throw new InvalidDataException("Invalid state lane identity");
                    var lane=new Lane{EntityIndex=id,EntityPath=path,SourceInstance=instance,Static=stat};var entries=CategoryJson.Array(row["phases"],"state phases",32768);phases+=entries.Count;if(phases>32768)throw new InvalidDataException("State aggregate phase budget");var parsed=new List<Phase>();long previous=result.WindowStart;
                    foreach(var item in entries){var p=new Phase{Start=CategoryJson.I64(item["start"],"phase start"),End=CategoryJson.I64(item["end"],"phase end"),SourceStart=item["source_start"]?.Type==JTokenType.Null?null:CategoryJson.I64(item["source_start"],"source start"),SourceEnd=item["source_end"]?.Type==JTokenType.Null?null:CategoryJson.I64(item["source_end"],"source end")};
                        if(p.Start<result.WindowStart||p.End>result.WindowEnd||p.Start>p.End||p.Start<previous||(!stat&&!p.SourceStart.HasValue)||p.SourceStart>p.Start||(p.SourceEnd.HasValue&&(p.SourceEnd.Value<p.End||p.SourceEnd.Value<p.SourceStart)))throw new InvalidDataException("Invalid state phase bounds");previous=p.End;
                        if(item["content"]?.Type!=JTokenType.Null){var c=item["content"]??throw new InvalidDataException("Missing state content");p.Content=new Content{Value=CategoryJson.Text(c["value"],"state value"),Label=CategoryJson.Text(c["label"],"state label"),Color=CategoryJson.Color(c["rgba"])};if(p.Content.Value.Length==0)throw new InvalidDataException("Empty source state must be a gap");text+=PanelJson.Utf8Size(p.Content.Value)+PanelJson.Utf8Size(p.Content.Label);if(text>2*1024*1024)throw new InvalidDataException("State aggregate text budget");}parsed.Add(p);
                    }lane.Phases=parsed.ToArray();lanes.Add(lane);
                }
            }
            if((ulong)result.LaneOffset+(uint)lanes.Count>result.TotalLanes)throw new InvalidDataException("State lane page exceeds source");result.Lanes=lanes.ToArray();return result;
        }
        public StateTimelinePanel VisibleSources(Func<uint,bool> visible)=>new StateTimelinePanel{NonInteractiveSources=NonInteractiveSources,ViewId=ViewId,Owner=Owner,Epoch=Epoch,WindowStart=WindowStart,WindowEnd=WindowEnd,SourceExtent=SourceExtent,LaneOffset=LaneOffset,TotalLanes=TotalLanes,Lanes=Lanes.Where(l=>visible(l.EntityIndex)).ToArray()};
        public double Fraction(long time){decimal span=(decimal)WindowEnd-WindowStart;return span==0?0:(double)(((decimal)time-WindowStart)/span);}
    }
    public sealed class BarChartPanel
    {
        public sealed class Bar {public uint SourceIndex;public double Left,Width,Value;public double End=>Left+Width;}
        public sealed class Bucket {public uint Pixel,Minimum,Maximum,SourceBars;}
        public sealed class Chart {public uint EntityIndex,SourceCount,InvalidCount,SourceValueCount,AbscissaTruncated,PixelBudget=1024;public string EntityPath="",SourceDtype="",DensityMethod="",SourceRowId="";public long? SourceTime;public byte[] Color=System.Array.Empty<byte>();public double[] XRange=System.Array.Empty<double>(),YRange=System.Array.Empty<double>();public Bar[] Bars=System.Array.Empty<Bar>();public Bucket[] Buckets=System.Array.Empty<Bucket>();}
        public uint[] NonInteractiveSources=System.Array.Empty<uint>();public uint ViewId,Owner;public string Epoch="";public bool Legend=true;public uint LegendCorner=4;public double[]? ViewX,ViewY;public Chart[] Charts=System.Array.Empty<Chart>();
        public BarChartPanel VisibleSources(Func<uint,bool> visible)=>new BarChartPanel{NonInteractiveSources=NonInteractiveSources,ViewId=ViewId,Owner=Owner,Epoch=Epoch,ViewX=ViewX,ViewY=ViewY,Legend=Legend,LegendCorner=LegendCorner,Charts=Charts.Where(c=>visible(c.EntityIndex)).ToArray()};
        static double[] Range(JToken? token,string field){var a=CategoryJson.Array(token,field,2);if(a.Count!=2)throw new InvalidDataException(field+" cardinality");double lo=CategoryJson.F64(a[0],field),hi=CategoryJson.F64(a[1],field);if(lo>=hi||double.IsInfinity(hi-lo))throw new InvalidDataException(field+" bounds");return new[]{lo,hi};}
        public static BarChartPanel Parse(uint view,uint owner,JObject? value){
            if(value==null||CategoryJson.U32(value["version"],"bar version")!=1)throw new InvalidDataException("Unsupported bars version");var result=new BarChartPanel{NonInteractiveSources=CategoryJson.NonInteractive(value),ViewId=view,Owner=owner,Epoch=CategoryJson.Text(value["epoch"],"bar epoch",128)};if(value["x_range"]!=null&&value["x_range"]!.Type!=JTokenType.Null)result.ViewX=Range(value["x_range"],"bar view x");if(value["y_range"]!=null&&value["y_range"]!.Type!=JTokenType.Null)result.ViewY=Range(value["y_range"],"bar view y");if(value["legend"]!=null)result.Legend=CategoryJson.Bool(value["legend"],"bar legend");if(value["legend_corner"]!=null){result.LegendCorner=CategoryJson.U32(value["legend_corner"],"legend corner");if(result.LegendCorner<1||result.LegendCorner>4)throw new InvalidDataException("Legend corner bound");}var charts=CategoryJson.Array(value["charts"],"charts",16);var parsed=new List<Chart>();var sources=new HashSet<uint>();int vertices=0;
            foreach(var item in charts){var reduced=item["reduced"]??throw new InvalidDataException("Missing reduced bars");var c=new Chart{EntityIndex=CategoryJson.U32(item["entity_idx"],"bar entity"),EntityPath=CategoryJson.Text(item["entity_path"],"bar path"),SourceDtype=CategoryJson.Text(item["source_dtype"],"bar dtype",8),SourceRowId=CategoryJson.Text(item["source_row_id"],"bar row",64),SourceTime=item["source_time"]?.Type==JTokenType.Null?null:CategoryJson.I64(item["source_time"],"bar source time"),Color=CategoryJson.Color(item["rgba"]),XRange=Range(item["x_range"],"bar x"),YRange=Range(item["y_range"],"bar y"),SourceValueCount=item["source_value_count"]==null?CategoryJson.U32(reduced["source_count"],"bar source count"):CategoryJson.U32(item["source_value_count"],"bar original values"),AbscissaTruncated=item["abscissa_truncated"]==null?0:CategoryJson.U32(item["abscissa_truncated"],"bar truncation"),SourceCount=CategoryJson.U32(reduced["source_count"],"bar source count"),InvalidCount=CategoryJson.U32(reduced["invalid_count"],"bar invalid count"),PixelBudget=reduced["pixel_budget"]==null?1024:CategoryJson.U32(reduced["pixel_budget"],"bar pixel allowance"),DensityMethod=CategoryJson.Text(reduced["density_method"],"bar reduction",128)};
                if(c.PixelBudget<1||c.PixelBudget>1024||!sources.Add(c.EntityIndex)||c.SourceCount>1000000||c.SourceValueCount>1000000||c.SourceValueCount!=c.SourceCount+c.AbscissaTruncated||c.InvalidCount>c.SourceCount||!new[]{"U8","U16","U32","U64","I8","I16","I32","I64","F16","F32","F64"}.Contains(c.SourceDtype))throw new InvalidDataException("Invalid bar source metadata");var bars=new List<Bar>();var indices=new HashSet<uint>();
                foreach(var b in CategoryJson.Array(reduced["bars"],"bars",2048)){var bar=new Bar{SourceIndex=CategoryJson.U32(b["source_index"],"bar instance"),Left=CategoryJson.F64(b["left"],"bar left"),Width=CategoryJson.F64(b["width"],"bar width"),Value=CategoryJson.F64(b["value"],"bar value")};if(bar.SourceIndex>=c.SourceCount||!indices.Add(bar.SourceIndex)||double.IsNaN(bar.End)||double.IsInfinity(bar.End)||double.IsInfinity(bar.Left+bar.Width*.5))throw new InvalidDataException("Invalid bar geometry");bars.Add(bar);}
                if((uint)bars.Count>2*c.PixelBudget||(uint)bars.Count>c.SourceCount-c.InvalidCount)throw new InvalidDataException("Delivered bars exceed valid source or pixel allowance");vertices+=bars.Count*4;if(vertices>32768)throw new InvalidDataException("Bar aggregate vertex budget");c.Bars=bars.ToArray();var buckets=new List<Bucket>();uint? previous=null;
                foreach(var b in CategoryJson.Array(reduced["buckets"],"bar buckets",1024)){var bucket=new Bucket{Pixel=CategoryJson.U32(b["pixel"],"bar pixel"),Minimum=CategoryJson.U32(b["minimum"],"bar minimum"),Maximum=CategoryJson.U32(b["maximum"],"bar maximum"),SourceBars=CategoryJson.U32(b["source_bars"],"bar coverage")};if(bucket.Pixel>=c.PixelBudget||(previous.HasValue&&bucket.Pixel<=previous.Value)||!indices.Contains(bucket.Minimum)||!indices.Contains(bucket.Maximum)||bucket.SourceBars<1||bucket.SourceBars>c.SourceCount)throw new InvalidDataException("Invalid bar bucket");previous=bucket.Pixel;buckets.Add(bucket);}c.Buckets=buckets.ToArray();parsed.Add(c);
            }result.Charts=parsed.ToArray();return result;
        }
    }
}
