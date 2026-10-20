#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed class DepthProjection
    {
        public float[] intrinsics=Array.Empty<float>();
        public float[] root_from_rdf=Array.Empty<float>();
        public float[] bounds_min=Array.Empty<float>();
        public float[] bounds_max=Array.Empty<float>();
        public float[] depth_range=Array.Empty<float>();
        public float point_fill_ratio;
        public float point_radius_scale=1;
        public int colormap;
        public int sample_stride=1;
        public int[] sample_origin=new int[]{0,0};
        public int[] source_resolution=Array.Empty<int>();
        public static DepthProjection Read(JObject parameters)
        {
            try {
                var value=parameters.ToObject<DepthProjection>()??throw new InvalidDataException("Missing depth projection");
                bool Vector(string field,float[]? v,int length)=>DepthPanelParameters.Numbers(parameters[field],length)&&v!=null&&v.Length==length&&v.All(f=>!float.IsNaN(f)&&!float.IsInfinity(f));
                if(!Vector("intrinsics",value.intrinsics,4)||!Vector("root_from_rdf",value.root_from_rdf,12)||!Vector("bounds_min",value.bounds_min,3)||!Vector("bounds_max",value.bounds_max,3)||!Vector("depth_range",value.depth_range,2)||
                    value.intrinsics[0]<=0||value.intrinsics[1]<=0||!DepthPanelParameters.Numbers(parameters["point_fill_ratio"],1)||
                    (float.IsNaN(value.point_fill_ratio)||float.IsInfinity(value.point_fill_ratio)||value.point_fill_ratio<0)||
                    (parameters["point_radius_scale"]!=null&&(!DepthPanelParameters.Numbers(parameters["point_radius_scale"],1)||float.IsNaN(value.point_radius_scale)||float.IsInfinity(value.point_radius_scale)||value.point_radius_scale<0))||!DepthPanelParameters.Integer(parameters["colormap"])||value.colormap<1||value.colormap>12||
                    Enumerable.Range(0,3).Any(a=>value.bounds_min[a]>value.bounds_max[a]))throw new InvalidDataException("Invalid depth projection");
                if(value.source_resolution==null||value.sample_origin==null)throw new InvalidDataException("Invalid source coordinates");
                if(value.source_resolution.Length>0)DepthPanelParameters.ValidateCoordinates(value.source_resolution,value.sample_origin,value.sample_stride,parameters);
                return value;
            }catch(Exception error) when(error is Newtonsoft.Json.JsonException||error is OverflowException||error is FormatException||error is ArgumentException){throw new InvalidDataException("Invalid depth projection",error);}
        }
        public void Validate(DepthTile tile)
        {
            if((float)tile.Meter<=0||float.IsInfinity((float)tile.Meter))throw new InvalidDataException("Depth meter is outside finite GPU projection precision");
            if(tile.Format==2||tile.HasSourceIndices||source_resolution.Length>0)DepthPanelParameters.ValidateTile(tile,source_resolution,sample_origin,sample_stride);
        }
        public double[] SourcePixel(DepthTile tile,int pixel)
        {
            if(pixel<0||pixel>=tile.Pixels)throw new ArgumentOutOfRangeException(nameof(pixel));
            if(tile.Format==2||tile.HasSourceIndices)DepthPanelParameters.ValidateCoordinates(source_resolution,sample_origin,sample_stride);
            if(tile.HasSourceIndices) {var index=tile.SourceIndex(pixel);if(index>=(ulong)source_resolution[0]*(ulong)source_resolution[1])throw new InvalidDataException("Depth source index is outside its original image");return new[]{(double)(index%(uint)source_resolution[0]),(double)(index/(uint)source_resolution[0])};}
            return new[]{(double)(sample_origin.Length==2?sample_origin[0]:0)+(pixel%tile.Width)*Math.Max(1,sample_stride),(double)(sample_origin.Length==2?sample_origin[1]:0)+(pixel/tile.Width)*Math.Max(1,sample_stride)};
        }
        public float[] Backproject(DepthTile tile,int pixel)
        {
            var z=tile.Scalar(pixel)/tile.Meter;
            double x=pixel%tile.Width,y=pixel/tile.Width;
            if(tile.HasSourceIndices) {var source=SourcePixel(tile,pixel);x=(source[0]-sample_origin[0])/sample_stride;y=(source[1]-sample_origin[1])/sample_stride;}
            var p=new[]{(x-intrinsics[2])*z/intrinsics[0],(y-intrinsics[3])*z/intrinsics[1],z};
            return Enumerable.Range(0,3).Select(a=>(float)(root_from_rdf[a]*p[0]+root_from_rdf[3+a]*p[1]+root_from_rdf[6+a]*p[2]+root_from_rdf[9+a])).ToArray();
        }
    }
}
