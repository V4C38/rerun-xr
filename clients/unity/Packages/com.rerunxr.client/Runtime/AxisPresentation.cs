#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Bounded source-authored axes and current direct-frame draw placements.
    /// One LINE resource is shared by every frame, source instance and view.</summary>
    public sealed class AxisPresentation
    {
        public const int MaximumFrames=32768;
        public double[][] RootFromAxes {get;private set;}=Array.Empty<double[]>();
        public string[] Frames {get;private set;}=Array.Empty<string>();
        public bool Fallback {get;private set;}
        public bool SceneFallback {get;private set;}
        public float Length {get;private set;}
        public float FallbackScale {get;private set;}
        public static KeyValuePair<ulong,AxisPresentation>[] ReadDraws(JObject parameters,ulong[] blobIds){
            if(parameters["axes_draws"] is JToken token){
                if(!(token is JArray draws)||draws.Count>MaximumFrames)throw new InvalidDataException("Invalid per-blob axes draws");
                var result=new KeyValuePair<ulong,AxisPresentation>[draws.Count];var seen=new HashSet<ulong>();long count=0;
                for(int i=0;i<draws.Count;i++){var draw=draws[i];if(!(draw is JObject))throw new InvalidDataException("Invalid axes draw");ulong id=StrictJson.Unsigned64(draw["blob_id"]);if(!blobIds.Contains(id)||!seen.Add(id))throw new InvalidDataException("Axes draw must reference a unique delivered LINE blob");var presentation=Read(new JObject{{"archetypes",new JArray("rerun.archetypes.TransformAxes3D")},{"provenance",draw["presentation"]?.DeepClone()}})??throw new InvalidDataException("Missing axes presentation");count+=presentation.RootFromAxes.Length;if(count>MaximumFrames)throw new InvalidDataException("Axes draw frame admission exceeded");result[i]=new KeyValuePair<ulong,AxisPresentation>(id,presentation);}return result;
            }
            if(Read(parameters)!=null)throw new InvalidDataException("Transform axes require explicit per-blob draws");return Array.Empty<KeyValuePair<ulong,AxisPresentation>>();
        }
        public static AxisPresentation? Read(JObject parameters)
        {
            if(!(parameters["archetypes"] is JArray archetypes)||!archetypes.Any(value=>value.Type==JTokenType.String&&(string?)value=="rerun.archetypes.TransformAxes3D"))return null;
            if(!(parameters["provenance"] is JObject metadata)||!(metadata["axis_frames"] is JArray frames)||frames.Count==0||frames.Count>MaximumFrames)throw new InvalidDataException("Invalid transform axes frame admission");
            var lengths=PoseDrawParameters.Numbers(new JArray(metadata["axis_length"]?.DeepClone()??JValue.CreateNull()),1);if(lengths[0]==0)throw new InvalidDataException("Zero transform axes presentation");
            if(metadata["axis_scene_fallback"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid axes fallback kind");
            if(metadata["show_frame"]?.Type!=JTokenType.Boolean||metadata["axis_length_fallback"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid transform axes settings");
            var scale=PoseDrawParameters.Numbers(new JArray(metadata["axis_fallback_scale"]?.DeepClone()??JValue.CreateNull()),1)[0];if(scale<=0||scale>1)throw new InvalidDataException("Invalid transform axes fallback scale");
            ulong source=StrictJson.Unsigned64(metadata["source_frames"]);if(source<(ulong)frames.Count||source>1000000)throw new InvalidDataException("Invalid transform axes source count");
            var result=new AxisPresentation{RootFromAxes=new double[frames.Count][],Frames=new string[frames.Count],Fallback=(bool)metadata["axis_length_fallback"]!,SceneFallback=(bool)metadata["axis_scene_fallback"]!,Length=(float)lengths[0],FallbackScale=(float)scale};
            long bytes=0;
            for(int i=0;i<frames.Count;i++){
                var frame=frames[i];if(!(frame is JObject)||frame["frame"]?.Type!=JTokenType.String||frame["source_instance"]?.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid transform axes frame identity");
                long instance;try{instance=(long)frame["source_instance"]!;}catch(Exception error)when(error is OverflowException||error is FormatException){throw new InvalidDataException("Invalid axes instance",error);}if(instance<0||instance>=MaximumFrames)throw new InvalidDataException("Invalid axes source instance");
                string name=(string)frame["frame"]!;bytes+=name.Length*2L;if(name.Length>16384||bytes>1024*1024)throw new InvalidDataException("Transform axes frame labels exceed admission");
                result.Frames[i]=name;result.RootFromAxes[i]=PoseDrawParameters.Numbers(frame["root_from_axes"],12);
            }
            return result;
        }
    }
}
