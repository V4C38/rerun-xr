#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    internal sealed class AssistantLocalRecordingData
    {
        readonly JObject source;readonly AssistantLocalRecording registration;
        internal AssistantLocalRecordingData(JObject source,AssistantLocalRecording registration)
        {
            this.source=source;this.registration=registration;
            if((string?)source["format"]!="rerun-xr-local-recording/1"||(string?)source["recording_id"]!=registration.RecordingId||(string?)source["semantic_revision"]!=registration.SemanticSha256||!JToken.DeepEquals(source["binding"],registration.Binding()))throw new InvalidDataException("Local knowledge source identity mismatch");
            foreach(var key in new[]{"catalog","coverage","inspect","measurements","region_geometry","trajectories"})if(source[key] is not JObject)throw new InvalidDataException("Invalid local knowledge object");
            foreach(var key in new[]{"aliases","search_text","knowledge","regions","streams"})if(source[key] is not JArray)throw new InvalidDataException("Invalid local knowledge index");
        }
        internal JObject Bind(JObject value)
        {
            var result=(JObject)value.DeepClone();result["binding"]=registration.Binding();result["semantic_revision"]=registration.SemanticSha256;return result;
        }
        static void Arguments(JObject args,params string[] allowed)
        {if(args.Properties().Any(property=>!allowed.Contains(property.Name,StringComparer.Ordinal)))throw new ArgumentException("Unknown local query argument");}
        internal JObject Query(string operation,JObject args,CancellationToken cancellation)
        {
            JObject value;
            switch(operation)
            {
                case "catalog":Arguments(args);value=(JObject)source["catalog"]!;break;
                case "overview":Arguments(args);value=Overview();break;
                case "coverage":Arguments(args);value=(JObject)source["coverage"]!;break;
                case "exploration_guide":Arguments(args);value=AssistantRecordingGuide.Build(source,registration.Resource);break;
                case "preparation_status":Arguments(args);value=new JObject{["status"]="available",["semantic_status"]=source["catalog"]!["semantic_status"]?.DeepClone()};break;
                case "search":Arguments(args,"query","limit");value=Search(Text(args,"query",1024),Count(args,"limit",8,32));break;
                case "inspect":Arguments(args,"ref");value=source["inspect"]![Text(args,"ref",256)] as JObject??throw new NotSupportedException("Unknown local semantic reference");break;
                case "measurement_streams":Arguments(args);value=new JObject{["ok"]=true,["streams"]=source["streams"]!.DeepClone()};break;
                case "query_measurements":Arguments(args,"stream_ref","start","end","limit","cursor");value=Measurements(args);break;
                case "anatomy_regions":Arguments(args);value=new JObject{["ok"]=true,["regions"]=source["regions"]!.DeepClone()};break;
                case "region_geometry":Arguments(args,"ref");value=source["region_geometry"]![Text(args,"ref",256)] as JObject??throw new NotSupportedException("No prepared inferred surface is available for this region");break;
                case "trajectory":Arguments(args,"entity_ref","start","end","maximum_gap_ticks");value=Trajectory(args);break;
                case "analyze":Arguments(args,"spec");value=AssistantLocalAnalysis.Execute(this,args["spec"] as JObject??throw new ArgumentException("Analysis specification required"),cancellation);break;
                default:throw new NotSupportedException("Unsupported local recording operation");
            }
            cancellation.ThrowIfCancellationRequested();return Bind(value);
        }
        // Built from the already verified immutable companion, not an authored answer.
        // This evidence is supplied before the first model request so an ordinary overview
        // does not need serial guide/catalog/inspect round trips.
        JObject Overview()
        {
            var result=new JObject{["format"]="rerun-xr-recording-overview/1",["ok"]=true,
                ["scope"]="Source metadata and semantic evidence, not proof that any entity is currently visible. Use current presentation receipts for visibility claims.",
                ["entities"]=new JArray(),["source_evidence"]=new JArray(),["background_evidence"]=new JArray(),
                ["coverage"]=source["catalog"]!["coverage"]?.DeepClone()};
            var entities=(JArray)result["entities"]!;var evidence=(JArray)result["source_evidence"]!;
            bool Fits(JArray target,JToken value){target.Add(value.DeepClone());if(Encoding.UTF8.GetByteCount(result.ToString(Formatting.None))<=23552)return true;target.RemoveAt(target.Count-1);return false;}
            var background=(JArray)result["background_evidence"]!;
            foreach(var row in ((JArray)source["knowledge"]!).OfType<JObject>().Where(row=>(string?)row["scope"]!="deterministic_motion_interval").Take(8))Fits(background,row);
            foreach(var row in ((JArray)source["catalog"]!["entities"]!).OfType<JObject>().Take(16))
            {
                string? reference=(string?)row["ref"];
                var item=(JObject)row.DeepClone();
                var inspection=reference==null?null:source["inspect"]![reference] as JObject;
                if(inspection?["aliases"] is JArray aliases)item["aliases"]=new JArray(aliases.Take(12).Select(value=>value.DeepClone()));
                if(!Fits(entities,item))break;
                // Entity object metadata contains provenance and interpretation limits;
                // omit potentially large relations, payloads and numerical histories.
                if(inspection?["object"] is JObject metadata)Fits(evidence,new JObject{["ref"]=reference,["object"]=metadata.DeepClone()});
            }
            return result;
        }
        internal static string Text(JObject args,string key,int maximum)
        {if(args[key]?.Type!=JTokenType.String)throw new ArgumentException("Missing query text: "+key);var value=(string)args[key]!;if(string.IsNullOrWhiteSpace(value)||Encoding.UTF8.GetByteCount(value)>maximum)throw new ArgumentException("Query text exceeds bound");return value;}
        static int Count(JObject args,string key,int fallback,int maximum)
        {if(args[key]==null||args[key]!.Type==JTokenType.Null)return fallback;if(args[key]!.Type!=JTokenType.Integer||(long)args[key]!<1||(long)args[key]!>maximum)throw new ArgumentException("Query count exceeds bound");return (int)args[key]!;}
        internal static long Tick(JToken? token,long? fallback=null)
        {
            if(token==null||token.Type==JTokenType.Null)return fallback??throw new ArgumentException("Exact source clock required");
            if(token.Type!=JTokenType.String||!Regex.IsMatch((string)token!,"^-?(0|[1-9][0-9]*)$")||!long.TryParse((string)token!,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var value))throw new ArgumentException("Invalid decimal source clock");return value;
        }
        static string Decimal(long value)=>value.ToString(CultureInfo.InvariantCulture);
        JObject Search(string query,int limit)
        {
            query=query.Trim();var catalog=(JArray)source["catalog"]!["entities"]!;var selected=new HashSet<string>(StringComparer.Ordinal);var matches=new JArray();
            void Add(string? reference){if(reference==null||selected.Contains(reference)||matches.Count>=limit)return;var row=catalog.OfType<JObject>().FirstOrDefault(item=>(string?)item["ref"]==reference);if(row!=null){matches.Add(row.DeepClone());selected.Add(reference);}}
            bool Contains(string? text,string word)=>text?.IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0;
            foreach(var row in ((JArray)source["aliases"]!).OfType<JObject>())if(Contains((string?)row["text"],query))Add((string?)row["ref"]);
            // The publisher uses FTS5 unicode61 word/phrase matching after alias substring matching.
            // A word such as camera must not also match the distinct token cameras.
            var terms=Regex.Matches(query,@"[\p{L}\p{N}_]+").Cast<Match>().Take(16).Select(match=>Regex.Matches(match.Value,@"[\p{L}\p{N}]+").Cast<Match>().Select(token=>token.Value).ToArray()).Where(term=>term.Length>0).ToArray();
            bool WordMatch(string? text){
                var words=Regex.Matches(text??"",@"[\p{L}\p{N}]+").Cast<Match>().Select(token=>token.Value).ToArray();
                foreach(var term in terms)for(int i=0;i+term.Length<=words.Length;i++)if(term.Select((token,j)=>string.Equals(token,words[i+j],StringComparison.OrdinalIgnoreCase)).All(equal=>equal))return true;
                return false;
            }
            if(matches.Count<limit)foreach(var row in ((JArray)source["search_text"]!).OfType<JObject>())if(WordMatch((string?)row["text"]))Add((string?)row["ref"]);
            var knowledge=new JArray(((JArray)source["knowledge"]!).OfType<JObject>().Where(row=>new[]{"concept","english","chinese"}.Any(key=>Contains((string?)row[key],query))).Take(limit).Select(row=>row.DeepClone()));
            var regions=new JArray(((JArray)source["regions"]!).OfType<JObject>().Where(row=>Contains((string?)row["label"]+" "+(string?)row["chinese"],query)).Take(limit).Select(row=>row.DeepClone()));
            return new JObject{["ok"]=true,["matches"]=matches,["knowledge"]=knowledge,["inferred_regions"]=regions,["coverage"]=source["coverage"]!["capabilities"]!.DeepClone()};
        }
        internal JObject Measurements(JObject args)
        {
            string reference=Text(args,"stream_ref",256);var stream=source["measurements"]![reference] as JObject??throw new NotSupportedException("Unknown original measurement stream");
            var meta=(JObject)stream["metadata"]!;var timeline=((JArray)source["catalog"]!["timelines"]!).OfType<JObject>().First(item=>(string?)item["name"]==(string?)meta["timeline"]);
            long low=Tick(timeline["range"]![0]),high=Tick(timeline["range"]![1]),start=Tick(args["start"],low),end=Tick(args["end"],high);if(start<low||end>high||start>end)throw new NotSupportedException("Requested measurements escape prepared source coverage");
            int limit=Count(args,"limit",256,1024);long last=long.MinValue;string lastId="";
            if(args["cursor"]!=null&&args["cursor"]!.Type!=JTokenType.Null)
            {
                var token=args["cursor"];var cursor=token is JObject obj?obj:token!.Type==JTokenType.String?AssistantServiceClient.ParseObject(token.Value<string>()!,256):throw new ArgumentException("Invalid source row cursor");
                Arguments(cursor,"stream_ref","time","row_id");if((string?)cursor["stream_ref"]!=reference)throw new ArgumentException("Cursor belongs to another stream");last=Tick(cursor["time"]);lastId=Text(cursor,"row_id",32);if(!Regex.IsMatch(lastId,"^[0-9a-f]{32}$"))throw new ArgumentException("Invalid original row id");
            }
            var rows=new JArray();JToken? continuation=null;int bytes=0;
            foreach(var row in ((JArray)stream["rows"]!).OfType<JObject>())
            {
                long time=Tick(row["time"],long.MinValue);string rowId=(string)row["row_id"]!;
                if((time!=long.MinValue&&(time<start||time>end))||time<last||(time==last&&StringComparer.Ordinal.Compare(rowId,lastId)<=0))continue;
                int size=Encoding.UTF8.GetByteCount(row.ToString(Formatting.None));if(size>512*1024)throw new NotSupportedException("Original component row exceeds query bound");
                if(rows.Count==limit||bytes+size>512*1024){var prior=rows.Last!;continuation=new JObject{["stream_ref"]=reference,["time"]=prior["time"]?.Type==JTokenType.Null?Decimal(long.MinValue):(string?)prior["time"],["row_id"]=(string?)prior["row_id"]}.ToString(Formatting.None);break;}
                bytes+=size;rows.Add(row.DeepClone());
            }
            return new JObject{["ok"]=true,["stream_ref"]=reference,["timeline"]=meta["timeline"]!.DeepClone(),["time_type"]=meta["time_type"]!.DeepClone(),["encoding"]=meta["encoding"]!.DeepClone(),["component"]=meta["component"]!.DeepClone(),["rows"]=rows,["next_cursor"]=continuation,["semantics"]="Original component observations; no interpolation or implicit latest-at join"};
        }
        JObject Trajectory(JObject args)
        {
            var original=source["trajectories"]![Text(args,"entity_ref",256)] as JObject??throw new NotSupportedException("No original frame-resolved trajectory was prepared for this entity");
            long low=Tick(original["range"]![0]),high=Tick(original["range"]![1]),start=Tick(args["start"],low),end=Tick(args["end"],high);
            if(start<low||end>high||start>end)throw new ArgumentException("Trajectory interval escapes prepared source coverage");
            long gap=Tick(original["maximum_gap_ticks"]);if(args["maximum_gap_ticks"]!=null&&args["maximum_gap_ticks"]!.Type!=JTokenType.Null)gap=Math.Min(gap,Tick(args["maximum_gap_ticks"]));if(gap<1)throw new ArgumentException("Positive source gap required");
            long? previous=null;var vertices=new JArray();
            foreach(var sourceRow in ((JArray)original["vertices"]!).OfType<JObject>())
            {long time=Tick(sourceRow["time"]);if(time<start||time>end)continue;var row=(JObject)sourceRow.DeepClone();row["break_before"]=(bool)row["break_before"]!||previous==null||(decimal)time-previous.Value>gap;vertices.Add(row);previous=time;}
            var result=(JObject)original.DeepClone();result["vertices"]=vertices;result["range"]=new JArray(Decimal(start),Decimal(end));result["maximum_gap_ticks"]=Decimal(gap);return result;
        }
    }
}
