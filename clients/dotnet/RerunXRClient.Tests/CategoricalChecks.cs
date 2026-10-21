using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class CategoricalChecks
{
    public static void Run()
    {
        const long time=1_792_330_155_551_222_001;
        JObject Content()=>new(){["value"]="running",["label"]="Running",["rgba"]=new JArray(20,80,190,128)};
        JObject Phase(long lo,long hi)=>new(){["start"]=lo,["end"]=hi,["source_start"]=lo-3,["source_end"]=hi+4,["content"]=Content()};
        var states=new JObject{["version"]=1,["epoch"]="states_known",["window"]=new JArray(time,time+10),["source_extent"]=new JArray(time-30,time+30),["lane_offset"]=0,["total_lanes"]=2,["groups"]=new JArray(new JObject{["entity_idx"]=7,["entity_path"]="/state",["component"]="StateChange:state",["static_data"]=false,["source_instance_count"]=2,["lanes"]=new JArray(new JObject{["source_instance"]=1,["phases"]=new JArray(Phase(time,time+10))})})};
        var state=StateTimelinePanel.Parse(16,7,states);if(state.Lanes[0].SourceInstance!=1||state.Lanes[0].Phases[0].SourceStart!=time-3||state.Fraction(time+5)!=.5||state.Lanes[0].Phases[0].Content!.Color[3]!=128)throw new Exception("State original identity/time/style changed");
        void RejectState(Action<JObject> mutate){var copy=(JObject)states.DeepClone();mutate(copy);try{StateTimelinePanel.Parse(16,7,copy);}catch(InvalidDataException){return;}throw new Exception("Invalid state snapshot accepted");}
        RejectState(s=>s["window"]![0]=1.5);RejectState(s=>s["window"]![1]=time-1);RejectState(s=>s["groups"]![0]!["lanes"]![0]!["source_instance"]=2);RejectState(s=>s["groups"]![0]!["lanes"]![0]!["phases"]![0]!["source_start"]=JValue.CreateNull());RejectState(s=>s["groups"]![0]!["lanes"]![0]!["phases"]![0]!["end"]=time+11);RejectState(s=>s["groups"]![0]!["lanes"]![0]!["phases"]![0]!["content"]!["rgba"]![0]=256);RejectState(s=>s["groups"]![0]!["lanes"]![0]!["phases"]![0]!["content"]!["label"]=new string('a',4097));
        RejectState(s=>s["source_extent"]="bad");RejectState(s=>s["groups"]![0]!["lanes"]![0]!["phases"]![0]!["content"]!["value"]="");
        var staticStates=(JObject)states.DeepClone();staticStates["groups"]![0]!["static_data"]=true;staticStates["groups"]![0]!["lanes"]![0]!["phases"]![0]!["source_start"]=JValue.CreateNull();if(StateTimelinePanel.Parse(16,7,staticStates).Lanes[0].Phases[0].SourceStart.HasValue)throw new Exception("Static state invented timestamp");
        var extremes=(JObject)states.DeepClone();extremes["window"]=new JArray(long.MinValue,long.MaxValue);extremes["groups"]=new JArray();extremes["total_lanes"]=0;var exact=StateTimelinePanel.Parse(16,7,extremes);if(Math.Abs(exact.Fraction(0)-.5)>1e-15)throw new Exception("Absolute epoch conversion lost state range precision");
        JObject Bar(uint id,double left,double width,double value)=>new(){["source_index"]=id,["left"]=left,["width"]=width,["value"]=value};
        var bars=new JObject{["version"]=1,["epoch"]="bars_known",["charts"]=new JArray(new JObject{["entity_idx"]=8,["entity_path"]="/bars",["source_time"]=time,["source_row_id"]="row_00000000000000000000000000000001",["source_dtype"]="U64",["rgba"]=new JArray(100,20,40,255),["x_range"]=new JArray(-4,12),["y_range"]=new JArray(-2,8),["reduced"]=new JObject{["source_count"]=2049,["invalid_count"]=0,["density_method"]="visible_pixel_minmax",["bars"]=new JArray(Bar(0,10,2,4),Bar(2048,-3,-1,-2)),["buckets"]=new JArray(new JObject{["pixel"]=0,["minimum"]=2048,["maximum"]=0,["source_bars"]=2049})}})};
        var chart=BarChartPanel.Parse(17,8,bars);if(chart.Charts[0].SourceTime!=time||chart.Charts[0].Bars[0].Left!=10||chart.Charts[0].Bars[1].Width!=-1||chart.Charts[0].Buckets[0].Minimum!=2048||chart.VisibleSources(_=>false).Charts.Length!=0)throw new Exception("Bar source semantics changed");
        void RejectBars(Action<JObject> mutate){var copy=(JObject)bars.DeepClone();mutate(copy);try{BarChartPanel.Parse(17,8,copy);}catch(InvalidDataException){return;}throw new Exception("Invalid bar snapshot accepted");}
        RejectBars(b=>b["charts"]![0]!["source_time"]=1.5);RejectBars(b=>b["charts"]![0]!["x_range"]=new JArray(0,0));RejectBars(b=>b["charts"]![0]!["reduced"]!["bars"]![0]!["value"]=double.NaN);RejectBars(b=>b["charts"]![0]!["reduced"]!["bars"]![0]!["source_index"]=2049);RejectBars(b=>b["charts"]![0]!["reduced"]!["buckets"]![0]!["minimum"]=3);RejectBars(b=>b["charts"]![0]!["reduced"]!["buckets"]![0]!["source_bars"]=2050);
        RejectBars(b=>b["charts"]![0]!["reduced"]!["pixel_budget"]=0);RejectBars(b=>b["charts"]![0]!["reduced"]!["pixel_budget"]=1025);RejectBars(b=>b["charts"]![0]!["reduced"]!["invalid_count"]=2049);
        var scene=new SceneState();SceneEntity Entity(JObject p,string kind,uint view,uint owner)=>new(){kind=kind,entity_idx=owner,view_id=view,Parameters=new JObject{["categorical"]=p}};
        scene.Apply(new SceneSnapshot{entities=new[]{Entity(states,"states",16,7),Entity(bars,"bars",17,8)}});var accepted=scene.Entities;var bad=(JObject)states.DeepClone();bad["window"]![1]=time-1;try{scene.Apply(new SceneSnapshot{entities=new[]{Entity(bad,"states",16,7)}});throw new Exception("Malformed categorical scene committed");}catch(InvalidDataException){}if(!ReferenceEquals(accepted,scene.Entities))throw new Exception("Categorical validation did not roll back atomically");
        Console.WriteLine("Categorical exact-time/null/static/source-index/range/admission/atomic rollback checks PASS");
    }
}
