using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class PlacementChecks
{
    static JObject Selection()=>JObject.Parse("""
    {"type":"selection","request_id":1,"view_id":0,"entity_idx":2,"entity_path":"/leaf","space_origin":"/","timeline":"frame","t":19,"rate":null,"rate_classes":["points"],"components":[],"truncated":false,"transform_sources":[{"entity_idx":7,"path":"/world","sample_time":10,"source_hz":30,"delivered_hz":3,"cap_hz":3,"hz":3,"static_data":false}]}
    """);
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed transform source fact was accepted");}
    public static void Run()
    {
        var source=new SourceSelection(Selection());var copy=source.TransformSources;copy[0]["path"]="/changed";
        if((string?)source.TransformSources[0]["path"]!="/world")throw new Exception("Transform source metadata is mutable");
        foreach(var mutate in new Action<JObject>[] {
            value=>value["transform_sources"]![0]!["cap_hz"]=0,
            value=>value["transform_sources"]![0]!["sample_time"]="10",
            value=>value["transform_sources"]![0]!["sample_time"]=JToken.Parse("9223372036854775808"),
            value=>value["transform_sources"]![0]!["source_hz"]=-1,
            value=>value["transform_sources"]![0]!["delivered_hz"]=31,
            value=>value["transform_sources"]![0]!["entity_idx"]=JToken.Parse("4294967296"),
            value=>value["transform_sources"]![0]!["path"]="world",
            value=>((JArray)value["transform_sources"]!).Add(value["transform_sources"]![0]!.DeepClone()),
            value=>((JObject)value["transform_sources"]![0]!).Remove("static_data")
        }){var value=Selection();mutate(value);Reject(()=>new SourceSelection(value));}
        var precise=Selection();precise["component_query_time"]=10;if(new SourceSelection(precise).ComponentQueryTime!=10||new SourceSelection(Selection()).ComponentQueryTime!=19)throw new Exception("Selected component query/captured cursor distinction lost");
        foreach(var invalid in new JToken[]{new JValue(20),new JValue("10"),JToken.Parse("9223372036854775808")}){precise["component_query_time"]=invalid;Reject(()=>new SourceSelection(precise));}
        var legacy=Selection();legacy.Remove("transform_sources");if(new SourceSelection(legacy).TransformSources.Count!=0)throw new Exception("Legacy selection changed");
        Console.WriteLine("Placement source controls: immutable facts, strict source clocks and malformed inputs pass");
    }
}
