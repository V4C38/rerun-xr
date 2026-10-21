#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Source-local geometry under current W and a shared, optional local-pose resource.</summary>
    public sealed class PoseDrawParameters
    {
        public static readonly double[] Identity={1,0,0,0,1,0,0,0,1,0,0,0};
        public double[] RootFromGeometry {get;}
        public ulong? PoseBlobId {get;}
        public int PoseCount {get;}
        public string? RateClass {get;}
        public int DrawCount => Math.Max(1,PoseCount);
        PoseDrawParameters(double[] root,ulong? id,int count,string? rateClass){RootFromGeometry=root;PoseBlobId=id;PoseCount=count;RateClass=rateClass;}
        public static PoseDrawParameters Read(JObject parameters,IEnumerable<ulong> resources)
        {
            var root=parameters.Property("root_from_geometry")!=null?Numbers(parameters["root_from_geometry"],12):(double[])Identity.Clone();
            ulong? id=null;var count=0;
            if(parameters.Property("pose_blob_id")!=null){
                id=StrictJson.Unsigned64(parameters["pose_blob_id"]);
                if(!resources.Contains(id.Value))throw new InvalidDataException("Pose references undeclared resource");
                count=Count(parameters["pose_count"]);
            }else if(parameters.Property("pose_count")!=null&&Count(parameters["pose_count"])!=0)throw new InvalidDataException("Pose count has no resource");
            return new PoseDrawParameters(root,id,count,ReadRateClass(parameters["rate_class"]));
        }
        public void Validate(PoseWire wire)
        {
            if(!PoseBlobId.HasValue||wire.Header.BlobId!=PoseBlobId.Value||wire.Count!=PoseCount)throw new InvalidDataException("Pose resource does not match declared count/identity");
        }
        internal static int Count(JToken? value)
        {
            var n=StrictJson.Unsigned64(value);if(n>PoseWire.MaximumCount)throw new InvalidDataException("Pose count exceeds admission");return(int)n;
        }
        internal static string? ReadRateClass(JToken? token)
        {
            if(token==null)return null;
            if(token.Type!=JTokenType.String)throw new InvalidDataException("Rate class must be a string");
            var name=token.Value<string>();
            if(name!="points"&&name!="meshes"&&name!="transforms"&&name!="images"&&name!="depth"&&name!="video_transcoded")throw new InvalidDataException("Unknown source rate class");
            return name;
        }
        internal static double[] Numbers(JToken? value,int count)
        {
            if(value is not JArray array||array.Count!=count)throw new InvalidDataException("Invalid source affine dimensions");
            var result=new double[count];
            for(var i=0;i<count;i++){
                if(array[i].Type!=JTokenType.Integer&&array[i].Type!=JTokenType.Float)throw new InvalidDataException("Source affine must be numeric");
                double number;try{number=array[i].Value<double>();}catch(Exception error)when(error is OverflowException||error is FormatException||error is InvalidCastException){throw new InvalidDataException("Invalid source affine",error);}
                if(double.IsNaN(number)||double.IsInfinity(number)||Math.Abs(number)>float.MaxValue)throw new InvalidDataException("Source affine exceeds render precision");result[i]=number;
            }return result;
        }
        public static void Compose(double[] left,double[] right,double[] destination)
        {
            if(left.Length!=12||right.Length!=12||destination.Length!=12||ReferenceEquals(destination,left)||ReferenceEquals(destination,right))throw new ArgumentException("Compose needs three distinct affines");
            for(var col=0;col<4;col++)for(var row=0;row<3;row++){
                var value=left[row]*right[col*3]+left[3+row]*right[col*3+1]+left[6+row]*right[col*3+2]+(col==3?left[9+row]:0);
                if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new InvalidDataException("Composed affine exceeds render precision");
                destination[col*3+row]=value;
            }
        }
    }
}
