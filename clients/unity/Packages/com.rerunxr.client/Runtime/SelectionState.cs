#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class EntityRate
    {
        public string Class{get;}public uint ClassCap{get;}public uint? Desired{get;}public uint Effective{get;}
        public EntityRate(JObject value){Class=Text(value["rate_class"],64);if(!Classes.Contains(Class))throw new InvalidDataException("Unknown entity rate class");ClassCap=Rate(value["class_cap"]);Desired=value["hz"]==null||value["hz"]!.Type==JTokenType.Null?null:Rate(value["hz"]);Effective=Rate(value["effective_hz"]);if(Effective!=Math.Min(Desired??ClassCap,ClassCap))throw new InvalidDataException("Entity rate exceeds desired/class admission");}
        public static readonly string[] Classes={"points","meshes","images","depth","transforms","video_transcoded","splats","volumes","graphs","geo"};
        static uint Rate(JToken? token){var value=StrictJson.Unsigned64(token);if(value<1||value>30)throw new InvalidDataException("Entity rate must be1..30Hz");return(uint)value;}
        internal static string Text(JToken? token,int limit){if(token?.Type!=JTokenType.String)throw new InvalidDataException("Expected selection text");var value=token.Value<string>()!;if(value.Length==0||value.Length>limit)throw new InvalidDataException("Selection text exceeds bounds");return value;}
    }
    public sealed class SourceSelection
    {
        public ulong RequestId{get;}public ulong? OfferId{get;}public PresentationKey Key{get;}public string Path{get;}public string SpaceOrigin{get;}public string Timeline{get;}public long Time{get;}public long ComponentQueryTime{get;}public EntityRate? Rate{get;}public string[] RateClasses{get;}readonly JArray transformSources;public JArray TransformSources=>(JArray)transformSources.DeepClone();public double SourceHz{get;}public double DeliveredHz{get;}public double? PoseSourceHz{get;}public double? PoseDeliveredHz{get;}public bool OwnTreeTransformSource{get;}
        public ulong? SourceDensity{get;}public ulong? DeliveredDensity{get;}public string? DensityUnit{get;}
        readonly JArray components;readonly JObject? hit;
        public JArray Components=>(JArray)components.DeepClone();public JObject? Hit=>hit==null?null:(JObject)hit.DeepClone();public bool Truncated{get;}
        public SourceSelection(JObject value){
            OfferId=value["offer_id"]==null||value["offer_id"]!.Type==JTokenType.Null?null:StrictJson.Unsigned64(value["offer_id"]);RequestId=StrictJson.Unsigned64(value["request_id"]);Key=new PresentationKey(U32(value["view_id"]),U32(value["entity_idx"]));Path=EntityRate.Text(value["entity_path"],4096);SpaceOrigin=EntityRate.Text(value["space_origin"],4096);Timeline=EntityRate.Text(value["timeline"],256);if(Path[0]!='/'||SpaceOrigin[0]!='/')throw new InvalidDataException("Selected source/origin must be absolute");
            if(value["t"]?.Type!=JTokenType.Integer||!long.TryParse(value["t"]!.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var time))throw new InvalidDataException("Invalid selection source time");Time=time;
            var query=value["component_query_time"];if(query==null)ComponentQueryTime=Time;else{if(query.Type!=JTokenType.Integer||!long.TryParse(query.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var selectedQuery)||selectedQuery>Time)throw new InvalidDataException("Invalid selected component query time");ComponentQueryTime=selectedQuery;}
            Rate=value["rate"]is JObject rate?new EntityRate(rate):null;
            var transforms=value["transform_sources"] as JArray??new JArray();if(transforms.Count>256||System.Text.Encoding.UTF8.GetByteCount(transforms.ToString(Formatting.None))>131072)throw new InvalidDataException("Transform source controls exceed bounds");
            var transformPaths=new HashSet<string>();var transformIds=new HashSet<uint>();
            foreach(var item in transforms){if(item is not JObject row)throw new InvalidDataException("Invalid transform source control");var index=U32(row["entity_idx"]);var path=EntityRate.Text(row["path"],4096);if(path[0]!='/'||!transformPaths.Add(path)||!transformIds.Add(index))throw new InvalidDataException("Transform source paths/identities must be unique and absolute");var sourceHz=Hertz(row["source_hz"]);var deliveredHz=Hertz(row["delivered_hz"]);if(deliveredHz>sourceHz+0.000001)throw new InvalidDataException("Transform delivery exceeds source");var cap=StrictJson.Unsigned64(row["cap_hz"]);if(cap<1||cap>30)throw new InvalidDataException("Invalid transform source cap");if(row["sample_time"]?.Type!=JTokenType.Integer||!long.TryParse(row["sample_time"]!.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))throw new InvalidDataException("Invalid transform sample time");if(row["static_data"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Missing static transform fact");if(row["hz"]!=null&&row["hz"]!.Type!=JTokenType.Null){var desired=StrictJson.Unsigned64(row["hz"]);if(desired<1||desired>30)throw new InvalidDataException("Invalid desired transform cap");}}
            transformSources=(JArray)transforms.DeepClone();OwnTreeTransformSource=transforms.Any(item=>U32(item["entity_idx"])==Key.EntityIndex);
            if(value["pose_delivery"] is JObject poseDelivery){PoseSourceHz=Hertz(poseDelivery["source_hz"]);PoseDeliveredHz=Hertz(poseDelivery["delivered_hz"]);if(PoseDeliveredHz>PoseSourceHz+0.000001)throw new InvalidDataException("Pose delivery exceeds source");}
            if(value["density"]is JObject density){SourceDensity=StrictJson.Unsigned64(density["source"]);DeliveredDensity=StrictJson.Unsigned64(density["delivered"]);DensityUnit=EntityRate.Text(density["unit"],64);if(DeliveredDensity>SourceDensity)throw new InvalidDataException("Selected density exceeds source");}
            if(value["rate_classes"]is JArray classes){if(classes.Count>EntityRate.Classes.Length||classes.Any(item=>item.Type!=JTokenType.String||!EntityRate.Classes.Contains(item.Value<string>())))throw new InvalidDataException("Invalid selected rate classes");RateClasses=classes.Values<string>().ToArray()!;if(RateClasses.Distinct().Count()!=RateClasses.Length||Rate!=null&&!RateClasses.Contains(Rate.Class))throw new InvalidDataException("Inconsistent selected rate classes");}else RateClasses=Rate==null?Array.Empty<string>():new[]{Rate.Class};
            SourceHz=Rate==null?0:Hertz(value["rate"]?["source_hz"]);DeliveredHz=Rate==null?0:Hertz(value["rate"]?["delivered_hz"]);if(DeliveredHz>SourceHz+.000001)throw new InvalidDataException("Selection delivered rate exceeds source");
            if(value["components"]is not JArray rows||rows.Count>64||System.Text.Encoding.UTF8.GetByteCount(rows.ToString(Formatting.None))>65536)throw new InvalidDataException("Selection component response exceeds bounds");
            foreach(var component in rows){if(component is not JObject row||row["component"]?.Type!=JTokenType.String||System.Text.Encoding.UTF8.GetByteCount(row.ToString(Formatting.None))>8192)throw new InvalidDataException("Invalid selected component");}
            components=(JArray)rows.DeepClone();if(value["truncated"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Missing selection truncation state");Truncated=value["truncated"]!.Value<bool>();
            if(value["hit"]==null||value["hit"]!.Type==JTokenType.Null){hit=null;return;}
            if(!OfferId.HasValue||OfferId.Value==0)throw new InvalidDataException("Spatial selection omitted offered epoch credential");
            if(value["hit"]is not JObject selected||selected["pos"]is not JArray position||position.Count!=3)throw new InvalidDataException("Invalid selection hit");
            foreach(var coordinate in position){if(coordinate.Type!=JTokenType.Float&&coordinate.Type!=JTokenType.Integer)throw new InvalidDataException("Pick position must be numeric");var v=coordinate.Value<double>();if(double.IsNaN(v)||double.IsInfinity(v))throw new InvalidDataException("Pick position must be finite");}
            var kind=EntityRate.Text(selected["kind"],16);if(!new[]{"point","depth","line","mesh","voxel","instance"}.Contains(kind))throw new InvalidDataException("Invalid selection primitive kind");_=StrictJson.Unsigned64(selected["blob_id"]);_=U32(selected["primitive_index"]);_=U32(selected["pose_index"]);if(selected["source_pixel"]is JArray pixel){if(kind!="depth"||pixel.Count!=2)throw new InvalidDataException("Invalid original depth pixel");foreach(var coordinate in pixel)_=U32(coordinate);}hit=(JObject)selected.DeepClone();
        }
        static double Hertz(JToken? token){if(token==null||token.Type!=JTokenType.Integer&&token.Type!=JTokenType.Float)throw new InvalidDataException("Invalid selected delivery rate");var value=token.Value<double>();if(double.IsNaN(value)||double.IsInfinity(value)||value<0)throw new InvalidDataException("Invalid selected delivery rate");return value;}
        static uint U32(JToken? token){var value=StrictJson.Unsigned64(token);if(value>uint.MaxValue)throw new InvalidDataException("Selection identity exceeds u32");return(uint)value;}
    }
}
