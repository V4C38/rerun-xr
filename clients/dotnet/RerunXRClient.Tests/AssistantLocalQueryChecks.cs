using System.Globalization;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class AssistantLocalQueryChecks
{
    static int checks;
    static void Need(bool value,string message){checks++;if(!value)throw new Exception("Local knowledge: "+message);}
    static async Task Reject(Func<Task> action,string reason){checks++;try{await action();}catch(Exception error)when(error is ArgumentException||error is InvalidDataException||error is NotSupportedException||error is OperationCanceledException){return;}throw new Exception("Local knowledge accepted "+reason);}
    static JToken Normalize(JToken value)
    {
        var copy=value.DeepClone();
        if(copy is JObject obj){if(obj["next_cursor"]?.Type==JTokenType.String)obj["next_cursor"]=JObject.Parse((string)obj["next_cursor"]!);if(obj["operator"] is JObject op)op.Remove("registry_revision");}
        return copy;
    }
    static bool Equivalent(JToken actual,JToken expected)
    {
        if(actual.Type==JTokenType.Float&&expected.Type==JTokenType.Float){double a=(double)actual,b=(double)expected;return Math.Abs(a-b)<=Math.Max(1e-12,Math.Abs(b)*1e-12);}
        if(actual is JObject left&&expected is JObject right)return left.Count==right.Count&&left.Properties().All(property=>right[property.Name]!=null&&Equivalent(property.Value,right[property.Name]!));
        if(actual is JArray aa&&expected is JArray bb)return aa.Count==bb.Count&&aa.Zip(bb).All(pair=>Equivalent(pair.First,pair.Second));
        return JToken.DeepEquals(actual,expected);
    }
    public static async Task OverviewOnly(string resources)
    {
        checks=0;int reads=0;
        var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
        var local=new AssistantLocalQueryClient(registry,(resource,ct)=>{ct.ThrowIfCancellationRequested();reads++;return Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json")));});
        foreach(var entry in local.Recordings)
        {
            var original=JObject.Parse(File.ReadAllText(Path.Combine(resources,entry.Resource.Split('/').Last()+".json")));
            var clock=(JObject)original["catalog"]!["timelines"]![0]!;
            var facts=new AssistantRecordingFacts(entry.StoreId,(string)clock["name"]!,long.Parse((string)clock["range"]![0]!,CultureInfo.InvariantCulture),entry.SourceSha256,entry.PlaybackSha256,entry.SemanticSha256);
            var stamp=new AssistantStamp(1,1,1,0);
            await local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),facts,CancellationToken.None);int before=reads;
            var overview=(JObject)await local.QueryAsync(stamp,entry.RecordingId,"overview",new JObject(),facts,CancellationToken.None);
            facts.ValidateResultBinding(overview);
            Need(reads==before,"overview reloads the admitted source");
            int bytes=System.Text.Encoding.UTF8.GetByteCount(overview.ToString(Formatting.None));Need(bytes<=24576,"bound overview exceeds24KiB");
            Need(((JArray)overview["entities"]!).Count>0,"overview has no entities");
            foreach(var entity in ((JArray)overview["entities"]!).OfType<JObject>())Need(((JArray)original["catalog"]!["entities"]!).Any(row=>(string?)row["ref"]==(string?)entity["ref"]&&(string?)row["path"]==(string?)entity["path"]),"overview invents entities");
            foreach(var evidence in ((JArray)overview["source_evidence"]!).OfType<JObject>())Need(JToken.DeepEquals(evidence["object"],original["inspect"]![(string)evidence["ref"]!]!["object"]),"overview changes inspected source evidence");
            foreach(var evidence in (JArray)overview["background_evidence"]!)Need(((JArray)original["knowledge"]!).Any(row=>JToken.DeepEquals(row,evidence)),"overview invents background evidence");
            if(entry.Resource.EndsWith("openneuro-mri",StringComparison.Ordinal))Need(overview.ToString().Contains("Defaced T1 MRI"),"MRI identity lost");
            overview["entities"]![0]!["label"]="poisoned";
            var again=await local.QueryAsync(stamp,entry.RecordingId,"overview",new JObject(),facts,CancellationToken.None);Need((string?)again["entities"]![0]!["label"]!="poisoned","overview mutates source cache");
            await Reject(()=>local.QueryAsync(stamp,entry.RecordingId,"overview",new JObject(),new AssistantRecordingFacts("other",facts.Timeline,0,entry.SourceSha256,entry.PlaybackSha256),CancellationToken.None),"foreign source overview");
            Console.WriteLine("OVERVIEW_SOURCE_PASS source="+entry.Resource.Split('/').Last()+" bytes="+bytes+" reused_verified_cache=true");
        }
        Need(local.Recordings.Count==6,"six production recordings required");Console.WriteLine("ASSISTANT_OVERVIEW_PASS checks="+checks+" sources="+local.Recordings.Count+" network_calls=0");
    }
    public static async Task Run(string resources,string oracles)
    {
        checks=0;int reads=0;var registry=JObject.Parse(File.ReadAllText(Path.Combine(resources,"Registry.json")));
        Task<byte[]> Read(string resource,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();reads++;return Task.FromResult(File.ReadAllBytes(Path.Combine(resources,resource.Split('/').Last()+".json")));}
        var local=new AssistantLocalQueryClient(registry,Read);var stamp=new AssistantStamp(2,3,4,5);
        var inventory=await local.QueryAsync(stamp,null,"recordings",new JObject(),null,CancellationToken.None);Need(((JArray)inventory["recordings"]!).Count==6&&reads==0,"inventory loads data or requires a host");
        var vectors=JObject.Parse(File.ReadAllText(oracles));int cases=0,regions=0,poses=0,rows=0;
        foreach(var entry in local.Recordings)
        {
            var original=JObject.Parse(File.ReadAllText(Path.Combine(resources,entry.Resource.Split('/').Last()+".json")));var timeline=(JObject)original["catalog"]!["timelines"]![0]!;
            var facts=new AssistantRecordingFacts(entry.StoreId,(string)timeline["name"]!,long.Parse((string)timeline["range"]![0]!,CultureInfo.InvariantCulture),entry.SourceSha256,entry.PlaybackSha256,entry.SemanticSha256);
            Need(local.TryResolve(facts,out var resolved)&&resolved!.RecordingId==entry.RecordingId,"active source lookup");
            int before=reads;await Reject(()=>local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),new AssistantRecordingFacts("other",facts.Timeline,0,entry.SourceSha256,entry.PlaybackSha256),CancellationToken.None),"another source binding");Need(reads==before,"read another source before binding validation");
            var test=(JObject)((JArray)vectors["recordings"]!).First(row=>(string?)row["recording_id"]==entry.RecordingId);
            foreach(var vector in ((JArray)test["cases"]!).OfType<JObject>())
            {
                string operation=(string)vector["operation"]!;var args=(JObject)vector["arguments"]!;
                if(vector["expected_error"]!=null){await Reject(()=>local.QueryAsync(stamp,entry.RecordingId,operation,args,facts,CancellationToken.None),"unsupported source analysis");continue;}
                var actual=await local.QueryAsync(stamp,entry.RecordingId,operation,args,facts,CancellationToken.None);bool equal=Equivalent(Normalize(actual),Normalize(vector["expected"]!));if(!equal){File.WriteAllText(Path.Combine(Path.GetDirectoryName(oracles)!,"failed-query-actual.json"),actual.ToString());File.WriteAllText(Path.Combine(Path.GetDirectoryName(oracles)!,"failed-query-expected.json"),vector["expected"]!.ToString());}Need(equal,"independent Python query mismatch: "+(string?)test["example_id"]+" "+operation+" "+args.ToString(Formatting.None));cases++;
                if(operation=="region_geometry")regions++;
                if(operation=="trajectory"&&args["start"]==null)poses+=((JArray)actual["vertices"]!).Count;
            }
            int overviewReads=reads;
            var overview=(JObject)await local.QueryAsync(stamp,entry.RecordingId,"overview",new JObject(),facts,CancellationToken.None);
            facts.ValidateResultBinding(overview);
            Need(reads==overviewReads,"overview reloads the already verified recording");
            Need(System.Text.Encoding.UTF8.GetByteCount(overview.ToString(Formatting.None))<=24*1024,"overview exceeds its prompt byte bound");
            Need(((JArray)overview["entities"]!).Count>0,"overview has no original entity evidence");
            foreach(var entity in ((JArray)overview["entities"]!).OfType<JObject>())Need(((JArray)original["catalog"]!["entities"]!).Any(row=>(string?)row["ref"]==(string?)entity["ref"]&&(string?)row["path"]==(string?)entity["path"]),"overview invents entity evidence");
            if(entry.Resource.EndsWith("openneuro-mri",StringComparison.Ordinal))Need(overview.ToString().Contains("Defaced T1 MRI"),"MRI overview loses verified identity");
            overview["entities"]![0]!["label"]="poisoned";
            var overviewAgain=await local.QueryAsync(stamp,entry.RecordingId,"overview",new JObject(),facts,CancellationToken.None);
            Need((string?)overviewAgain["entities"]![0]!["label"]!="poisoned","mutable overview poisons cached evidence");
            var first=(JObject)await local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),facts,CancellationToken.None);first["entities"]![0]!["label"]="poisoned";
            var second=await local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),facts,CancellationToken.None);Need((string?)second["entities"]![0]!["label"]!="poisoned","mutable result poisoned source cache");
            foreach(var stream in ((JArray)original["streams"]!).OfType<JObject>())
            {
                var collected=new JArray();JToken? cursor=null;int pages=0;
                do{var args=new JObject{["stream_ref"]=(string)stream["ref"]!,["limit"]=17};if(cursor!=null)args["cursor"]=cursor;var page=await local.QueryAsync(stamp,entry.RecordingId,"query_measurements",args,facts,CancellationToken.None);foreach(var row in (JArray)page["rows"]!)collected.Add(row.DeepClone());cursor=page["next_cursor"]?.Type==JTokenType.Null?null:page["next_cursor"];Need(++pages<10000,"paging never terminates");}while(cursor!=null);
                var sourceTimeline=((JArray)original["catalog"]!["timelines"]!).First(row=>(string?)row["name"]==(string?)stream["timeline"]);long low=long.Parse((string)sourceTimeline["range"]![0]!,CultureInfo.InvariantCulture),high=long.Parse((string)sourceTimeline["range"]![1]!,CultureInfo.InvariantCulture);
                var expected=new JArray(((JArray)original["measurements"]![(string)stream["ref"]!]!["rows"]!).Where(row=>row["time"]!.Type==JTokenType.Null||(long.Parse((string)row["time"]!,CultureInfo.InvariantCulture)>=low&&long.Parse((string)row["time"]!,CultureInfo.InvariantCulture)<=high)).Select(row=>row.DeepClone()));
                Need(JToken.DeepEquals(collected,expected),"paging loses original rows or nanosecond precision");rows+=collected.Count;
            }
            using var cancel=new CancellationTokenSource();cancel.Cancel();await Reject(()=>local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),facts,cancel.Token),"canceled query");
            await Reject(()=>local.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject{["extra"]=true},facts,CancellationToken.None),"unknown argument");
            var corrupt=new AssistantLocalQueryClient(registry,(resource,cancellation)=>{var bytes=Read(resource,cancellation).Result;bytes[0]^=1;return Task.FromResult(bytes);});await Reject(()=>corrupt.QueryAsync(stamp,entry.RecordingId,"catalog",new JObject(),facts,CancellationToken.None),"corrupt local artifact");
        }
        Need(regions==0&&poses==0&&rows==15469,"six-source coverage must include every Hong Kong/AIST/HO-Cap component row without fabricated anatomy or native trajectories");
        Console.WriteLine($"ASSISTANT_LOCAL_PASS checks={checks} independent_queries={cases} original_rows={rows} inferred_surfaces={regions} original_pose_vertices={poses} network_calls=0");
    }
}
