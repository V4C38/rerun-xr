#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed class DepthProjection
    {
        public float[] intrinsics = Array.Empty<float>();
        public float[] root_from_rdf = Array.Empty<float>();
        public float[] bounds_min = Array.Empty<float>();
        public float[] bounds_max = Array.Empty<float>();
        public float[] depth_range = Array.Empty<float>();
        public float point_fill_ratio;
        public int colormap;
        public int sample_stride;
        public int[] sample_origin = Array.Empty<int>();
        public int[] source_resolution = Array.Empty<int>();
        public static DepthProjection Read(JObject parameters)
        {
            var value = parameters.ToObject<DepthProjection>() ?? throw new InvalidDataException("Missing depth projection");
            bool Vector(float[]? v, int n) => v != null && v.Length == n && v.All(f => !float.IsNaN(f) && !float.IsInfinity(f));
            if (!Vector(value.intrinsics,4) || !Vector(value.root_from_rdf,12) || !Vector(value.bounds_min,3) || !Vector(value.bounds_max,3) || !Vector(value.depth_range,2) ||
                value.intrinsics[0] <= 0 || value.intrinsics[1] <= 0 || value.depth_range[0] >= value.depth_range[1] ||
                !(value.point_fill_ratio > 0 && value.point_fill_ratio <= 10) || (value.colormap != 1 && value.colormap != 5) ||
                Enumerable.Range(0,3).Any(a => value.bounds_min[a] > value.bounds_max[a])) throw new InvalidDataException("Invalid depth projection");
            return value;
        }
        public float[] Backproject(DepthTile tile, int pixel)
        {
            var z = tile.Value(pixel) / tile.Meter;
            var p = new[] { (pixel % tile.Width - intrinsics[2]) * z / intrinsics[0], (pixel / tile.Width - intrinsics[3]) * z / intrinsics[1], z };
            return Enumerable.Range(0,3).Select(a => root_from_rdf[a] * p[0] + root_from_rdf[3+a] * p[1] + root_from_rdf[6+a] * p[2] + root_from_rdf[9+a]).ToArray();
        }
    }
}
