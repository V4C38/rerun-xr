#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Exact EPSG:4326 source snapshots; no float32 geographic/world coordinate exists.</summary>
    public sealed class GeoPanel
    {
        public const int MaxViews=8,MaxFeatures=8192,MaxVertices=32768,MaxTiles=16,MaxBytes=2*1024*1024;
        public sealed class Feature
        {
            public uint EntityIndex,Instance;public string Kind=string.Empty,SourceRowId=string.Empty;public double[][] LatLon=Array.Empty<double[]>();public byte[] Color=Array.Empty<byte>();public float Radius;public long? SampleTime;
        }
        public sealed class Tile{public byte Z;public uint X,Y;public int Wrap;public ulong BlobId;}
        public uint ViewId;public ulong FeatureRevision,ViewportRevision,ControlId;public string Store=string.Empty,Timeline=string.Empty,RequestedProvider=string.Empty,Provider=string.Empty,Attribution=string.Empty;public string? ProviderReason,SourceReason;
        public double[] Center=Array.Empty<double>(),DefaultCenter=Array.Empty<double>();public double Zoom,DefaultZoom;public Feature[] Features=Array.Empty<Feature>();public Tile[] Tiles=Array.Empty<Tile>();public int MercatorClamped,LongitudeWrapped,EncodedBytes,FeatureBytes;
        public IEnumerable<ulong> RequiredBlobIds=>Tiles.Select(tile=>tile.BlobId).Distinct();
        internal static uint UInt(JToken? value,string name){if(value?.Type!=JTokenType.Integer||!uint.TryParse(value.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var n))throw new InvalidDataException("Invalid geo "+name);return n;}
        internal static double Number(JToken? value,string name){if(value==null||(value.Type!=JTokenType.Integer&&value.Type!=JTokenType.Float)||!double.TryParse(value.ToString(Newtonsoft.Json.Formatting.None),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)||double.IsNaN(n)||double.IsInfinity(n))throw new InvalidDataException("Invalid geo "+name);return n;}
        static string Text(JToken? value,int limit,string name){if(value?.Type!=JTokenType.String)throw new InvalidDataException("Invalid geo "+name);var text=(string)value!;if(System.Text.Encoding.UTF8.GetByteCount(text)>limit)throw new InvalidDataException("Geo "+name+" exceeds bound");return text;}
        static double[] Pair(JToken? value,string name){if(!(value is JArray pair)||pair.Count!=2)throw new InvalidDataException("Invalid geo "+name);var result=new[]{Number(pair[0],name),Number(pair[1],name)};if(result[0]<-90||result[0]>90)throw new InvalidDataException("Geo latitude outside EPSG:4326");return result;}
        static long? Time(JToken? value){if(value?.Type==JTokenType.Null)return null;if(value?.Type!=JTokenType.Integer||!long.TryParse(value.ToString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n))throw new InvalidDataException("Geo source time must be exact i64 or null");return n;}
        public static GeoPanel Read(JObject? value,GeoPanel? inherited=null)
        {
            if(value==null||value["type"]?.Type!=JTokenType.String||(string?)value["type"]!="geo"||UInt(value["version"],"version")!=1||!(value["tiles"]is JArray tiles)||tiles.Count>MaxTiles)throw new InvalidDataException("Geo frame admission exceeded");
            var features=value["features"]as JArray;var partial=value["features"]==null;if(!partial&&features==null||(features?.Count??0)>MaxFeatures||partial&&inherited==null)throw new InvalidDataException("Geo features missing or exceed admission");
            var encoded=System.Text.Encoding.UTF8.GetByteCount(value.ToString(Newtonsoft.Json.Formatting.None));if(encoded>MaxBytes)throw new InvalidDataException("Geo metadata exceeds2MiB");
            var result=new GeoPanel{ViewId=UInt(value["view_id"],"view"),FeatureRevision=StrictJson.Unsigned64(value["feature_revision"]),ViewportRevision=StrictJson.Unsigned64(value["viewport_revision"]),ControlId=StrictJson.Unsigned64(value["control_id"]),Store=Text(value["source_store_id"],4096,"recording"),Timeline=Text(value["timeline"],256,"timeline"),RequestedProvider=Text(value["requested_provider"],128,"requested provider"),Provider=Text(value["provider"],128,"provider"),Attribution=Text(value["attribution"],1024,"attribution"),ProviderReason=value["provider_reason"]?.Type==JTokenType.Null?null:Text(value["provider_reason"],2048,"provider reason"),SourceReason=value["source_reason"]==null||value["source_reason"]?.Type==JTokenType.Null?null:Text(value["source_reason"],2048,"source reason"),Center=Pair(value["center"],"center"),Zoom=Number(value["zoom"],"zoom"),DefaultCenter=Pair(value["default_center"],"default center"),DefaultZoom=Number(value["default_zoom"],"default zoom"),Features=partial?inherited!.Features:new Feature[features!.Count],Tiles=new Tile[tiles.Count],EncodedBytes=encoded};
            if(result.Store.Length==0||result.Timeline.Length==0||result.Center[1]<-180||result.Center[1]>=180||result.Zoom<0||result.Zoom>19||result.DefaultCenter[1]<-180||result.DefaultCenter[1]>=180||result.DefaultZoom<0||result.DefaultZoom>19||result.Attribution.Length==0)throw new InvalidDataException("Invalid geo viewport/source");
            if(!new[]{"OpenStreetMap","MapboxStreets","MapboxDark","MapboxSatellite","MapboxLight"}.Contains(result.RequestedProvider))throw new InvalidDataException("Invalid geo requested provider");
            if(partial&&(inherited!.FeatureRevision!=result.FeatureRevision||inherited.Store!=result.Store||inherited.Timeline!=result.Timeline||inherited.ViewId!=result.ViewId))throw new InvalidDataException("Geo partial viewport references unknown original features");
            result.FeatureBytes=partial?inherited!.FeatureBytes:System.Text.Encoding.UTF8.GetByteCount(features!.ToString(Newtonsoft.Json.Formatting.None));if(partial)result.EncodedBytes+=result.FeatureBytes+16;
            var identities=new HashSet<string>();int vertices=0,clamped=partial?inherited!.MercatorClamped:0,wrapped=partial?inherited!.LongitudeWrapped:0;
            for(int i=0;i<(features?.Count??0);i++){
                var row=features![i];var kind=Text(row["kind"],16,"feature kind");if(!(row["latlon"]is JArray positions)||positions.Count>MaxVertices-vertices||!(row["rgba"]is JArray colors)||colors.Count!=4||kind!="points"&&kind!="line"||kind=="points"&&positions.Count!=1||kind=="line"&&positions.Count<2)throw new InvalidDataException("Invalid geo feature geometry");
                var feature=new Feature{EntityIndex=UInt(row["entity_idx"],"source"),Instance=UInt(row["instance"],"instance"),Kind=kind,SourceRowId=Text(row["source_row_id"],36,"RowId"),SampleTime=Time(row["sample_time"]),Radius=(float)Number(row["radius"],"radius"),LatLon=new double[positions.Count][],Color=new byte[4]};
                if(feature.SourceRowId.Length!=36||!feature.SourceRowId.StartsWith("row_",StringComparison.Ordinal)||!feature.SourceRowId.Substring(4).All(Uri.IsHexDigit)||float.IsNaN(feature.Radius)||float.IsInfinity(feature.Radius))throw new InvalidDataException("Invalid geo source RowId/radius");
                var identity=feature.EntityIndex.ToString(CultureInfo.InvariantCulture)+":"+kind+":"+feature.SourceRowId+":"+feature.Instance.ToString(CultureInfo.InvariantCulture);if(!identities.Add(identity))throw new InvalidDataException("Duplicate geo source feature");
                for(int c=0;c<4;c++){var channel=UInt(colors[c],"color");if(channel>255)throw new InvalidDataException("Invalid geo color");feature.Color[c]=(byte)channel;}
                for(int j=0;j<positions.Count;j++){var position=Pair(positions[j],"position");feature.LatLon[j]=position;if(Math.Abs(position[0])>GeoProjection.LatitudeLimit)clamped++;if(position[1]<-180||position[1]>180)wrapped++;}vertices+=positions.Count;result.Features[i]=feature;
            }
            if(UInt(value["mercator_clamped"],"Mercator count")!=clamped||UInt(value["longitude_wrapped"],"longitude count")!=wrapped)throw new InvalidDataException("Geo projection diagnostics do not match original coordinates");result.MercatorClamped=clamped;result.LongitudeWrapped=wrapped;
            var tileKeys=new HashSet<string>();for(int i=0;i<tiles.Count;i++){var row=tiles[i];var z=UInt(row["z"],"tile zoom");var x=UInt(row["x"],"tile x");var y=UInt(row["y"],"tile y");if(row["wrap"]?.Type!=JTokenType.Integer||!int.TryParse(row["wrap"]!.ToString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var wrap)||wrap<-2||wrap>2||z>19||x>=(1u<<((int)z))||y>=(1u<<((int)z)))throw new InvalidDataException("Invalid geo XYZ tile");var key=z+":"+x+":"+y+":"+wrap;if(!tileKeys.Add(key))throw new InvalidDataException("Duplicate geo tile placement");result.Tiles[i]=new Tile{Z=(byte)z,X=x,Y=y,Wrap=wrap,BlobId=StrictJson.Unsigned64(row["blob_id"])};}
            return result;
        }
        public GeoPanel VisibleSources(Func<uint,bool> visible){var clone=(GeoPanel)MemberwiseClone();clone.Features=Features.Where(feature=>visible(feature.EntityIndex)).ToArray();clone.MercatorClamped=clone.Features.Sum(f=>f.LatLon.Count(p=>Math.Abs(p[0])>GeoProjection.LatitudeLimit));clone.LongitudeWrapped=clone.Features.Sum(f=>f.LatLon.Count(p=>p[1]<-180||p[1]>180));return clone;}
    }
    /// <summary>Candidate parsing and aggregate admission precede mutation; source changes retire all data.</summary>
    public sealed class GeoPanels
    {
        readonly Dictionary<uint,GeoPanel> frames=new Dictionary<uint,GeoPanel>();readonly HashSet<uint> active=new HashSet<uint>();readonly Dictionary<uint,ulong> expected=new Dictionary<uint,ulong>();public long Revision{get;private set;}
        public IEnumerable<ulong> RequiredBlobIds=>frames.Where(pair=>active.Contains(pair.Key)).SelectMany(pair=>pair.Value.RequiredBlobIds).Distinct();
        public bool TryGet(uint view,ulong featureRevision,out GeoPanel? frame){if(frames.TryGetValue(view,out var found)&&found.FeatureRevision==featureRevision){frame=found;return true;}frame=null;return false;}
        public void Apply(JObject message,string expectedStore){var view=GeoPanel.UInt(message["view_id"],"view");if(!active.Contains(view))return;var revision=StrictJson.Unsigned64(message["feature_revision"]);if(expected.TryGetValue(view,out var expectedRevision)&&expectedRevision!=revision)return;frames.TryGetValue(view,out var inherited);var candidate=GeoPanel.Read(message,inherited);if(candidate.Store!=expectedStore)throw new InvalidDataException("Geo frame belongs to another recording");if(!active.Contains(candidate.ViewId)||expected.TryGetValue(candidate.ViewId,out var desired)&&desired!=candidate.FeatureRevision)return;if(!frames.ContainsKey(candidate.ViewId)&&frames.Count>=GeoPanel.MaxViews)throw new InvalidDataException("Geo panel cache exceeds8 views");var all=frames.Values.Where(frame=>frame.ViewId!=candidate.ViewId).Concat(new[]{candidate}).ToArray();if(all.Sum(frame=>frame.EncodedBytes)>GeoPanel.MaxBytes||all.Sum(frame=>frame.Features.Length)>GeoPanel.MaxFeatures||all.Sum(frame=>frame.Features.Sum(feature=>feature.LatLon.Length))>GeoPanel.MaxVertices)throw new InvalidDataException("Aggregate geo metadata admission exceeded");frames[candidate.ViewId]=candidate;Revision++;}
        public void RetainViews(IEnumerable<uint> views){var next=new HashSet<uint>(views);if(next.Count>GeoPanel.MaxViews)throw new InvalidDataException("Geo visible view admission exceeded");if(active.SetEquals(next))return;foreach(var key in frames.Keys.Where(key=>!next.Contains(key)).ToArray())frames.Remove(key);foreach(var key in expected.Keys.Where(key=>!next.Contains(key)).ToArray())expected.Remove(key);active.Clear();foreach(var key in next)active.Add(key);Revision++;}
        public void Expect(IEnumerable<KeyValuePair<uint,ulong>> views){var next=views.ToArray();if(next.Select(v=>v.Key).Distinct().Count()!=next.Length||next.Length>GeoPanel.MaxViews)throw new InvalidDataException("Duplicate or excessive geo view expectations");RetainViews(next.Select(v=>v.Key));bool changed=expected.Count!=next.Length||next.Any(v=>!expected.TryGetValue(v.Key,out var prior)||prior!=v.Value);if(!changed)return;expected.Clear();foreach(var view in next)expected.Add(view.Key,view.Value);foreach(var key in frames.Keys.Where(key=>!expected.TryGetValue(key,out var wanted)||frames[key].FeatureRevision!=wanted).ToArray())frames.Remove(key);Revision++;}
        public void Clear(){frames.Clear();active.Clear();expected.Clear();Revision++;}
    }
    public static class GeoProjection
    {
        public const double LatitudeLimit=85.0511287798066,EarthCircumference=40075016.68557849;
        public static double WrapLongitude(double value)=>value>=-180&&value<180?value:((value+180)%360+360)%360-180;
        public static double[] World(double latitude,double longitude){var phi=Math.Max(-LatitudeLimit,Math.Min(LatitudeLimit,latitude))*Math.PI/180;return new[]{(WrapLongitude(longitude)+180)/360,(1-Math.Log(Math.Tan(phi)+1/Math.Cos(phi))/Math.PI)/2};}
        public static double[] LatLon(double x,double y)=>new[]{Math.Atan(Math.Sinh(Math.PI*(1-2*Math.Max(0,Math.Min(1,y)))))*180/Math.PI,WrapLongitude(x*360-180)};
        public static double WorldPixels(double zoom)=>256*Math.Pow(2,zoom);
        public static double[] Project(double[] center,double zoom,double[] coordinate){var a=World(center[0],center[1]);var b=World(coordinate[0],coordinate[1]);var dx=((b[0]-a[0]+.5)%1+1)%1-.5;var pixels=WorldPixels(zoom);return new[]{dx*pixels,(b[1]-a[1])*pixels};}
        public static double[] Pan(double[] center,double zoom,double dx,double dy){var c=World(center[0],center[1]);var pixels=WorldPixels(zoom);return LatLon(c[0]-dx/pixels,c[1]-dy/pixels);}
        public static double RadiusPixels(float radius,double latitude,double zoom)=>radius<0?-(double)radius:radius*WorldPixels(zoom)/(EarthCircumference*Math.Cos(Math.Max(-LatitudeLimit,Math.Min(LatitudeLimit,latitude))*Math.PI/180));
    }
}
