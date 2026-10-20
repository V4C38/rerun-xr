#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Scalar-panel metadata independent of a valid 3D pinhole. Ranges are native source units.</summary>
    public sealed class DepthPanelParameters
    {
        public double[] source_range=Array.Empty<double>();
        public double source_meter;
        public double Meter => source_meter;
        public int colormap;
        public float[] image_from_pixel=new float[]{1,0,0,1,0,0};
        public int[] source_resolution=Array.Empty<int>();
        public int[] sample_origin=new int[]{0,0};
        public int sample_stride=1;
        public int filter=1;
        public static DepthPanelParameters Read(JObject parameters)
        {
            try {
                var result=parameters.ToObject<DepthPanelParameters>()??throw new InvalidDataException("Missing scalar depth panel");
                if(!Numbers(parameters["source_range"],2)||!result.source_range.All(Finite)||
                    !Numbers(parameters["source_meter"],1)||!Finite(result.source_meter)||result.source_meter<=0||!Integer(parameters["colormap"])||result.colormap<1||result.colormap>12||
                    !Numbers(parameters["image_from_pixel"],6)||result.image_from_pixel.Any(v=>float.IsNaN(v)||float.IsInfinity(v))||
                    (parameters["filter"]!=null&&!Integer(parameters["filter"]))||(result.filter<1||result.filter>3))throw new InvalidDataException("Invalid scalar depth panel");
                ValidateCoordinates(result.source_resolution,result.sample_origin,result.sample_stride,parameters);
                return result;
            }catch(Exception error) when(error is Newtonsoft.Json.JsonException||error is OverflowException||error is FormatException||error is ArgumentException){throw new InvalidDataException("Invalid scalar depth panel",error);}
        }
        internal static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
        internal static bool Integer(JToken? value)=>value?.Type==JTokenType.Integer;
        internal static bool Numbers(JToken? value,int length)
        {
            if(length==1 && value!=null && (value.Type==JTokenType.Float||value.Type==JTokenType.Integer))return true;
            return value is JArray array&&array.Count==length&&array.All(v=>v.Type==JTokenType.Float||v.Type==JTokenType.Integer);
        }
        internal static void ValidateCoordinates(int[]? resolution,int[]? origin,int stride,JObject? raw=null)
        {
            if(resolution==null||resolution.Length!=2||origin==null||origin.Length!=2||stride<1||stride>16384||resolution.Any(v=>v<1||v>16384)||
                origin[0]<0||origin[1]<0||origin[0]>=resolution[0]||origin[1]>=resolution[1]||
                (raw!=null&&(!(raw["source_resolution"] is JArray r)||r.Count!=2||!r.All(Integer)||
                    (raw["sample_origin"]!=null&&(!(raw["sample_origin"] is JArray o)||o.Count!=2||!o.All(Integer)))||
                    (raw["sample_stride"]!=null&&!Integer(raw["sample_stride"])))))throw new InvalidDataException("Invalid scalar source coordinates");
        }
        internal static void ValidateTile(DepthTile tile,int[] resolution,int[] origin,int stride)
        {
            ValidateCoordinates(resolution,origin,stride);
            if(tile.HasSourceIndices) {
                for(var i=0;i<tile.Pixels;i++) {
                    var index=tile.SourceIndex(i);
                    if(index>=(ulong)resolution[0]*(ulong)resolution[1])throw new InvalidDataException("Depth source index is outside its original image");
                    var x=index%(uint)resolution[0];var y=index/(uint)resolution[0];
                    var left=(long)origin[0]+(long)(i%tile.Width)*stride;var top=(long)origin[1]+(long)(i/tile.Width)*stride;
                    if(x<left||x>=Math.Min(left+stride,resolution[0])||y<top||y>=Math.Min(top+stride,resolution[1]))throw new InvalidDataException("Depth source index is outside its reduction block");
                }
            }
            else if((long)origin[0]+(long)(tile.Width-1)*stride>=resolution[0]||(long)origin[1]+(long)(tile.Height-1)*stride>=resolution[1])throw new InvalidDataException("Depth sample grid is outside its original image");
        }
        public void Validate(DepthTile tile)
        {
            ValidateTile(tile,source_resolution,sample_origin,sample_stride);
            if(tile.Format!=2||tile.Meter!=source_meter)throw new InvalidDataException("Scalar panel meter or representation disagrees with DPTH");
        }
    }
}
