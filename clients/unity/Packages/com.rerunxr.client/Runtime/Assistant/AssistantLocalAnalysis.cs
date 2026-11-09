#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>Closed portable analyses over original scalar rows, with explicit clock/gap semantics.</summary>
    internal static class AssistantLocalAnalysis
    {
        sealed class Observation
        {
            internal readonly JObject Source;internal readonly double Value;internal readonly long? Time;
            internal Observation(JObject source){Source=source;Time=source["time"]?.Type==JTokenType.Null?null:AssistantLocalRecordingData.Tick(source["time"]);var value=source["values"]![0]!;Value=value.Type==JTokenType.Float||value.Type==JTokenType.Integer?(double)value:double.NaN;}
        }
        sealed class Samples
        {
            internal readonly JObject Metadata;internal readonly List<Observation> Rows;
            internal Samples(JObject metadata,List<Observation> rows){Metadata=metadata;Rows=rows;}
        }
        static Samples Read(AssistantLocalRecordingData data,string reference,JObject spec,CancellationToken cancellation)
        {
            var rows=new List<Observation>();JToken? cursor=null;JObject? page=null;
            do
            {
                cancellation.ThrowIfCancellationRequested();var args=new JObject{["stream_ref"]=reference,["limit"]=1024};
                if(spec["start"]!=null)args["start"]=spec["start"]!.DeepClone();if(spec["end"]!=null)args["end"]=spec["end"]!.DeepClone();if(cursor!=null)args["cursor"]=cursor;
                page=data.Measurements(args);if((string?)page["encoding"]!="f32"&&(string?)page["encoding"]!="f64")throw new NotSupportedException("Analysis requires original float scalar observations");
                foreach(var row in ((JArray)page["rows"]!).OfType<JObject>())
                {if(row["values"] is not JArray values||values.Count!=1)throw new NotSupportedException("Scalar analysis needs one original value per row; clears and multi-instance rows require an explicit reducer");rows.Add(new Observation(row));if(rows.Count>100000)throw new NotSupportedException("Analysis exceeds100000 observations; narrow the interval");}
                cursor=page["next_cursor"]?.Type==JTokenType.Null?null:page["next_cursor"];
            }while(cursor!=null);
            return new Samples(page!,rows);
        }
        static JObject Base(JObject spec,Samples samples)=>new JObject{["ok"]=true,["operation"]=(string?)spec["operation"],["timeline"]=samples.Metadata["timeline"]!.DeepClone(),["time_type"]=samples.Metadata["time_type"]!.DeepClone(),["evidence_refs"]=new JArray{spec["stream_ref"]!.DeepClone()},["source_rows"]=samples.Rows.Count,["nonfinite_rows"]=samples.Rows.Count(row=>!AssistantValidation.Finite(row.Value)),["method"]="Original scalar component rows; no interpolation or resampling"};
        static void ExactArguments(JObject spec,params string[] fields)
        {if(spec.Properties().Any(property=>property.Name!="operation"&&!fields.Contains(property.Name,StringComparer.Ordinal)))throw new ArgumentException("Unknown trusted analysis argument");}
        static string Decimal(long value)=>value.ToString(CultureInfo.InvariantCulture);
        internal static JObject Execute(AssistantLocalRecordingData data,JObject spec,CancellationToken cancellation)
        {
            string operation=AssistantLocalRecordingData.Text(spec,"operation",64);JObject result;
            if(operation=="trajectory_xy")
            {
                ExactArguments(spec,"x_stream_ref","y_stream_ref","start","end","maximum_gap_ticks");result=Trajectory(data,spec,cancellation);
            }
            else if(operation=="scalar_statistics"||operation=="threshold_intervals")
            {
                if(operation=="scalar_statistics")ExactArguments(spec,"stream_ref","start","end");else ExactArguments(spec,"stream_ref","start","end","comparison","threshold","minimum_duration_ticks","maximum_gap_ticks");
                var samples=Read(data,AssistantLocalRecordingData.Text(spec,"stream_ref",256),spec,cancellation);result=Base(spec,samples);
                if(operation=="scalar_statistics")
                {
                    var finite=samples.Rows.Where(row=>AssistantValidation.Finite(row.Value)).ToArray();double total=0,compensation=0;
                    foreach(var row in finite){double term=row.Value/finite.Length-compensation,updated=total+term;compensation=(updated-total)-term;total=updated;}
                    result["count"]=finite.Length;result["minimum"]=finite.Length==0?JValue.CreateNull():new JValue(finite.Min(row=>row.Value));result["maximum"]=finite.Length==0?JValue.CreateNull():new JValue(finite.Max(row=>row.Value));result["mean"]=finite.Length==0?JValue.CreateNull():new JValue(total);
                    result["first_time"]=finite.Length==0||finite[0].Time==null?JValue.CreateNull():new JValue(Decimal(finite[0].Time!.Value));result["last_time"]=finite.Length==0||finite[finite.Length-1].Time==null?JValue.CreateNull():new JValue(Decimal(finite[finite.Length-1].Time!.Value));result["nonfinite_policy"]="Excluded and counted; source payload bits remain inspectable";
                }
                else Threshold(result,samples,spec);
            }
            else throw new NotSupportedException("Unsupported trusted local analysis");
            result["operator"]=new JObject{["name"]=operation,["revision"]="1",["registry_revision"]="portable-analysis/1"};return result;
        }
        static void Threshold(JObject result,Samples samples,JObject spec)
        {
            var token=spec["threshold"];if(token==null||(token.Type!=JTokenType.Float&&token.Type!=JTokenType.Integer)||!AssistantValidation.Finite((double)token))throw new ArgumentException("Finite threshold required");double threshold=(double)token;
            string comparison=AssistantLocalRecordingData.Text(spec,"comparison",2);if(!new[]{"lt","le","gt","ge"}.Contains(comparison))throw new ArgumentException("Unknown threshold comparison");
            long duration=AssistantLocalRecordingData.Tick(spec["minimum_duration_ticks"],0),gap=AssistantLocalRecordingData.Tick(spec["maximum_gap_ticks"]);if(duration<0||gap<1)throw new ArgumentException("Invalid source duration or gap");
            var intervals=new JArray();var run=new List<Observation>();
            void Finish(){if(run.Count>0&&(decimal)run[run.Count-1].Time!.Value-run[0].Time!.Value>=duration)intervals.Add(new JObject{["start"]=Decimal(run[0].Time!.Value),["end"]=Decimal(run[run.Count-1].Time!.Value),["first_row_id"]=run[0].Source["row_id"]!.DeepClone(),["last_row_id"]=run[run.Count-1].Source["row_id"]!.DeepClone(),["matching_samples"]=run.Count});run.Clear();}
            foreach(var row in samples.Rows)
            {
                if(row.Time==null)throw new NotSupportedException("Static observations do not define event duration");if(run.Count>0&&(decimal)row.Time.Value-run[run.Count-1].Time!.Value>gap)Finish();
                bool match=AssistantValidation.Finite(row.Value)&&(comparison=="lt"?row.Value<threshold:comparison=="le"?row.Value<=threshold:comparison=="gt"?row.Value>threshold:row.Value>=threshold);
                if(match)run.Add(row);else Finish();
            }
            Finish();result["comparison"]=comparison;result["threshold"]=threshold;result["intervals"]=intervals;result["meaning"]="Matching sampled observations only; not proof of a cause or continuous state between samples";
        }
        static JObject Trajectory(AssistantLocalRecordingData data,JObject spec,CancellationToken cancellation)
        {
            string xref=AssistantLocalRecordingData.Text(spec,"x_stream_ref",256),yref=AssistantLocalRecordingData.Text(spec,"y_stream_ref",256);var x=Read(data,xref,spec,cancellation);var y=Read(data,yref,spec,cancellation);
            if((string?)x.Metadata["timeline"]!=(string?)y.Metadata["timeline"]||x.Rows.Concat(y.Rows).Any(row=>row.Time==null))throw new NotSupportedException("Trajectory axes need the same nonstatic original clock");
            long gap=AssistantLocalRecordingData.Tick(spec["maximum_gap_ticks"]);if(gap<1)throw new ArgumentException("Positive source gap required");
            var xx=x.Rows.GroupBy(row=>row.Time!.Value).ToDictionary(group=>group.Key,group=>group.Last());var yy=y.Rows.GroupBy(row=>row.Time!.Value).ToDictionary(group=>group.Key,group=>group.Last());var vertices=new JArray();long? previous=null;
            foreach(long time in xx.Keys.Intersect(yy.Keys).OrderBy(value=>value))
            {
                if(!AssistantValidation.Finite(xx[time].Value)||!AssistantValidation.Finite(yy[time].Value)){previous=null;continue;}if(vertices.Count>=10000)throw new NotSupportedException("Trajectory exceeds10000 vertices");
                vertices.Add(new JObject{["time"]=Decimal(time),["xy"]=new JArray(xx[time].Value,yy[time].Value),["source_row_ids"]=new JArray{xx[time].Source["row_id"]!.DeepClone(),yy[time].Source["row_id"]!.DeepClone()},["break_before"]=previous==null||(decimal)time-previous.Value>gap});previous=time;
            }
            return new JObject{["ok"]=true,["operation"]="trajectory_xy",["timeline"]=x.Metadata["timeline"]!.DeepClone(),["time_type"]=x.Metadata["time_type"]!.DeepClone(),["coordinate_space"]="source_scalar_axes",["world_frame_available"]=false,["units"]="unresolved",["vertices"]=vertices,["evidence_refs"]=new JArray(xref,yref),["unpaired_x_samples"]=xx.Keys.Except(yy.Keys).Count(),["unpaired_y_samples"]=yy.Keys.Except(xx.Keys).Count(),["method"]="Exact-time join; greatest original RowID per axis; no interpolation; breaks at explicit maximum gaps"};
        }
    }
}
