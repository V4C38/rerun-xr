#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public readonly struct AssistantPlotPoint
    {
        public double X { get; }
        public double Y { get; }
        public bool BreakBefore { get; }
        internal AssistantPlotPoint(double x,double y,bool breakBefore){X=x;Y=y;BreakBefore=breakBefore;}
    }
    /// <summary>Projects trusted, source-bound observations into display coordinates. Original absolute i64 clocks
    /// are subtracted exactly before floating conversion. An unresolved scalar-axis trace is never a world path.</summary>
    public sealed class AssistantPlotProjection
    {
        public IReadOnlyList<AssistantPlotPoint> Points { get; }
        public string XLabel { get; }
        public string YLabel { get; }
        public long? TimeOrigin { get; }
        internal AssistantPlotProjection(List<AssistantPlotPoint> points,string x,string y,long? origin)
        {Points=points.AsReadOnly();XLabel=x;YLabel=y;TimeOrigin=origin;}
        public static AssistantPlotProjection Create(JObject data,AssistantRecordingFacts recording)
        {
            if(data==null||recording==null||recording.SourceSha256==null||recording.PlaybackSha256==null)throw new ArgumentException("Bound recording observations required");
            AssistantServiceClient.ValidateBinding(data,recording);var points=new List<AssistantPlotPoint>();
            if(data["vertices"] is JArray vertices)
            {
                if(vertices.Count<1||vertices.Count>10000)throw new NotSupportedException("Trajectory plot exceeds display bounds");
                foreach(var row in vertices)
                {
                    if(row["xy"] is not JArray xy||xy.Count!=2||!Scalar(xy[0],out var x)||!Scalar(xy[1],out var y))throw new NotSupportedException("Invalid source-axis trajectory");
                    points.Add(new AssistantPlotPoint(x,y,(bool?)row["break_before"]??true));
                }
                return new AssistantPlotProjection(points,"Source X (units unresolved)","Source Y (units unresolved)",null);
            }
            if(data["rows"] is not JArray rows||rows.Count>10000)throw new NotSupportedException("No bounded original scalar samples");
            long? origin=null;
            foreach(var row in rows)
            {
                if(row["values"] is not JArray values||values.Count!=1||!Scalar(values[0],out var y)||row["time"]?.Type!=JTokenType.String||!long.TryParse((string?)row["time"],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long time))continue;
                if(!origin.HasValue)origin=time;
                double x=(double)((decimal)time-origin.Value);
                // No continuity policy is supplied by a raw measurement page: show observations as points.
                points.Add(new AssistantPlotPoint(x,y,true));
            }
            if(points.Count==0)throw new NotSupportedException("No finite original scalar observations with a source clock");
            return new AssistantPlotProjection(points,"Source clock ticks from "+origin!.Value.ToString(CultureInfo.InvariantCulture)+" ("+((string?)data["time_type"]??"original clock")+")","Original scalar value (units unresolved)",origin);
        }
        static bool Scalar(JToken token,out double number)
        {
            number=0;if(token.Type!=JTokenType.Float&&token.Type!=JTokenType.Integer)return false;
            number=(double)token;return AssistantValidation.Finite(number)&&Math.Abs(number)<=float.MaxValue;
        }
    }
}
