#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>Verified original recording-root poses, preserving source frame binding and discontinuities.</summary>
    public sealed class AssistantPathProjection
    {
        public IReadOnlyList<AssistantVector3> Points {get;}
        public IReadOnlyList<bool> Breaks {get;}
        public uint SourceViewId {get;}
        public string ViewOrigin {get;}
        public string RootFrame {get;}
        public IReadOnlyList<double> ViewFromRoot {get;}
        AssistantPathProjection(AssistantVector3[] points,bool[] breaks,uint view,string origin,string root,double[] matrix)
        {Points=Array.AsReadOnly(points);Breaks=Array.AsReadOnly(breaks);SourceViewId=view;ViewOrigin=origin;RootFrame=root;ViewFromRoot=Array.AsReadOnly(matrix);}
        public bool MatchesView(uint view,string origin,IReadOnlyList<double> matrix)
            =>view==SourceViewId&&origin==ViewOrigin&&matrix!=null&&matrix.Count==12&&Enumerable.Range(0,12).All(i=>AssistantValidation.Finite(matrix[i])&&Math.Abs(matrix[i]-ViewFromRoot[i])<=1e-8*Math.Max(1,Math.Abs(ViewFromRoot[i])));
        public static AssistantPathProjection Create(JObject data,AssistantRecordingFacts recording)
        {
            AssistantServiceClient.ValidateBinding(data,recording);
            if((string?)data["coordinate_space"]!="recording_root"||data["source_view_id"]?.Type!=JTokenType.Integer||!uint.TryParse(data["source_view_id"]!.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out uint view)||data["view_from_root"] is not JArray matrix||matrix.Count!=12||data["vertices"] is not JArray vertices||vertices.Count<2||vertices.Count>10000)throw new NotSupportedException("No verified bounded recording-root trajectory");
            string origin=AssistantValidation.Text((string?)data["view_origin"]??"",4096,"view_origin"),root=AssistantValidation.Text((string?)data["root_frame"]??"",4096,"root_frame");
            if(!origin.StartsWith("/",StringComparison.Ordinal))throw new InvalidDataException("Invalid path view origin");
            double[] affine=matrix.Select(Scalar).ToArray();var points=new AssistantVector3[vertices.Count];var breaks=new bool[vertices.Count];long? previous=null;int segments=0;
            for(int i=0;i<vertices.Count;i++)
            {
                var value=vertices[i];string? exact=(string?)value["time"];
                if(value["time"]?.Type!=JTokenType.String||!long.TryParse(exact,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long time)||time.ToString(CultureInfo.InvariantCulture)!=exact||previous.HasValue&&time<=previous.Value||value["position"] is not JArray position||position.Count!=3||value["break_before"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid original pose sample");
                previous=time;points[i]=new AssistantVector3(Scalar(position[0]),Scalar(position[1]),Scalar(position[2]));breaks[i]=(bool)value["break_before"]!;
                if(i==0&&!breaks[i])throw new InvalidDataException("Path must begin a segment");
                if(i>0&&!breaks[i]&&(points[i].X!=points[i-1].X||points[i].Y!=points[i-1].Y||points[i].Z!=points[i-1].Z))segments++;
            }
            if(segments==0)throw new NotSupportedException("Static or wholly discontinuous poses do not establish a path");
            return new AssistantPathProjection(points,breaks,view,origin,root,affine);
        }
        static double Scalar(JToken value)
        {
            if(value.Type!=JTokenType.Float&&value.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid path coordinate");
            double number=(double)value;if(!AssistantValidation.Finite(number)||Math.Abs(number)>float.MaxValue)throw new InvalidDataException("Invalid path coordinate");return number;
        }
    }
}
