#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Source vectors are acquired on a worker; viewport queries preserve native chart provenance.</summary>
    public sealed class LocalBarQueryProvider
    {
        readonly IPackageStore store;
        readonly Dictionary<(string,uint),string> sources=new Dictionary<(string,uint),string>();
        readonly Dictionary<(string,uint,string),(uint File,string Encoding)> streams=new Dictionary<(string,uint,string),(uint,string)>();
        readonly Dictionary<(uint,uint),JObject> settings=new Dictionary<(uint,uint),JObject>();
        readonly Dictionary<string,TimelineRange> bounds=new Dictionary<string,TimelineRange>();
        readonly SemaphoreSlim worker=new SemaphoreSlim(1,1);
        static readonly (string Component,string Encoding)[] required={ ("BarChart:values","f64_tensor"),("BarChart:abscissa","f64_tensor"),("BarChart:widths","f64"),("BarChart:color","rgba8"),("RerunXR:effective_clear","bool") };
        LocalBarQueryProvider(IPackageStore store){this.store=store;}
        static async Task<JObject> Json(IPackageStore store,string path,CancellationToken ct)
        {
            var file=store.Manifest.Files.Values.SingleOrDefault(f=>f.Path==path)??throw new InvalidDataException("Missing bar query metadata: "+path);
            if(file.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Bar query metadata exceeds admission");
            return PackageManifest.ParseObject(await store.ReadAsync(file.Id,0,(int)file.Length,ct).ConfigureAwait(false));
        }
        public static Task<LocalBarQueryProvider> OpenAsync(IPackageStore store,CancellationToken ct)=>Task.Run(()=>OpenCore(store,ct),ct);
        static async Task<LocalBarQueryProvider> OpenCore(IPackageStore store,CancellationToken ct)
        {
            if(!store.Manifest.RequiredFeatures.Contains("bar_rows_v1")||!store.Manifest.RequiredFeatures.Contains("component_rows_v1")||!store.Manifest.RequiredFeatures.Contains("bar_charts"))throw new InvalidDataException("Prepared bar features are missing");
            var provider=new LocalBarQueryProvider(store);var catalogue=await Json(store,"queries/bars.json",ct).ConfigureAwait(false);
            if(PackageManifest.UInt(catalogue["schema"])!=1)throw new InvalidDataException("Unsupported bar query schema");
            var rows=PackageManifest.Array(catalogue["sources"]);if(rows.Count>8192)throw new InvalidDataException("Bar source metadata exceeds admission");
            var recording=await Json(store,"metadata/recording.json",ct).ConfigureAwait(false);
            var original=PackageManifest.Array(recording["entities"]).ToDictionary(v=>PackageManifest.UInt(v["entity_idx"]),v=>PackageManifest.Text(v["path"],4096));
            foreach(var row in rows){string timeline=PackageManifest.Text(row["timeline"],4096),path=PackageManifest.Text(row["entity_path"],4096);uint id=PackageManifest.UInt(row["entity_idx"]);
                if((string?)row["kind"]!="bars"||!store.Manifest.Timelines.Contains(timeline)||!original.TryGetValue(id,out var expected)||path!=expected||provider.sources.ContainsKey((timeline,id)))throw new InvalidDataException("Invalid original bar source identity");provider.sources.Add((timeline,id),path);
            }
            rows=PackageManifest.Array(catalogue["streams"]);if(rows.Count>16384)throw new InvalidDataException("Bar stream metadata exceeds admission");
            foreach(var row in rows){var key=(PackageManifest.Text(row["timeline"],4096),PackageManifest.UInt(row["entity_idx"]),PackageManifest.Text(row["component"],4096));uint file=PackageManifest.UInt(row["directory_file"]);string encoding=PackageManifest.Text(row["encoding"],16);
                if(!provider.sources.ContainsKey((key.Item1,key.Item2))||provider.streams.ContainsKey(key)||!required.Contains((key.Item3,encoding))||!store.Manifest.Files.ContainsKey(file))throw new InvalidDataException("Invalid bar stream binding");provider.streams.Add(key,(file,encoding));
            }
            foreach(var source in provider.sources.Keys)foreach(var item in required)_=await provider.Reader(source.Item1,source.Item2,item.Component,item.Encoding,ct).ConfigureAwait(false);
            var views=await Json(store,"queries/bar-views.json",ct).ConfigureAwait(false);if(PackageManifest.UInt(views["schema"])!=1)throw new InvalidDataException("Unsupported bar view schema");
            rows=PackageManifest.Array(views["views"]);if(rows.Count>8192)throw new InvalidDataException("Bar view metadata exceeds admission");
            foreach(var row in rows){uint view=PackageManifest.UInt(row["view_id"]),entity=PackageManifest.UInt(row["entity_idx"]);string path=PackageManifest.Text(row["entity_path"],4096);
                if(provider.settings.ContainsKey((view,entity))||!original.TryGetValue(entity,out var actual)||actual!=path||!provider.sources.Keys.Any(k=>k.Item2==entity)||row["settings"] is not JObject value)throw new InvalidDataException("Invalid bar view membership");
                provider.settings.Add((view,entity),(JObject)value.DeepClone());
            }
            for(int i=0;i<store.Manifest.Timelines.Count;i++){
                var name=store.Manifest.Timelines[i];var file=store.Manifest.Files.Values.Single(f=>f.Path=="timelines/"+i.ToString("D4",CultureInfo.InvariantCulture)+"/directory.json");var reader=await PackageTimelineReader.OpenAsync(store,file.Id,ct).ConfigureAwait(false);
                if(reader.TimelineId!=name)throw new InvalidDataException("Bar timeline binding differs");provider.bounds.Add(name,reader.Bounds);
            }
            return provider;
        }
        async Task<PackageComponentReader> Reader(string timeline,uint entity,string component,string encoding,CancellationToken ct)
        {
            if(!streams.TryGetValue((timeline,entity,component),out var item)||item.Encoding!=encoding)throw new InvalidDataException("Missing bar source component: "+component);
            var reader=await PackageComponentReader.OpenAsync(store,item.File,ct).ConfigureAwait(false);
            if(reader.TimelineId!=timeline||reader.EntityIndex!=entity||reader.Component!=component||reader.Encoding!=encoding)throw new InvalidDataException("Bar component directory binding differs");return reader;
        }
        static JToken? Single(JToken? value)=>value is JArray a&&a.Count==1?a[0]:value;
        static double[]? Range(JToken? value)
        {
            if(value==null||value.Type==JTokenType.Null)return null;
            if(value is not JArray a||a.Count!=2)throw new ArgumentException("Bar range must contain two numbers");
            double[] result=a.Select(v=>{if(v.Type!=JTokenType.Integer&&v.Type!=JTokenType.Float)throw new ArgumentException("Bar range must be numeric");return (double)v;}).ToArray();
            if(result.Any(v=>double.IsNaN(v)||double.IsInfinity(v))||result[0]>=result[1]||double.IsInfinity(result[1]-result[0]))throw new ArgumentException("Bar range must be finite ascending");return result;
        }
        public Task<JObject> QueryAsync(string timeline,long cursor,uint view,uint owner,JObject seed,JObject controls,CancellationToken ct)
        {
            var ownedSeed=(JObject)seed.DeepClone();var ownedControls=(JObject)controls.DeepClone();
            return Task.Run(async()=>{await worker.WaitAsync(ct).ConfigureAwait(false);try{return await QueryCore(timeline,cursor,view,owner,ownedSeed,ownedControls,ct).ConfigureAwait(false);}finally{worker.Release();}},ct);
        }
        async Task<JObject> QueryCore(string timeline,long cursor,uint view,uint owner,JObject seed,JObject controls,CancellationToken ct)
        {
            if(!bounds.TryGetValue(timeline,out var boundsRange)||cursor<boundsRange.Start||cursor>boundsRange.End||!settings.ContainsKey((view,owner)))throw new ArgumentException("Bar query is outside its prepared view/timeline");
            if(controls.Properties().Any(p=>!new[]{"window","lane_offset","x_range","y_range","legend","fit"}.Contains(p.Name)))throw new ArgumentException("Unknown categorical control");
            if(controls["window"]!=null&&controls["window"]!.Type!=JTokenType.Null){var w=PackageManifest.Array(controls["window"]);if(w.Count!=2||PackageManifest.Integer(w[0])>=PackageManifest.Integer(w[1]))throw new ArgumentException("Invalid state window");}
            if(controls["lane_offset"]!=null&&PackageManifest.UInt(controls["lane_offset"])>8192)throw new ArgumentException("Invalid categorical lane offset");
            bool Bool(string name,bool fallback){var value=controls[name];if(value==null||value.Type==JTokenType.Null)return fallback;if(value.Type!=JTokenType.Boolean)throw new ArgumentException("Invalid categorical boolean");return (bool)value;}
            var parsed=BarChartPanel.Parse(view,owner,seed);var result=(JObject)seed.DeepClone();var charts=PackageManifest.Array(result["charts"]);
            JObject authored=settings[(view,owner)];
            bool fit=Bool("fit",false);var authoredBounds=Single(authored["VisualBounds2D"]?["range"]);
            double[]? x=Range(controls["x_range"])??(!fit?Range(authoredBounds?["x_range"]):null),y=Range(controls["y_range"])??(!fit?Range(authoredBounds?["y_range"]):null);
            result["x_range"]=x==null?JValue.CreateNull():new JArray(x);result["y_range"]=y==null?JValue.CreateNull():new JArray(y);result["legend"]=Bool("legend",Single(authored["PlotLegend"]?["visible"])?.Value<bool>()??true);
            long bytes=0;void Charge(int count){bytes=checked(bytes+count);if(bytes>64L*1024*1024)throw new InvalidDataException("Bar query source exceeds64MiB admission");}
            for(int i=0;i<parsed.Charts.Length;i++){
                ct.ThrowIfCancellationRequested();var chart=parsed.Charts[i];if(!sources.TryGetValue((timeline,chart.EntityIndex),out var path)||path!=chart.EntityPath||!settings.TryGetValue((view,chart.EntityIndex),out var style))throw new InvalidDataException("Bar query source is outside prepared view membership");
                var clearReader=await Reader(timeline,chart.EntityIndex,"RerunXR:effective_clear","bool",ct).ConfigureAwait(false);var clear=await clearReader.LatestChargedAsync(cursor,ct,Charge).ConfigureAwait(false);
                async Task<NormalizedComponentRow?> Read(string component,string encoding){var reader=await Reader(timeline,chart.EntityIndex,component,encoding,ct).ConfigureAwait(false);var row=await reader.LatestChargedAsync(cursor,ct,Charge).ConfigureAwait(false);return row!=null&&row.Key.Time!=long.MinValue&&clear!=null&&clear.Key.CompareTo(row.Key)>0?null:row;}
                var values=await Read("BarChart:values","f64_tensor").ConfigureAwait(false);var abscissa=await Read("BarChart:abscissa","f64_tensor").ConfigureAwait(false);var widths=await Read("BarChart:widths","f64").ConfigureAwait(false);
                if(values==null||!values.TensorPresent||values.Count!=chart.SourceValueCount)throw new InvalidDataException("Prepared bar vector differs from presented source");
                string row="row_"+values.Key.High.ToString("X16",CultureInfo.InvariantCulture)+values.Key.Low.ToString("x16",CultureInfo.InvariantCulture);
                if(row!=chart.SourceRowId||(values.Key.Time==long.MinValue?(long?)null:values.Key.Time)!=chart.SourceTime)throw new InvalidDataException("Prepared bar vector changed original source provenance");
                int count=Math.Min(values.Count,abscissa?.TensorPresent==true?abscissa.Count:values.Count);if(count!=chart.SourceCount)throw new InvalidDataException("Prepared bar abscissa differs from presented source");
                double[]? overrides=null;var authoredWidths=style["BarChart"]?["widths"];
                if(authoredWidths!=null&&((bool?)style["$bar_chart_override"]==true||widths==null||widths.Count==0)){
                    var items=authoredWidths is JArray array?array:new JArray(authoredWidths);if(items.Count>1000000)throw new InvalidDataException("Bar width override exceeds admission");Charge(checked(items.Count*8));
                    overrides=items.Select(v=>{if(v.Type!=JTokenType.Integer&&v.Type!=JTokenType.Float)throw new InvalidDataException("Invalid bar width override");double n=(double)v;if(double.IsNaN(n)||double.IsInfinity(n))throw new InvalidDataException("Nonfinite bar width override");return n;}).ToArray();
                }
                IEnumerable<LocalBarReducer.Bar> Bars(){for(int n=0;n<count;n++){double width=overrides!=null?(overrides.Length==0?1:overrides[Math.Min(n,overrides.Length-1)]):(widths==null||widths.Count==0?1:widths.Number(Math.Min(n,widths.Count-1)));yield return new LocalBarReducer.Bar((uint)n,abscissa?.TensorPresent==true?abscissa.Number(n):n,width,values.Number(n));}}
                var window=x??chart.XRange;charts[i]!["reduced"]=LocalBarReducer.Reduce(Bars(),count,window[0],window[1],(int)chart.PixelBudget,ct);
            }
            _=BarChartPanel.Parse(view,owner,result);return result;
        }
    }
}
