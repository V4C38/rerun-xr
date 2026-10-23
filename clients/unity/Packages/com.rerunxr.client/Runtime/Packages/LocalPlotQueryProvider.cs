#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    public sealed class LocalPlotFrame
    {
        public uint ViewId { get; }
        public long Start { get; }
        public long End { get; }
        public SeriesData[] Series { get; }
        public JArray Channels { get; }
        public string[] Diagnostics { get; }
        SeriesTile? tile;
        public SeriesTile ToTile()
        {
            if(tile!=null)return tile;
            using var payload=new MemoryStream();using(var writer=new BinaryWriter(payload,System.Text.Encoding.UTF8,true))
            {
                writer.Write(ViewId);writer.Write((uint)Series.Length);
                foreach(var series in Series)
                {
                    bool band=series.BandLow!=null;writer.Write(series.SeriesIndex);writer.Write((uint)series.Times.Length);writer.Write((uint)(6|(band?1:0)));
                    foreach(long time in series.Times)writer.Write(time);
                    void Floats(float[] values){foreach(float value in values)writer.Write(value);}
                    Floats(series.Min);Floats(series.Max);if(band){Floats(series.BandLow!);Floats(series.BandHigh!);}Floats(series.Values!);
                    foreach(bool gap in series.Breaks!)writer.Write((byte)(gap?1:0));
                }
            }
            if(payload.Length>BinaryHeader.MaxPayload)throw new InvalidDataException("Local plot resource exceeds bound");
            byte[] frame=new byte[checked((int)payload.Length+24)];frame[0]=(byte)'S';frame[1]=(byte)'E';frame[2]=(byte)'R';frame[3]=(byte)'S';
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4),1);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20),(uint)payload.Length);
            payload.Position=0;_=payload.Read(frame,24,(int)payload.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(8),ResourceContentId.Compute(frame));
            return tile=new SeriesTile(frame);
        }
        internal LocalPlotFrame(uint view,long start,long end,SeriesData[] series,JArray channels,string[] diagnostics)
        {ViewId=view;Start=start;End=end;Series=series;Channels=channels;Diagnostics=diagnostics;}
    }
    /// <summary>Interactive plot windows over original normalized components. No geometry seek or socket.
    /// Registry updates are transactional and row/result allocations share one bounded query arena.</summary>
    public sealed class LocalPlotQueryProvider
    {
        sealed class Source { internal string Timeline="",Path="",Kind="";internal uint Entity;internal byte[] Rgba=Array.Empty<byte>(); }
        readonly IPackageStore store;
        readonly Source[] sources;
        readonly Dictionary<(string,uint,string),uint> streams=new Dictionary<(string,uint,string),uint>();
        readonly Dictionary<string,TimelineRange> bounds=new Dictionary<string,TimelineRange>();
        readonly SemaphoreSlim worker=new SemaphoreSlim(1,1);
        Dictionary<(uint,uint,string,string),uint> registry=new Dictionary<(uint,uint,string,string),uint>();
        uint next;
        long registryBytes;
        static long RegistryCost(string key)=>checked(System.Text.Encoding.UTF8.GetByteCount(key)*2L+512);
        LocalPlotQueryProvider(IPackageStore store,JObject catalogue)
        {
            this.store=store;
            if(PackageManifest.UInt(catalogue["schema"])!=1)throw new InvalidDataException("Unsupported plot catalogue");
            var list=new List<Source>();var seen=new HashSet<(string,uint,string)>();
            foreach(var row in PackageManifest.Array(catalogue["sources"]))
            {
                var source=new Source{Timeline=PackageManifest.Text(row["timeline"],4096),Entity=PackageManifest.UInt(row["entity_idx"]),Path=PackageManifest.Text(row["entity_path"],4096),Kind=PackageManifest.Text(row["kind"],32)};
                var rgba=PackageManifest.Array(row["default_rgba"]);
                if(rgba.Count!=4||!(source.Kind=="scalars"||source.Kind=="measurements"||source.Kind=="points")||!store.Manifest.Timelines.Contains(source.Timeline)||!seen.Add((source.Timeline,source.Entity,source.Kind)))throw new InvalidDataException("Invalid plot source catalogue");
                source.Rgba=rgba.Select(c=>{uint value=PackageManifest.UInt(c);if(value>255)throw new InvalidDataException("Invalid plot source color");return (byte)value;}).ToArray();list.Add(source);
            }
            sources=list.ToArray();
            foreach(var row in PackageManifest.Array(catalogue["streams"]))
            {
                var key=(PackageManifest.Text(row["timeline"],4096),PackageManifest.UInt(row["entity_idx"]),PackageManifest.Text(row["component"],4096));
                uint file=PackageManifest.UInt(row["directory_file"]);
                if(streams.Count>=16384||!store.Manifest.Files.ContainsKey(file)||streams.ContainsKey(key)||!sources.Any(s=>s.Timeline==key.Item1&&s.Entity==key.Item2))throw new InvalidDataException("Invalid plot component catalogue");
                streams.Add(key,file);
            }
        }
        public static Task<LocalPlotQueryProvider> OpenAsync(IPackageStore store,CancellationToken cancellation,JArray? seedChannels=null)
            =>Task.Run(()=>OpenCore(store,cancellation,seedChannels),cancellation);
        static async Task<LocalPlotQueryProvider> OpenCore(IPackageStore store,CancellationToken cancellation,JArray? seedChannels)
        {
            var file=store.Manifest.Files.Values.SingleOrDefault(f=>f.Path=="queries/plots.json")??throw new InvalidDataException("Recording has no normalized plot queries");
            if(file.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Plot catalogue exceeds bound");
            var provider=new LocalPlotQueryProvider(store,PackageManifest.ParseObject(await store.ReadAsync(file.Id,0,(int)file.Length,cancellation).ConfigureAwait(false)));
            for(int i=0;i<store.Manifest.Timelines.Count;i++)
            {
                string name=store.Manifest.Timelines[i],path="timelines/"+i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture)+"/directory.json";
                var directory=store.Manifest.Files.Values.Single(f=>f.Path==path);
                var reader=await PackageTimelineReader.OpenAsync(store,directory.Id,cancellation).ConfigureAwait(false);
                if(reader.TimelineId!=name)throw new InvalidDataException("Plot timeline identity mismatch");provider.bounds.Add(name,reader.Bounds);
            }
            if(seedChannels!=null)provider.Seed(seedChannels);
            return provider;
        }
        static string StyleKey(JObject style)
        {
            var key=(JObject)style.DeepClone();
            key["width"]=BitConverter.SingleToInt32Bits((float)style["width"]!);
            key["marker_size"]=BitConverter.SingleToInt32Bits((float)style["marker_size"]!);
            return new JObject(key.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal).Select(p=>new JProperty(p.Name,p.Value.DeepClone()))).ToString(Formatting.None);
        }
        void Seed(JArray channels)
        {
            if(channels.Count>65536)throw new InvalidDataException("Too many seeded plot styles");
            var assigned=new HashSet<uint>();
            foreach(var channel in channels)
            {
                _=PlotChannelStyle.Read(new JArray(channel.DeepClone()));
                uint entity=PackageManifest.UInt(channel["entity_idx"]),column=PackageManifest.UInt(channel["column"]),id=PackageManifest.UInt(channel["series_idx"]);
                string kind=PackageManifest.Text(channel["source_kind"],32);
                if(!sources.Any(s=>s.Entity==entity&&s.Kind==kind))throw new InvalidDataException("Plot seed has no exported source");
                var style=channel["style"] as JObject??throw new InvalidDataException("Missing plot seed style");
                var key=(entity,column,kind,StyleKey(style));
                if(registry.TryGetValue(key,out uint previous)){if(previous!=id)throw new InvalidDataException("Conflicting seeded plot identity");continue;}
                if(!assigned.Add(id))throw new InvalidDataException("Duplicate seeded plot identity");
                uint offset=uint.MaxValue-id;if(offset>=65536)throw new InvalidDataException("Invalid seeded plot identity");
                registryBytes=checked(registryBytes+RegistryCost(key.Item4));
                if(registryBytes>16L*1024*1024)throw new InvalidDataException("Plot style registry exceeds metadata admission");
                registry.Add(key,id);next=Math.Max(next,offset+1);
            }
        }
        static NormalizedComponentRow? At(IReadOnlyList<NormalizedComponentRow> rows,ComponentRowKey at,int column,IReadOnlyList<NormalizedComponentRow> clears)
        {
            int low=0,high=rows.Count;
            while(low<high){int middle=low+(high-low)/2;if(rows[middle].Key.CompareTo(at)<=0)low=middle+1;else high=middle;}
            if(low==0)return null;var row=rows[low-1];
            if(row.Key.Time!=long.MinValue)
            {
                int c0=0,c1=clears.Count;while(c0<c1){int middle=c0+(c1-c0)/2;if(clears[middle].Key.CompareTo(at)<=0)c0=middle+1;else c1=middle;}
                if(c0!=0&&clears[c0-1].Key.CompareTo(row.Key)>0)return null;
            }
            return row.Count==0?null:row;
        }
        static int Column(NormalizedComponentRow row,int column)=>Math.Min(column,row.Count-1);
        public Task<LocalPlotFrame> QueryAsync(string timeline,IReadOnlyList<uint> entities,long start,long end,uint pixels,uint viewId,CancellationToken cancellation)
        {
            if(entities.Count>64)throw new ArgumentException("Plot sources exceed admission");
            uint[] selection=entities.ToArray();
            return Task.Run(()=>QueryCore(timeline,selection,start,end,pixels,viewId,cancellation),cancellation);
        }
        async Task<LocalPlotFrame> QueryCore(string timeline,IReadOnlyList<uint> entities,long start,long end,uint pixels,uint viewId,CancellationToken cancellation)
        {
            if(!bounds.TryGetValue(timeline,out var range)||start>end||start<range.Start||end>range.End||pixels<1||pixels>4096||entities.Count>64||entities.Distinct().Count()!=entities.Count)throw new ArgumentOutOfRangeException(nameof(start));
            var selected=new List<Source>();
            foreach(uint entity in entities)
            {
                var group=sources.Where(s=>s.Timeline==timeline&&s.Entity==entity).OrderBy(s=>s.Kind=="points"?0:s.Kind=="scalars"?1:2).ToArray();
                if(group.Length==0)throw new InvalidDataException("Plot source was not exported");selected.AddRange(group);
            }
            if(selected.Count>64)throw new InvalidDataException("Plot query exceeds 64 sources");
            await worker.WaitAsync(cancellation).ConfigureAwait(false);
            var loaded=new Dictionary<(uint,bool),IReadOnlyList<NormalizedComponentRow>>();
            try
            {
                var ids=new Dictionary<(uint,uint,string,string),uint>(registry);uint serial=next;long registryCharge=registryBytes;
                var reserved=new HashSet<uint>(selected.Select(s=>s.Entity));var assigned=new HashSet<uint>(ids.Values);
                var channels=new JArray();var output=new List<SeriesData>();var diagnostics=new List<string>();long arena=0;int cells=0,columns=0,outputSamples=0;
                void Charge(int bytes){arena=checked(arena+bytes);if(arena>64L*1024*1024)throw new InvalidDataException("Plot query exceeds 64 MiB admission; narrow the window");}
                void Diagnostic(string message){if(diagnostics.Count>=4096)throw new InvalidDataException("Plot diagnostic limit exceeded");diagnostics.Add(message);}
                uint Id(Source source,int column,JObject style)
                {
                    var key=(source.Entity,(uint)column,source.Kind,StyleKey(style));
                    if(ids.TryGetValue(key,out uint id))return id;
                    if(ids.Count>=65536)throw new InvalidDataException("Plot style registry exceeds session limit");
                    do {id=checked(uint.MaxValue-serial);serial=checked(serial+1);}while(reserved.Contains(id)||assigned.Contains(id));
                    registryCharge=checked(registryCharge+RegistryCost(key.Item4));if(registryCharge>16L*1024*1024)throw new InvalidDataException("Plot style registry exceeds metadata admission");
                    ids.Add(key,id);assigned.Add(id);return id;
                }
                foreach(var source in selected)
                {
                    cancellation.ThrowIfCancellationRequested();
                    async Task<IReadOnlyList<NormalizedComponentRow>> Load(string component,bool bootstrap,string encoding)
                    {
                        if(!streams.TryGetValue((timeline,source.Entity,component),out uint file))throw new InvalidDataException("Missing normalized plot component: "+component);
                        var key=(file,bootstrap);if(loaded.TryGetValue(key,out var cached))return cached;
                        var reader=await PackageComponentReader.OpenAsync(store,file,cancellation).ConfigureAwait(false);
                        if(reader.TimelineId!=timeline||reader.EntityIndex!=source.Entity||reader.Component!=component||reader.Encoding!=encoding)throw new InvalidDataException("Plot component identity mismatch");
                        var rows=await reader.RangeChargedAsync(start,end,bootstrap,cancellation,Charge).ConfigureAwait(false);loaded.Add(key,rows);return rows;
                    }
                    bool measured=source.Kind=="measurements",points=source.Kind=="points";string prefix=measured?"Measurements":points?"SeriesPoints":"SeriesLines";
                    var raw=await Load(measured?"Measurements:values":"Scalars:scalars",false,"f64").ConfigureAwait(false);
                    if(raw.Any(r=>r.Key.Time==long.MinValue))Diagnostic(source.Path+": statically logged plot values have no temporal dimension");
                    var data=raw.Where(r=>r.Key.Time!=long.MinValue).ToArray();int count=data.FirstOrDefault(r=>r.Count!=0)?.Count??0;
                    columns=checked(columns+count);if(count>64||columns>64)throw new InvalidDataException("Plot exceeds64 authored channels");if(count==0){Array.Clear(data,0,data.Length);continue;}
                    cells=checked(cells+data.Sum(r=>r.Count));if(cells>1000000)throw new InvalidDataException("Visible plot window exceeds one million scalar cells");
                    Charge(checked(data.Sum(r=>r.Count)*40));
                    if(data.Any(r=>r.Count!=0&&r.Count!=count))Diagnostic(source.Path+": scalar column count varies; missing columns break traces");
                    // Upstream latest-at style bootstrap is suppressed by a pre-window recursive/flat clear.
                    var clear=await Load("RerunXR:effective_clear",true,"bool").ConfigureAwait(false);
                    if(clear.Any(r=>r.Key.Time==long.MinValue||r.Count!=1||r.Number(0)!=1))throw new InvalidDataException("Invalid effective plot clear");
                    var colors=await Load(prefix+":colors",true,"rgba8").ConfigureAwait(false);var widths=await Load(prefix+":widths",true,"f32").ConfigureAwait(false);
                    var names=await Load(prefix+":names",true,"utf8").ConfigureAwait(false);var units=await Load(prefix+":units",true,"utf8").ConfigureAwait(false);
                    var visible=await Load(prefix+":visible_series",true,"bool").ConfigureAwait(false);var interpolation=await Load(prefix+":interpolation_mode",true,"u8").ConfigureAwait(false);
                    var aggregation=await Load(prefix+":aggregation_policy",true,"u8").ConfigureAwait(false);var markers=await Load(prefix+":markers",true,"u8").ConfigureAwait(false);var sizes=await Load(prefix+":marker_sizes",true,"f32").ConfigureAwait(false);
                    var variances=measured?await Load("Measurements:variances",false,"f64").ConfigureAwait(false):Array.Empty<NormalizedComponentRow>();
                    for(int column=0;column<count;column++)
                    {
                        var runs=new List<(JObject Style,List<LocalPlotSample> Samples)>();ComponentRowKey? previous=null;
                        foreach(var row in data)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            NormalizedComponentRow? Value(IReadOnlyList<NormalizedComponentRow> values,int col)=>At(values,row.Key,col,clear);
                            double Number(IReadOnlyList<NormalizedComponentRow> values,double fallback,int col){var value=Value(values,col);return value==null?fallback:value.Number(Column(value,col));}
                            string Text(IReadOnlyList<NormalizedComponentRow> values,string fallback){var value=Value(values,column);return value==null?fallback:value.Text(Column(value,column));}
                            var color=Value(colors,column);byte[] rgba=color==null?source.Rgba:color.Bytes.Skip(4+Column(color,column)*4).Take(4).ToArray();
                            float width=(float)Number(widths,1,column),size=(float)Number(sizes,3,column);int marker=(int)Number(markers,1,column),mode=(int)Number(interpolation,1,0),policy=(int)Number(aggregation,points?1:6,0);
                            string name=Text(names,count==1?source.Path:source.Path+"["+column+"]"),unit=Text(units,"");
                            if(System.Text.Encoding.UTF8.GetByteCount(name)>4096||System.Text.Encoding.UTF8.GetByteCount(unit)>256||float.IsNaN(width)||float.IsInfinity(width)||width<0||float.IsNaN(size)||float.IsInfinity(size)||size<0||marker<1||marker>10||mode<1||mode>4||policy<1||policy>6)throw new InvalidDataException("Invalid source plot style");
                            var style=new JObject{{"name",name},{"unit",unit},{"rgba",new JArray(rgba.Select(b=>(int)b))},{"width",width},{"visible",Number(visible,1,column)!=0},{"marker",marker},{"marker_size",size},{"interpolation",mode},{"aggregation",points?1:policy},{"points",points}};
                            bool changed=runs.Count==0||!JToken.DeepEquals(runs[runs.Count-1].Style,style);
                            bool crossed=previous.HasValue&&clear.Any(c=>c.Key.CompareTo(row.Key)<=0&&c.Key.CompareTo(previous.Value)>0);
                            var varianceRow=Value(variances,column);double? variance=varianceRow==null?null:varianceRow.Number(Column(varianceRow,column));
                            if(variance.HasValue&&(double.IsNaN(variance.Value)||double.IsInfinity(variance.Value)||variance.Value<0))Diagnostic(source.Path+"["+column+"]: invalid variance at"+row.Key.Time+"; uncertainty omitted");
                            if(changed){if(runs.Count>=1024)throw new InvalidDataException("Too many plot style changes in visible window");Charge(2048+System.Text.Encoding.UTF8.GetByteCount(name)+System.Text.Encoding.UTF8.GetByteCount(unit));runs.Add((style,new List<LocalPlotSample>()));}
                            runs[runs.Count-1].Samples.Add(new LocalPlotSample(row.Key.Time,column<row.Count?row.Number(column):double.NaN,variance,changed||crossed));previous=row.Key;
                        }
                        var merged=new SortedDictionary<uint,(JObject Style,List<LocalPlotSample> Samples)>();
                        foreach(var run in runs)
                        {
                            uint id=Id(source,column,run.Style);if(!merged.TryGetValue(id,out var entry)){entry=(run.Style,run.Samples);merged.Add(id,entry);}else entry.Samples.AddRange(run.Samples);
                        }
                        foreach(var pair in merged)
                        {
                            var result=LocalPlotReducer.Reduce(pair.Key,pair.Value.Samples,start,end,pixels,(PlotAggregation)(int)pair.Value.Style["aggregation"]!);
                            outputSamples=checked(outputSamples+result.Times.Length);if(outputSamples>65536||output.Count>=1024)throw new InvalidDataException("Plot output/metadata limit exceeded; narrow visible window");Charge(checked(result.Times.Length*96+512));output.Add(result);
                            channels.Add(new JObject{{"series_idx",pair.Key},{"entity_idx",source.Entity},{"entity_path",source.Path},{"column",column},{"source_kind",source.Kind},{"style",pair.Value.Style},{"source_count",pair.Value.Samples.Count},{"delivered_count",result.Times.Length}});
                        }
                    }
                    Array.Clear(data,0,data.Length);
                    clear=colors=widths=names=units=visible=interpolation=aggregation=markers=sizes=variances=Array.Empty<NormalizedComponentRow>();
                }
                _=PlotChannelStyle.Read(channels);cancellation.ThrowIfCancellationRequested();
                var frame=new LocalPlotFrame(viewId,start,end,output.ToArray(),channels,diagnostics.ToArray());
                _=frame.ToTile();cancellation.ThrowIfCancellationRequested();registry=ids;next=serial;registryBytes=registryCharge;return frame;
            }
            finally {loaded.Clear();worker.Release();}
        }
    }
}
