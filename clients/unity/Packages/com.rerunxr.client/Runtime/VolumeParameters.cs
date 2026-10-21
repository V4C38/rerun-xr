#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Column-major world-from-unit-volume, including full source
    /// affine, first InstancePose and Volume3D local calibration. No inverse
    /// world reconstruction or diagonal-scale assumption is permitted.</summary>
    public sealed class VolumeParameters
    {
        public float[] world_from_volume=Array.Empty<float>();
        public long[] source_dimensions=Array.Empty<long>();
        public long source_voxels;
        public double source_hz,delivered_hz;
        public bool static_data;
        public long? source_sample_time;
        public long sample_time;
        public string? reason;
        static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        static bool Numeric(JToken token)=>token.Type==JTokenType.Integer||token.Type==JTokenType.Float;
        public static VolumeParameters Read(JObject raw)
        {
            try
            {
                if(!(raw["world_from_volume"] is JArray matrix)||matrix.Count!=16||!matrix.All(Numeric)||
                   !(raw["source_dimensions"] is JArray dimensions)||dimensions.Count!=3||dimensions.Any(v=>v.Type!=JTokenType.Integer))
                    throw new InvalidDataException("Missing volume calibration or source dimensions");
                foreach(var name in new[]{"sample_time","source_sample_time"})if(raw[name]!=null&&raw[name]!.Type!=JTokenType.Null&&raw[name]!.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid volume sample time type");
                foreach(var name in new[]{"source_hz","delivered_hz"})if(raw[name]!=null&&!Numeric(raw[name]!))throw new InvalidDataException("Invalid volume rate type");
                if(raw["static_data"]!=null&&raw["static_data"]!.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid volume static flag");
                if(raw["source_voxels"]!=null&&raw["source_voxels"]!.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid volume source count");
                var result=raw.ToObject<VolumeParameters>()??throw new InvalidDataException("Missing volume metadata");
                var m=result.world_from_volume;
                if(m.Length!=16||m.Any(v=>!Finite(v))||m[3]!=0||m[7]!=0||m[11]!=0||m[15]!=1)
                    throw new InvalidDataException("Volume transform is not a finite affine matrix");
                double determinant=(double)m[0]*(m[5]*(double)m[10]-m[9]*(double)m[6])-
                    (double)m[4]*(m[1]*(double)m[10]-m[9]*(double)m[2])+
                    (double)m[8]*(m[1]*(double)m[6]-m[5]*(double)m[2]);
                if(!Finite(determinant)||determinant==0)throw new InvalidDataException("Volume transform is singular");
                if(result.source_dimensions.Length!=3||result.source_dimensions.Any(v=>v<1||v>uint.MaxValue)||
                   !Finite(result.source_hz)||!Finite(result.delivered_hz)||result.source_hz<0||result.delivered_hz<0)
                    throw new InvalidDataException("Invalid volume source metadata");
                long sourceCount=1;foreach(var value in result.source_dimensions)sourceCount=checked(sourceCount*value);
                if(raw["source_voxels"]!=null&&result.source_voxels!=sourceCount)throw new InvalidDataException("Volume source count disagrees with dimensions");
                if(raw["bounds_min"]!=null||raw["bounds_max"]!=null){if(!(raw["bounds_min"]is JArray lo)||!(raw["bounds_max"]is JArray hi)||lo.Count!=3||hi.Count!=3||!lo.All(Numeric)||!hi.All(Numeric))throw new InvalidDataException("Invalid volume bounds");for(var axis=0;axis<3;axis++)if(!Finite(lo[axis].Value<double>())||!Finite(hi[axis].Value<double>())||lo[axis].Value<double>()>hi[axis].Value<double>())throw new InvalidDataException("Nonfinite or reversed volume bounds");}
                result.source_voxels=sourceCount;
                return result;
            }
            catch(Exception error) when(error is Newtonsoft.Json.JsonException||error is OverflowException||error is FormatException||error is ArgumentException)
            { throw new InvalidDataException("Invalid volume metadata",error); }
        }
        public void Validate(VolumeTile tile)
        {
            if(tile.Width>source_dimensions[0]||tile.Height>source_dimensions[1]||tile.Depth>source_dimensions[2])
                throw new InvalidDataException("Delivered volume upsamples its original source");
        }
    }
}
