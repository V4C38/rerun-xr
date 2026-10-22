#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>The delivered pinhole uses right/down/forward camera coordinates.</summary>
    public sealed class CameraProjection
    {
        public float[] Intrinsics { get; }
        public float[] Resolution { get; }
        public float[] RootFromRdf { get; }
        CameraProjection(float[] k,float[] size,float[] pose){Intrinsics=k;Resolution=size;RootFromRdf=pose;}
        static float[] Numbers(JToken? token,int count)
        {
            if(token is not JArray array||array.Count!=count)throw new InvalidDataException("Camera calibration has an invalid array");
            return array.Select(value=>{
                if(value.Type!=JTokenType.Integer&&value.Type!=JTokenType.Float)throw new InvalidDataException("Camera calibration must be numeric");
                var number=value.Value<double>();
                if(double.IsNaN(number)||double.IsInfinity(number)||Math.Abs(number)>1e12)throw new InvalidDataException("Camera calibration is not finite or exceeds its bound");
                return (float)number;
            }).ToArray();
        }
        public static CameraProjection Read(JToken? value)
        {
            if(value is not JObject)throw new InvalidDataException("Camera calibration is missing");
            var k=Numbers(value["intrinsics"],4);var size=Numbers(value?["resolution"],2);var pose=Numbers(value?["root_from_rdf"],12);
            if(k[0]<=0||k[1]<=0||size[0]<1||size[1]<1||size[0]>65536||size[1]>65536)throw new InvalidDataException("Camera focal lengths and resolution must be positive and bounded");
            // Test normalized columns, so valid small or large source units do not become singular.
            var columns=new double[9];
            for(var c=0;c<3;c++){
                var length=Math.Sqrt((double)pose[c*3]*pose[c*3]+(double)pose[c*3+1]*pose[c*3+1]+(double)pose[c*3+2]*pose[c*3+2]);
                if(length<1e-12)throw new InvalidDataException("Camera pose is singular");
                for(var r=0;r<3;r++)columns[c*3+r]=pose[c*3+r]/length;
            }
            var p=columns;var det=p[0]*(p[4]*p[8]-p[7]*p[5])-p[3]*(p[1]*p[8]-p[7]*p[2])+p[6]*(p[1]*p[5]-p[4]*p[2]);
            if(Math.Abs(det)<1e-6)throw new InvalidDataException("Camera pose is singular or ill-conditioned");
            return new CameraProjection(k,size,pose);
        }
    }
}
