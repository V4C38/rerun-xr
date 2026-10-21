#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Typed optional image layers/overlays. Binary IMG minor0 stays unchanged.</summary>
    public sealed class ImageRasterLayer
    {
        public ulong BlobId{get;internal set;}
        public string SourceKind{get;internal set;}="Image";
        public int[] SourceResolution{get;internal set;}=Array.Empty<int>();
        public double[] ImageFromPixel{get;internal set;}=ImageComposition.Identity();
        public float Opacity{get;internal set;}=1;
        public float DrawOrder{get;internal set;}=-10;
        public int Filter{get;internal set;}=1;
        public int MinFilter{get;internal set;}=2;
        public long? SampleTime{get;internal set;}
        public long? SourcePts{get;internal set;}
    }
    public sealed class ImageOverlayPrimitive
    {
        public string Kind{get;internal set;}="path";
        public float[][] Positions{get;internal set;}=Array.Empty<float[]>();
        public byte[] Rgba{get;internal set;}=Array.Empty<byte>();
        public float Radius{get;internal set;}
        public bool Closed{get;internal set;}
        public uint SourceInstance{get;internal set;}
        public string? Label{get;internal set;}
        public float[]? LabelPosition{get;internal set;}
        public int VertexCost=>Kind=="point"?48:Kind=="ellipse"?192:Math.Max(0,Positions.Length-1+(Closed?1:0))*4+(Kind=="arrow"?3:0);
    }
    public sealed class ImageOverlayLayer
    {
        public bool PlacementValid{get;internal set;}=true;
        public uint EntityIndex{get;internal set;}
        public string EntityPath{get;internal set;}="";
        public string SourceKind{get;internal set;}="";
        public double[] ImageFromPixel{get;internal set;}=ImageComposition.Identity();
        public float DrawOrder{get;internal set;}
        public ImageOverlayPrimitive[] Primitives{get;internal set;}=Array.Empty<ImageOverlayPrimitive>();
        public int SourcePrimitives{get;internal set;}
    }
    public sealed class ImageComposition
    {
        public const int MaximumLayers=3,MaximumOverlayVertices=60000,MaximumOverlayLabels=200;
        public int[] CanvasResolution{get;private set;}=Array.Empty<int>();
        public double[] CanvasFromPixel{get;private set;}=Identity();
        public bool OverlayOnly{get;private set;}
        public ImageRasterLayer[] Rasters{get;private set;}=Array.Empty<ImageRasterLayer>();
        public ImageOverlayLayer[] Overlays{get;private set;}=Array.Empty<ImageOverlayLayer>();
        public ulong[] RequiredIds{get;private set;}=Array.Empty<ulong>();
        public int OverlayVertices{get;private set;}
        /// <summary>Compose independently validated source snapshots without re-encoding pixels.</summary>
        public static ImageComposition Combine(IEnumerable<ImageComposition> snapshots){
            var inputs=snapshots.Take(65).ToArray();if(inputs.Length==0||inputs.Length>64)throw new InvalidDataException("Recorded canvas source count exceeds bound");
            var rasters=inputs.SelectMany(input=>input.Rasters).ToArray();if(rasters.Length>192)throw new InvalidDataException("Recorded canvas raster count exceeds bound");
            var overlays=new Dictionary<(uint,string),ImageOverlayLayer>();foreach(var input in inputs)foreach(var layer in input.Overlays){var key=(layer.EntityIndex,layer.SourceKind);if(!overlays.ContainsKey(key))overlays.Add(key,layer);}
            var vertices=overlays.Values.Sum(layer=>layer.Primitives.Sum(primitive=>primitive.VertexCost));var labels=overlays.Values.Sum(layer=>layer.Primitives.Count(primitive=>primitive.Label!=null));if(vertices>MaximumOverlayVertices||labels>MaximumOverlayLabels)throw new InvalidDataException("Recorded canvas aggregate overlay budget exceeded");
            return new ImageComposition{CanvasResolution=inputs[0].CanvasResolution,CanvasFromPixel=inputs[0].CanvasFromPixel,OverlayOnly=rasters.Length==0,Rasters=rasters.OrderBy(layer=>layer.DrawOrder).ThenBy(layer=>layer.SourceKind,StringComparer.Ordinal).ThenBy(layer=>layer.BlobId).ToArray(),Overlays=overlays.Values.OrderBy(layer=>layer.DrawOrder).ThenBy(layer=>layer.EntityPath,StringComparer.Ordinal).ThenBy(layer=>layer.SourceKind,StringComparer.Ordinal).ToArray(),RequiredIds=rasters.Select(layer=>layer.BlobId).Distinct().ToArray(),OverlayVertices=vertices};
        }
        public static double[] Identity()=>new double[]{1,0,0,1,0,0};
        static double Number(JToken? token)
        {
            if(token==null||(token.Type!=JTokenType.Float&&token.Type!=JTokenType.Integer)||!double.TryParse(token.ToString(Formatting.None),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)||double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new InvalidDataException("Invalid image layer number");return value;
        }
        static float Scalar(JObject data,string name,float fallback)=>data[name]==null?fallback:(float)Number(data[name]);
        static long Integer(JToken? token,long min,long max)
        {
            if(token?.Type!=JTokenType.Integer||!long.TryParse(token.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var value)||value<min||value>max)throw new InvalidDataException("Invalid image layer integer");return value;
        }
        static double[] Affine(JToken? token)
        {
            if(token==null)return Identity();if(token is not JArray values||values.Count!=6)throw new InvalidDataException("Invalid image affine dimensions");return values.Select(Number).ToArray();
        }
        static int[] Resolution(JToken? token)
        {
            if(token is not JArray values||values.Count!=2)throw new InvalidDataException("Missing image source resolution");return values.Select(value=>(int)Integer(value,1,16384)).ToArray();
        }
        static string Text(JToken? token,int maximum,string fallback="")
        {
            if(token==null)return fallback;if(token.Type!=JTokenType.String)throw new InvalidDataException("Invalid image source text");var value=(string)token!;if(Encoding.UTF8.GetByteCount(value)>maximum)throw new InvalidDataException("Image source text exceeds byte budget");return value;
        }
        static ImageRasterLayer Raster(JObject data,ulong id)
        {
            var kind=Text(data["source_kind"],64,"Image");if(kind!="Image"&&kind!="EncodedImage"&&kind!="SegmentationImage"&&kind!="VideoTranscode")throw new InvalidDataException("Invalid image source kind");
            var opacity=Scalar(data,"opacity",1);if(opacity<0||opacity>1)throw new InvalidDataException("Invalid image opacity");var filter=data["filter"]==null?1:(int)Integer(data["filter"],1,3);if(kind=="SegmentationImage"&&filter!=1)throw new InvalidDataException("Segmentation filtering must preserve classes");
            return new ImageRasterLayer{BlobId=id,SourceKind=kind,SourceResolution=Resolution(data["source_resolution"]??data["resolution"]),ImageFromPixel=Affine(data["image_from_pixel"]),Opacity=opacity,DrawOrder=Scalar(data,"draw_order",kind=="SegmentationImage"?0:-10),Filter=filter,MinFilter=kind=="SegmentationImage"?1:2,SampleTime=data["sample_time"]==null?null:Integer(data["sample_time"],long.MinValue,long.MaxValue),SourcePts=data["source_pts"]==null?null:Integer(data["source_pts"],long.MinValue,long.MaxValue)};
        }
        public static ImageComposition Read(JObject parameters,IEnumerable<ulong> primary,IEnumerable<ulong> resources)=>ReadCanvas(parameters,primary,resources,false);
        public static ImageComposition ReadNative(JObject parameters)=>ReadCanvas(parameters,Array.Empty<ulong>(),Array.Empty<ulong>(),true);
        static ImageComposition ReadCanvas(JObject parameters,IEnumerable<ulong> primary,IEnumerable<ulong> resources,bool native)
        {
            if(parameters["overlay_only"]!=null&&parameters["overlay_only"]!.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid overlay-only flag");
            var ids=primary.ToArray();var overlayOnly=native||(parameters["overlay_only"]?.Type==JTokenType.Boolean&&(bool)parameters["overlay_only"]!);
            if(ids.Length!=(overlayOnly?0:1))throw new InvalidDataException("Invalid raster/overlay canvas resources");
            var canvasResolution=Resolution(parameters["source_resolution"]??parameters["resolution"]);var canvasAffine=Affine(parameters["image_from_pixel"]);
            var declared=new HashSet<ulong>(resources);var layers=new List<ImageRasterLayer>();if(!overlayOnly)layers.Add(Raster(parameters,ids[0]));
            if(parameters["image_layers"]!=null)
            {
                if(parameters["image_layers"] is not JArray values||values.Count>=MaximumLayers)throw new InvalidDataException("Image raster layer cap exceeded");var kinds=new HashSet<string>(layers.Select(layer=>layer.SourceKind));
                foreach(var value in values){if(value is not JObject layer)throw new InvalidDataException("Invalid image raster layer");var id=StrictJson.Unsigned64(layer["blob_id"]);if(!declared.Contains(id)&&!ids.Contains(id))throw new InvalidDataException("Image layer references undeclared IMG resource");var parsed=Raster(layer,id);if(!kinds.Add(parsed.SourceKind))throw new InvalidDataException("Duplicate image archetype layer");layers.Add(parsed);}
            }
            var overlays=new List<ImageOverlayLayer>();var vertices=0;var labels=0;var labelBytes=0;
            if(parameters["overlay_layers"]!=null)
            {
                if(parameters["overlay_layers"] is not JArray values||values.Count>4096)throw new InvalidDataException("Invalid overlay layer count");var identities=new HashSet<string>();
                foreach(var value in values)
                {
                    if(value is not JObject layer||layer["primitives"] is not JArray primitives||primitives.Count>20000)throw new InvalidDataException("Invalid overlay primitives");
                    var entity=(uint)Integer(layer["entity_idx"],0,uint.MaxValue);var kind=Text(layer["source_kind"],64);if(kind!="Points2D"&&kind!="Boxes2D"&&kind!="LineStrips2D"&&kind!="Arrows2D"&&kind!="Ellipses2D")throw new InvalidDataException("Invalid overlay source kind");if(!identities.Add(entity+":"+kind))throw new InvalidDataException("Duplicate overlay source");var parsed=new List<ImageOverlayPrimitive>();
                    foreach(var primitive in primitives)
                    {
                        if(primitive is not JObject p||p["positions"] is not JArray positions||positions.Count>15001||p["rgba"] is not JArray rgba||rgba.Count!=4)throw new InvalidDataException("Invalid overlay primitive");
                        var shape=Text(p["kind"],16);if(shape!="point"&&shape!="path"&&shape!="arrow"&&shape!="ellipse")throw new InvalidDataException("Invalid overlay shape");if((shape=="point"&&positions.Count!=1)||((shape=="arrow"||shape=="ellipse")&&positions.Count!=2)||(shape=="path"&&positions.Count<2))throw new InvalidDataException("Invalid overlay primitive arity");
                        var xy=positions.Select(position=>position is JArray pair&&pair.Count==2?pair.Select(value=>(float)Number(value)).ToArray():throw new InvalidDataException("Invalid overlay coordinate")).ToArray();if(shape=="ellipse"&&xy[1].Any(v=>v<0))throw new InvalidDataException("Negative ellipse half size");
                        if(p["closed"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid overlay closure");var label=p["label"]?.Type==JTokenType.Null?null:p["label"]==null?null:Text(p["label"],4096);if(label!=null){labels++;labelBytes+=Encoding.UTF8.GetByteCount(label);}
                        var item=new ImageOverlayPrimitive{Kind=shape,Positions=xy,Rgba=rgba.Select(channel=>(byte)Integer(channel,0,255)).ToArray(),Radius=(float)Number(p["radius"]),Closed=(bool)p["closed"]!,SourceInstance=(uint)Integer(p["source_instance"],0,uint.MaxValue),Label=label,LabelPosition=p["label_position"]==null||p["label_position"]!.Type==JTokenType.Null?null:p["label_position"] is JArray anchor&&anchor.Count==2?anchor.Select(value=>(float)Number(value)).ToArray():throw new InvalidDataException("Invalid overlay label anchor")};vertices=checked(vertices+item.VertexCost);if(vertices>MaximumOverlayVertices||labels>MaximumOverlayLabels||labelBytes>65536)throw new InvalidDataException("Overlay geometry/text budget exceeded");parsed.Add(item);
                    }
                    if(layer["placement_valid"]!=null&&layer["placement_valid"]!.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid overlay placement validity");
                    var source=(int)Integer(layer["source_primitives"],parsed.Count,int.MaxValue);overlays.Add(new ImageOverlayLayer{PlacementValid=layer["placement_valid"]==null||(bool)layer["placement_valid"]!,EntityIndex=entity,EntityPath=Text(layer["entity_path"]??layer["path"],4096),SourceKind=kind,ImageFromPixel=Affine(layer["image_from_pixel"]),DrawOrder=Scalar(layer,"draw_order",0),Primitives=parsed.ToArray(),SourcePrimitives=source});
                }
            }
            if(overlayOnly&&layers.Count>0)throw new InvalidDataException("Overlay-only canvas cannot declare raster pixels");
            return new ImageComposition{RequiredIds=layers.Select(layer=>layer.BlobId).Distinct().ToArray(),OverlayVertices=vertices,CanvasResolution=canvasResolution,CanvasFromPixel=canvasAffine,OverlayOnly=overlayOnly,Rasters=layers.OrderBy(layer=>layer.DrawOrder).ThenBy(layer=>layer.SourceKind,StringComparer.Ordinal).ToArray(),Overlays=overlays.Where(layer=>layer.PlacementValid).OrderBy(layer=>layer.DrawOrder).ThenBy(layer=>layer.EntityPath,StringComparer.Ordinal).ThenBy(layer=>layer.SourceKind,StringComparer.Ordinal).ToArray()};
        }
    }
}
