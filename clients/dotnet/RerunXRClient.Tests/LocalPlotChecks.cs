using System.Globalization;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class LocalPlotChecks
{
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    static long Time(JToken token)=>long.Parse((string)token!,CultureInfo.InvariantCulture);
    static void Floats(float[]? actual,JToken expected,string field)
    {
        if(expected.Type==JTokenType.Null){Check(actual==null,field+" unexpectedly present");return;}
        var values=expected.Values<float>().ToArray();Check(actual!=null&&actual.Length==values.Length,field+" length differs");
        for(int i=0;i<values.Length;i++)Check(BitConverter.SingleToInt32Bits(actual![i])==BitConverter.SingleToInt32Bits(values[i]),field+" differs at "+i+": "+actual[i]+" vs "+values[i]);
    }
    static async Task Match(LocalPlotQueryProvider provider,JToken expected)
    {
        long start=Time(expected["window"]![0]!),end=Time(expected["window"]![1]!);
        var frame=await provider.QueryAsync("recording",expected["entities"]!.Values<uint>().ToArray(),start,end,(uint)expected["pixels"]!,(uint)expected["view_id"]!,default);
        Check(JToken.DeepEquals(frame.Channels,expected["channels"]),"Source channel/style/identity differs:\n"+frame.Channels+"\nexpected:\n"+expected["channels"]);
        Check(frame.Diagnostics.SequenceEqual(expected["diagnostics"]!.Values<string>()),"Source diagnostics differ");
        var series=(JArray)expected["series"]!;Check(frame.Series.Length==series.Count,"Source run count differs");
        for(int i=0;i<series.Count;i++)
        {
            var actual=frame.Series[i];var source=series[i];
            Check(actual.SeriesIndex==(uint)source["id"]!,"Style run identity differs");
            Check(actual.Times.SequenceEqual(source["times"]!.Select(Time)),"Exact original plot times differ");
            Floats(actual.Values,source["values"]!,"trace");Floats(actual.Min,source["min"]!,"minimum");Floats(actual.Max,source["max"]!,"maximum");
            var band=source["band"]!;if(band.Type==JTokenType.Null)Check(actual.BandLow==null&&actual.BandHigh==null,"Unexpected uncertainty");
            else{Floats(actual.BandLow,band[0]!,"band low");Floats(actual.BandHigh,band[1]!,"band high");}
            Check(actual.Breaks!.SequenceEqual(source["breaks"]!.Values<bool>()),"Source gap/clear flags differ");
        }
        var tile=frame.ToTile();Check(tile.ViewId==frame.ViewId&&tile.Header.EntityIndex==0&&tile.Series.Select(s=>s.SeriesIndex).SequenceEqual(frame.Series.Select(s=>s.SeriesIndex)),"Local query did not produce a canonical production SERS tile");
    }
    public static async Task Run(string root)
    {
        string package=Path.Combine(root,"package");var metadata=JObject.Parse(File.ReadAllText(Path.Combine(package,"manifest.json")));
        var supported=new HashSet<string>{"text_rows_v1","component_rows_v1","query_anchors_v1","entity_attachments","multi_view","recorded_blueprint","retained_placements","instance_poses","typed_depth","rich_series","capsule_dimensions","line_radii","transform_axes","arrow_radii","tensor_slices","graph_panels","geo_maps","state_timelines","bar_charts","component_mappings","table_panels","splats","volumes","volume_f16"};
        var manifest=new PackageManifest(File.ReadAllBytes(Path.Combine(package,"manifest.json")),supported);
        using var store=new LocalPackageStore(package,manifest);await store.VerifyAsync(default);
        var reference=JObject.Parse(File.ReadAllText(Path.Combine(root,"reference.json")));var cases=(JArray)reference["cases"]!;
        var provider=await LocalPlotQueryProvider.OpenAsync(store,default);
        foreach(var query in cases)await Match(provider,query);
        // Seed host-derived initial channels; duplicated references from two views are legitimate.
        var seeded=new JArray();foreach(var row in (JArray)cases[0]!["channels"]!){seeded.Add(row.DeepClone());seeded.Add(row.DeepClone());}
        var restored=await LocalPlotQueryProvider.OpenAsync(store,default,seeded);
        foreach(var query in cases.Skip(1))await Match(restored,query);
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        var fresh=await LocalPlotQueryProvider.OpenAsync(store,default);
        try{await fresh.QueryAsync("recording",cases[0]!["entities"]!.Values<uint>().ToArray(),Time(cases[0]!["window"]![0]!),Time(cases[0]!["window"]![1]!),16,9,canceled.Token);throw new Exception("Canceled plot query completed");}catch(OperationCanceledException){}
        await Match(fresh,cases[0]!);
        using(var session=new RerunXRSession())
        {
            await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
            var entity=session.Scene.Representations.First(e=>e.kind=="series");uint view=entity.view_id;
            long cursor=session.Timeline.Current.t,scene=session.SceneRevision,presented=session.PresentedRevision,queryGeneration=session.QueryGeneration;
            long start=Time(cases[0]!["window"]![0]!),end=Time(cases[0]!["window"]![1]!);
            await session.RequestPlotWindowAsync(view,start,end,16,default);
            Check(session.GetLocalPlotFrame(view)!=null&&JToken.DeepEquals(session.GetLocalPlotFrame(view)!.Channels,cases[0]!["channels"]),"Facade did not preserve prepared initial series identities");
            Check(session.Hello==null&&TransportTestAccess.Get(session)==null,"Local plot query constructed a host connection");
            Check(session.Timeline.Current.t==cursor&&session.SceneRevision==scene&&session.PresentedRevision==presented&&session.QueryGeneration==queryGeneration,"Plot window changed geometry/cursor revisions");
            var requests=new List<Task>();long lastStart=start;
            for(int i=0;i<100;i++){lastStart=start+i*10_000_003;requests.Add(session.RequestPlotWindowAsync(view,lastStart,Math.Min(end,lastStart+50_000_015),16,default));}
            await Task.WhenAll(requests.Select(async task=>{try{await task;}catch(OperationCanceledException){}})).WaitAsync(TimeSpan.FromSeconds(30));
            Check(session.GetLocalPlotFrame(view)!.Start==lastStart,"Obsolete plot query replaced the latest requested window");
            Check(session.Timeline.Current.t==cursor&&session.SceneRevision==scene,"Query burst moved the geometry cursor");
            var interrupted=session.RequestPlotWindowAsync(view,start,end,16,default);
            session.SetLocalSuspended(true);var suspendedFront=session.GetLocalPlotFrame(view);
            try{await interrupted;}catch(OperationCanceledException){}
            Check(ReferenceEquals(session.GetLocalPlotFrame(view),suspendedFront),"Suspended query replaced the committed plot");
            try{await session.RequestPlotWindowAsync(view,start,end,16,default);throw new Exception("Suspended source admitted another plot job");}catch(InvalidOperationException){}
            session.SetLocalSuspended(false);
            await session.RequestPlotWindowAsync(view,lastStart,Math.Min(end,lastStart+50_000_015),16,default);
            await session.SeekAsync("recording",end,default,false);session.MarkPresented(session.SceneRevision);
            Check(session.GetLocalPlotFrame(view)!.Start==lastStart,"Geometry seek discarded the independently requested plot window");
            await session.StopLocalPlotQueriesAsync();
            Check(store.ReservedReadBytes==0,"Plot shutdown retained file reads");
            try{await session.RequestPlotWindowAsync(view,start,end,16,default);throw new Exception("Closing source accepted another plot job");}catch(InvalidOperationException){}
        }
        using(var closing=new RerunXRSession())
        {
            await closing.OpenLocalAsync(store,default,allowDiagnostics:true);closing.MarkPresented(closing.SceneRevision);
            uint view=closing.Scene.Representations.First(e=>e.kind=="series").view_id;
            var pending=closing.RequestPlotWindowAsync(view,Time(cases[0]!["window"]![0]!),Time(cases[0]!["window"]![1]!),16,default);
            closing.Dispose();await closing.StopLocalPlotQueriesAsync();
            try{await pending;}catch(OperationCanceledException){}
            Check(store.ReservedReadBytes==0&&closing.GetLocalPlotFrame(view)==null,"Disposed source retained query I/O or a presented plot");
        }
        ReducerChecks();
        Console.WriteLine("PASS: actual SDK RRD -> normalized package -> local rich plots exactly match host windows, styles, variance, clear/gap flags and seeded identities");
    }
    public static void ReducerChecks()
    {
        var samples=new[]{new LocalPlotSample(0,1),new LocalPlotSample(1,5),new LocalPlotSample(2,-3),new LocalPlotSample(9,3)};
        foreach(var policy in Enum.GetValues<PlotAggregation>())
        {
            var output=LocalPlotReducer.Reduce(1,samples,0,10,1,policy);
            float[] values=policy switch{PlotAggregation.Off=>new[]{1f,5f,-3f,3f},PlotAggregation.Average=>new[]{1.5f},PlotAggregation.Min=>new[]{-3f},PlotAggregation.Max=>new[]{5f},PlotAggregation.MinMax=>new[]{-3f,5f},_=>new[]{1f}};
            Check(output.Values!.SequenceEqual(values),"Authored aggregation changed: "+policy);
            Check(output.Times.Last()==9&&output.Breaks![0],"Retained endpoint or initial gap changed");
        }
        var endpoint=LocalPlotReducer.Reduce(1,samples,0,9,1,PlotAggregation.Average);
        Check(endpoint.Values!.SequenceEqual(new[]{1f,3f}),"Final absolute bucket was coalesced into its predecessor");
        var negative=LocalPlotReducer.Reduce(1,new[]{new LocalPlotSample(-2,1),new LocalPlotSample(-1,3),new LocalPlotSample(0,9)},-2,2,2,PlotAggregation.Average);
        Check(negative.Values!.SequenceEqual(new[]{2f,9f}),"Negative absolute buckets changed");
        var extremes=LocalPlotReducer.Reduce(1,new[]{new LocalPlotSample(long.MinValue+1,1),new LocalPlotSample(-1,2),new LocalPlotSample(0,3),new LocalPlotSample(long.MaxValue,4)},long.MinValue,long.MaxValue,1,PlotAggregation.Average);
        Check(extremes.Values!.SequenceEqual(new[]{1.5f,3.5f})&&extremes.Times.SequenceEqual(new[]{long.MinValue+1,long.MaxValue}),"Full i64 integer buckets lost precision");
        var gaps=LocalPlotReducer.Reduce(1,new[]{new LocalPlotSample(0,1),new LocalPlotSample(1,double.NaN),new LocalPlotSample(2,double.PositiveInfinity),new LocalPlotSample(3,4)},0,9,1,PlotAggregation.Average);
        Check(gaps.Values!.SequenceEqual(new[]{1f,4f})&&gaps.Breaks!.All(g=>g),"Nonfinite values joined adjacent traces");
    }
}
