#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class AssistantToolContext
    {
        readonly AssistantCoordinator coordinator;readonly bool requiresActiveTurn;
        public AssistantStamp Stamp { get; private set; }
        public AssistantSnapshot Snapshot=>coordinator.State;
        public bool IsCurrent=>coordinator.IsCurrent(Stamp)&&(!requiresActiveTurn||coordinator.State.ModelPending&&coordinator.State.LastError==null);
        internal AssistantToolContext(AssistantCoordinator coordinator,AssistantStamp stamp){this.coordinator=coordinator;Stamp=stamp;requiresActiveTurn=coordinator.State.ModelPending;}
        public bool TryFocus(AssistantFocus focus)
        {
            if(!IsCurrent||!coordinator.TrySetFocus(Stamp,focus,out var updated))return false;Stamp=updated;return true;
        }
        public bool TryRegisterAction(string actionId)=>IsCurrent&&coordinator.TryRegisterAction(Stamp,actionId);
        public bool TryReceipt(string actionId,PresentationStatus status,string? reason=null,JObject? evidence=null)=>IsCurrent&&coordinator.TryReceipt(new PresentationReceipt(actionId,Stamp,status,reason,evidence));
    }

    public sealed class AssistantToolResult
    {
        readonly JToken content;
        public bool Succeeded { get; }
        public bool Superseded { get; }
        public AssistantStamp Stamp { get; }
        public JToken Content=>content.DeepClone();
        internal AssistantToolResult(AssistantStamp stamp,JToken content,bool success,bool superseded=false){Stamp=stamp;this.content=content.DeepClone();Succeeded=success;Superseded=superseded;}
        public JObject ToProviderItem(string callId)=>new JObject{["type"]="function_call_output",["call_id"]=AssistantValidation.Text(callId,256,nameof(callId)),["output"]=content.ToString(Formatting.None)};
    }

    /// <summary>Closed, bounded function catalog. Source/intent/turn/focus fencing is application-owned.</summary>
    public sealed class AssistantToolCatalog
    {
        sealed class Tool
        {
            internal JObject Definition=null!,Schema=null!;
            internal Func<AssistantToolContext,JObject,CancellationToken,Task<JToken>> Handler=null!;
        }
        readonly Dictionary<string,Tool> tools=new Dictionary<string,Tool>(StringComparer.Ordinal);
        static readonly string[] Reserved={"context","source_generation","intent_revision","turn_id","focus_revision"};
        public const int MaximumTools=64;
        public int Count=>tools.Count;
        /// <summary>Trusted application hook for registering immutable query artifacts before exposing opaque handles.</summary>
        public Func<AssistantToolContext,string,JObject,JToken,JToken>? ResultDecorator { get; set; }
        public JArray Definitions=>new JArray(tools.Values.Select(tool=>tool.Definition.DeepClone()));
        public void Register(string name,string description,JObject parameters,Func<AssistantToolContext,JObject,CancellationToken,Task<JToken>> handler)
        {
            if(name==null||!name.StartsWith("xr_",StringComparison.Ordinal)||name.Length>64||name.Any(c=>!(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='_')))throw new ArgumentException("Assistant tools must use xr_ names");
            AssistantValidation.Text(description,4096,nameof(description));if(parameters==null||handler==null)throw new ArgumentNullException(nameof(parameters));
            if(tools.Count>=MaximumTools||tools.ContainsKey(name))throw new ArgumentException("Duplicate or excessive assistant tools");
            var owned=(JObject)parameters.DeepClone();ValidateSchema(owned,0);
            if((string?)owned["type"]!="object"||Reserved.Any(key=>(owned["properties"] as JObject)?.Property(key)!=null))throw new ArgumentException("Tool arguments cannot supply application context");
            var definition=new JObject{["type"]="function",["name"]=name,["description"]=description,["parameters"]=owned.DeepClone(),["strict"]=true};
            tools.Add(name,new Tool{Definition=definition,Schema=owned,Handler=handler});
        }
        public async Task<AssistantToolResult> ExecuteAsync(AssistantCoordinator coordinator,AssistantStamp expected,string name,JObject arguments,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(!coordinator.IsCurrent(expected))return Stale(expected);
            if(!tools.TryGetValue(name,out var tool))return Error(expected,"unknown_tool");
            if(coordinator.Phase==AssistantPhase.Listening)return Error(expected,"microphone_active");
            if(arguments==null||Encoding.UTF8.GetByteCount(arguments.ToString(Formatting.None))>32768)return Error(expected,"arguments_exceed_limit");
            var owned=(JObject)arguments.DeepClone();
            try{ValidateValue(owned,tool.Schema,0);}catch(ArgumentException){return Error(expected,"invalid_arguments");}
            var context=new AssistantToolContext(coordinator,expected);
            try
            {
                var content=await tool.Handler(context,owned,cancellation);
                cancellation.ThrowIfCancellationRequested();
                if(!context.IsCurrent)return Stale(context.Stamp);
                if(ResultDecorator!=null)content=ResultDecorator(context,name,owned,content);
                if(!context.IsCurrent)return Stale(context.Stamp);
                if(content==null||Encoding.UTF8.GetByteCount(content.ToString(Formatting.None))>262144)return Error(context.Stamp,"result_exceeds_limit");
                return new AssistantToolResult(context.Stamp,content,true);
            }
            catch(OperationCanceledException){throw;}
            catch(NotSupportedException){return context.IsCurrent?Error(context.Stamp,"unsupported"):Stale(context.Stamp);}
            catch(ArgumentException){return context.IsCurrent?Error(context.Stamp,"invalid_arguments"):Stale(context.Stamp);}
            catch(Exception){return context.IsCurrent?Error(context.Stamp,"tool_failed"):Stale(context.Stamp);}
        }
        static AssistantToolResult Error(AssistantStamp stamp,string code)=>new AssistantToolResult(stamp,new JObject{["error"]=code},false);
        static AssistantToolResult Stale(AssistantStamp stamp)=>new AssistantToolResult(stamp,new JObject{["error"]="superseded"},false,true);
        static void ValidateSchema(JObject schema,int depth)
        {
            if(depth>8)throw new ArgumentException("Tool schema too deep");
            if(schema["anyOf"] is JArray choices)
            {
                if(choices.Count<1||choices.Count>4||choices.Any(c=>c is not JObject))throw new ArgumentException("Invalid anyOf schema");
                foreach(var choice in choices.OfType<JObject>())ValidateSchema(choice,depth+1);return;
            }
            var type=(string?)schema["type"];
            if(type=="object")
            {
                if(schema["properties"] is not JObject properties||properties.Count>32||(bool?)schema["additionalProperties"]!=false||schema["required"] is not JArray required||required.Any(t=>t.Type!=JTokenType.String)||required.Count!=properties.Count||required.Values<string>().Distinct(StringComparer.Ordinal).Count()!=properties.Count||required.Values<string>().Any(v=>properties.Property(v!)==null))throw new ArgumentException("Object tool schemas must be closed and require every property; use nullable values for optional arguments");
                foreach(var property in properties.Properties()){if(property.Value is not JObject child)throw new ArgumentException("Invalid schema property");ValidateSchema(child,depth+1);}
            }
            else if(type=="array"){if(schema["items"] is not JObject child)throw new ArgumentException("Array schema requires items");ValidateSchema(child,depth+1);}
            else if(type!="string"&&type!="integer"&&type!="number"&&type!="boolean"&&type!="null")throw new ArgumentException("Unsupported tool schema type");
        }
        static void ValidateValue(JToken value,JObject schema,int depth)
        {
            if(depth>16)throw new ArgumentException("Tool value too deep");
            if(schema["anyOf"] is JArray choices)
            {
                foreach(var choice in choices.OfType<JObject>())try{ValidateValue(value,choice,depth+1);return;}catch(ArgumentException){}
                throw new ArgumentException("No matching schema");
            }
            string? type=(string?)schema["type"];
            if(schema["enum"] is JArray options&&!options.Any(option=>JToken.DeepEquals(value,option)||Numeric(value)&&Numeric(option)&&value.Value<double>()==option.Value<double>()))throw new ArgumentException("Invalid enum value");
            switch(type)
            {
                case "null":if(value.Type!=JTokenType.Null)throw new ArgumentException("Expected null");break;
                case "boolean":if(value.Type!=JTokenType.Boolean)throw new ArgumentException("Expected boolean");break;
                case "string":if(value.Type!=JTokenType.String||value.Value<string>()!.Length>Math.Min(8192,(int?)schema["maxLength"]??8192))throw new ArgumentException("Expected bounded string");break;
                case "integer":case "number":
                    if(value.Type!=JTokenType.Integer&&(type!="number"||value.Type!=JTokenType.Float))throw new ArgumentException("Expected number");
                    double number=value.Value<double>();if(!AssistantValidation.Finite(number)||schema["minimum"]!=null&&number<(double)schema["minimum"]!||schema["maximum"]!=null&&number>(double)schema["maximum"]!)throw new ArgumentException("Number outside bounds");break;
                case "array":
                    if(value is not JArray array||array.Count<((int?)schema["minItems"]??0)||array.Count>Math.Min(512,(int?)schema["maxItems"]??512))throw new ArgumentException("Expected bounded array");
                    foreach(var item in array)ValidateValue(item,(JObject)schema["items"]!,depth+1);break;
                case "object":
                    if(value is not JObject obj)throw new ArgumentException("Expected object");var properties=(JObject)schema["properties"]!;
                    if(obj.Count!=properties.Count||obj.Properties().Any(p=>properties.Property(p.Name)==null))throw new ArgumentException("Unknown/missing argument");
                    foreach(var property in properties.Properties())ValidateValue(obj[property.Name]!, (JObject)property.Value,depth+1);break;
                default:throw new ArgumentException("Unsupported schema");
            }
        }
        static bool Numeric(JToken value)=>value.Type==JTokenType.Integer||value.Type==JTokenType.Float;
        public void RegisterQueryTool(string name,string description,string operation,JObject parameters,IAssistantQueryClient service,Func<string?> recordingId)
        {
            Register(name,description,parameters,async(context,args,cancellation)=>
            {
                var id=recordingId();if(operation!="recordings"&&string.IsNullOrWhiteSpace(id))throw new NotSupportedException("Recording is not registered");
                var supplied=new JObject(args.Properties().Where(p=>p.Value.Type!=JTokenType.Null).Select(p=>new JProperty(p.Name,p.Value.DeepClone())));
                var recording=context.Snapshot.Recording;var result=await service.QueryAsync(context.Stamp,id,operation,supplied,recording,cancellation);
                if(operation!="recordings"){if(recording==null)throw new NotSupportedException("No active recording identity");recording.ValidateResultBinding(result);}return result;
            });
        }
        public void RegisterDefaultQueries(IAssistantQueryClient service,Func<string?> recordingId)
        {
            RegisterQueryTool("xr_recordings","List explicitly registered recording identifiers.","recordings",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_catalog","Inspect the active recording's semantic objects, binding and available features.","catalog",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_recording_guide","Get source-bound interesting exploration topics, evidence references and visualization recipes for this recording. Suggestions are not event conclusions; inspect/query cited sources before narrating.","exploration_guide",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_coverage","Retrieve known capabilities and unsupported interpretations for this recording.","coverage",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_search","Search objects and evidence using everyday English or Mandarin descriptions.","search",ObjectSchema(("query",StringSchema(1024)),("limit",NullableSchema(new JObject{["type"]="integer",["minimum"]=1,["maximum"]=32}))),service,recordingId);
            RegisterQueryTool("xr_inspect","Read a semantic reference returned by a previous query.","inspect",ObjectSchema(("ref",StringSchema(256))),service,recordingId);
            RegisterQueryTool("xr_anatomy_regions","List source-bound inferred anatomy regions, their labels and provenance. Unreviewed model inference is not anatomical ground truth.","anatomy_regions",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_region_geometry","Retrieve a bounded source-aligned inferred region display surface with its original volume binding and review status.","region_geometry",ObjectSchema(("ref",StringSchema(256))),service,recordingId);
            RegisterQueryTool("xr_trajectory","Read original recording-root poses from the source frame graph, with exact times, verified view binding and explicit discontinuities. Static poses are not motion.","trajectory",ObjectSchema(("entity_ref",StringSchema(256)),("start",NullableSchema(StringSchema(21))),("end",NullableSchema(StringSchema(21))),("maximum_gap_ticks",NullableSchema(StringSchema(21)))),service,recordingId);
            RegisterQueryTool("xr_measurement_streams","List actual measurement streams and their source units and clocks.","measurement_streams",ObjectSchema(),service,recordingId);
            RegisterQueryTool("xr_query_measurements","Read original measurements using decimal-string source times and bounded paging.","query_measurements",ObjectSchema(("stream_ref",StringSchema(256)),("start",NullableSchema(StringSchema(21))),("end",NullableSchema(StringSchema(21))),("limit",NullableSchema(new JObject{["type"]="integer",["minimum"]=1,["maximum"]=1024})),("cursor",NullableSchema(StringSchema(256)))),service,recordingId);
            void Analysis(string name,string operation,string description,JObject parameters)
            {
                Register(name,description,parameters,async(context,args,cancellation)=>
                {
                    string? id=recordingId();if(string.IsNullOrWhiteSpace(id))throw new NotSupportedException("Recording is not registered");
                    var spec=new JObject(args.Properties().Where(p=>p.Value.Type!=JTokenType.Null).Select(p=>new JProperty(p.Name,p.Value.DeepClone()))){["operation"]=operation};
                    var recording=context.Snapshot.Recording;if(recording==null)throw new NotSupportedException("No active recording identity");var result=await service.QueryAsync(context.Stamp,id,"analyze",new JObject{["spec"]=spec},recording,cancellation);recording.ValidateResultBinding(result);return result;
                });
            }
            Analysis("xr_scalar_statistics","scalar_statistics","Calculate original scalar sample count, minimum, maximum and mean, counting nonfinite samples separately.",ObjectSchema(("stream_ref",StringSchema(256)),("start",NullableSchema(StringSchema(21))),("end",NullableSchema(StringSchema(21)))));
            Analysis("xr_threshold_intervals","threshold_intervals","Find matching sampled intervals; source-clock gap and minimum duration are decimal-string ticks, not assumed seconds. Matching observations do not prove a cause.",ObjectSchema(("stream_ref",StringSchema(256)),("comparison",new JObject{["type"]="string",["enum"]=new JArray("lt","le","gt","ge")}), ("threshold",new JObject{["type"]="number"}),("minimum_duration_ticks",StringSchema(21)),("maximum_gap_ticks",StringSchema(21)),("start",NullableSchema(StringSchema(21))),("end",NullableSchema(StringSchema(21)))));
            Analysis("xr_trajectory_xy","trajectory_xy","Join two scalar axes at exact original times. Returned frame/units can be unresolved; never place such a trajectory into world space without verified calibration.",ObjectSchema(("x_stream_ref",StringSchema(256)),("y_stream_ref",StringSchema(256)),("maximum_gap_ticks",StringSchema(21)),("start",NullableSchema(StringSchema(21))),("end",NullableSchema(StringSchema(21)))));
        }
        public static JObject ObjectSchema(params (string Name,JObject Schema)[] fields)=>new JObject{["type"]="object",["properties"]=new JObject(fields.Select(field=>new JProperty(field.Name,field.Schema.DeepClone()))),["required"]=new JArray(fields.Select(field=>field.Name)),["additionalProperties"]=false};
        public static JObject StringSchema(int maxLength=1024)=>new JObject{["type"]="string",["maxLength"]=maxLength};
        public static JObject NullableSchema(JObject schema)=>new JObject{["anyOf"]=new JArray(schema.DeepClone(),new JObject{["type"]="null"})};
    }
}
