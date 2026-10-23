#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    public sealed class LocalLogFrame
    {
        public JObject Data {get;}
        public RecordedLogPage Page {get;}
        internal LocalLogFrame(JObject data,uint view,ulong request)
        {Data=data;var message=(JObject)data.DeepClone();message["view_id"]=view;message["request_id"]=request;Page=RecordedLogPage.Read(message);}
    }
    /// <summary>Original-source keyset log pages and clear-aware documents. Text bodies stream one row at a time.</summary>
    public sealed class LocalTextQueryProvider
    {
        sealed class Source {internal string Timeline="",Path="",Kind="";internal uint Entity;}
        sealed class Entry
        {
            internal ComponentRowKey Key;internal uint Entity;internal string Path="",Text="",Level="";
            internal byte[]? Rgba;internal bool Truncated;internal int Cost;
            internal JObject Json()=>new JObject{["t"]=Key.Time,["row_id"]="row_"+Key.High.ToString("X16",CultureInfo.InvariantCulture)+Key.Low.ToString("x16",CultureInfo.InvariantCulture),["entity_idx"]=Entity,["entity_path"]=Path,["text"]=Text,["level"]=Level,["rgba"]=Rgba==null?JValue.CreateNull():new JArray(Rgba.Select(c=>(int)c)),["truncated"]=Truncated};
        }
        static readonly IComparer<Entry> order=Comparer<Entry>.Create((a,b)=>{int c=a.Key.CompareTo(b.Key);return c==0?a.Entity.CompareTo(b.Entity):c;});
        readonly IPackageStore store;readonly Source[] sources;readonly LocalTextCaseTable casing;
        readonly Dictionary<(string,uint,string),(uint File,string Encoding)> streams=new Dictionary<(string,uint,string),(uint,string)>();
        readonly Dictionary<string,TimelineRange> bounds=new Dictionary<string,TimelineRange>();
        readonly SemaphoreSlim worker=new SemaphoreSlim(1,1);
        LocalTextQueryProvider(IPackageStore store,JObject catalogue,LocalTextCaseTable casing)
        {
            this.store=store;this.casing=casing;
            if(PackageManifest.UInt(catalogue["schema"])!=1)throw new InvalidDataException("Unsupported text catalogue");
            var rows=PackageManifest.Array(catalogue["sources"]);if(rows.Count>8192)throw new InvalidDataException("Text sources exceed admission");
            var selected=new List<Source>();var seen=new HashSet<(string,uint,string)>();
            foreach(var row in rows)
            {
                var source=new Source{Timeline=PackageManifest.Text(row["timeline"],4096),Entity=PackageManifest.UInt(row["entity_idx"]),Path=PackageManifest.Text(row["entity_path"],4096),Kind=PackageManifest.Text(row["kind"],32)};
                if(!store.Manifest.Timelines.Contains(source.Timeline)||(source.Kind!="logs"&&source.Kind!="documents")||!seen.Add((source.Timeline,source.Entity,source.Kind)))throw new InvalidDataException("Invalid text source catalogue");
                selected.Add(source);
            }
            sources=selected.ToArray();rows=PackageManifest.Array(catalogue["streams"]);
            if(rows.Count>16384)throw new InvalidDataException("Text streams exceed admission");
            foreach(var row in rows)
            {
                var key=(PackageManifest.Text(row["timeline"],4096),PackageManifest.UInt(row["entity_idx"]),PackageManifest.Text(row["component"],4096));
                uint file=PackageManifest.UInt(row["directory_file"]);string encoding=PackageManifest.Text(row["encoding"],16);
                if(streams.ContainsKey(key)||!store.Manifest.Files.ContainsKey(file)||!sources.Any(s=>s.Timeline==key.Item1&&s.Entity==key.Item2))throw new InvalidDataException("Invalid text stream catalogue");
                streams.Add(key,(file,encoding));
            }
        }
        static async Task<JObject> ReadJson(IPackageStore store,string path,CancellationToken cancellation)
        {
            var file=store.Manifest.Files.Values.SingleOrDefault(f=>f.Path==path)??throw new InvalidDataException("Missing prepared text metadata: "+path);
            if(file.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Text metadata exceeds admission");
            return PackageManifest.ParseObject(await store.ReadAsync(file.Id,0,(int)file.Length,cancellation).ConfigureAwait(false));
        }
        public static Task<LocalTextQueryProvider> OpenAsync(IPackageStore store,CancellationToken cancellation)
            =>Task.Run(()=>OpenCore(store,cancellation),cancellation);
        static async Task<LocalTextQueryProvider> OpenCore(IPackageStore store,CancellationToken cancellation)
        {
            if(!store.Manifest.RequiredFeatures.Contains("text_rows_v1"))throw new InvalidDataException("Recording has no prepared text queries");
            var catalogue=await ReadJson(store,"queries/texts.json",cancellation).ConfigureAwait(false);
            var casing=new LocalTextCaseTable(await ReadJson(store,"queries/text-case.json",cancellation).ConfigureAwait(false));
            var provider=new LocalTextQueryProvider(store,catalogue,casing);
            var recording=await ReadJson(store,"metadata/recording.json",cancellation).ConfigureAwait(false);
            var original=new Dictionary<uint,string>();
            foreach(var row in PackageManifest.Array(recording["entities"]))
            {uint id=PackageManifest.UInt(row["entity_idx"]);if(original.ContainsKey(id))throw new InvalidDataException("Duplicate original source identity");original.Add(id,PackageManifest.Text(row["path"],4096));}
            foreach(var source in provider.sources)if(!original.TryGetValue(source.Entity,out var path)||path!=source.Path)throw new InvalidDataException("Text catalogue changed an original source path");
            for(int i=0;i<store.Manifest.Timelines.Count;i++)
            {
                string name=store.Manifest.Timelines[i],path="timelines/"+i.ToString("D4",CultureInfo.InvariantCulture)+"/directory.json";
                var file=store.Manifest.Files.Values.Single(f=>f.Path==path);var reader=await PackageTimelineReader.OpenAsync(store,file.Id,cancellation).ConfigureAwait(false);
                if(reader.TimelineId!=name)throw new InvalidDataException("Text timeline identity mismatch");provider.bounds.Add(name,reader.Bounds);
            }
            return provider;
        }
        public async Task VerifyCatalogueAsync(CancellationToken cancellation)
        {
            foreach(var source in sources)
            {
                _=await Reader(source.Timeline,source.Entity,"RerunXR:effective_clear","bool",cancellation).ConfigureAwait(false);
                if(source.Kind=="logs")
                {
                    _=await Reader(source.Timeline,source.Entity,"TextLog:text","utf8_text",cancellation).ConfigureAwait(false);
                    _=await Reader(source.Timeline,source.Entity,"TextLog:level","utf8",cancellation).ConfigureAwait(false);
                    _=await Reader(source.Timeline,source.Entity,"TextLog:color","rgba8",cancellation).ConfigureAwait(false);
                }
                else
                {
                    _=await Reader(source.Timeline,source.Entity,"TextDocument:text","utf8_text",cancellation).ConfigureAwait(false);
                    _=await Reader(source.Timeline,source.Entity,"TextDocument:media_type","utf8",cancellation).ConfigureAwait(false);
                }
            }
        }
        async Task<PackageComponentReader> Reader(string timeline,uint entity,string component,string encoding,CancellationToken cancellation)
        {
            if(!streams.TryGetValue((timeline,entity,component),out var stream)||stream.Encoding!=encoding)throw new InvalidDataException("Missing prepared text component: "+component);
            var reader=await PackageComponentReader.OpenAsync(store,stream.File,cancellation).ConfigureAwait(false);
            if(reader.TimelineId!=timeline||reader.EntityIndex!=entity||reader.Component!=component||reader.Encoding!=encoding)throw new InvalidDataException("Text component identity mismatch");
            return reader;
        }
        public uint[] ResolveLogEntities(string timeline,IReadOnlyList<string> paths)
        {
            if(paths.Count>256||paths.Distinct(StringComparer.Ordinal).Count()!=paths.Count)throw new ArgumentException("Invalid log source paths");
            return paths.Select(path=>sources.SingleOrDefault(s=>s.Timeline==timeline&&s.Kind=="logs"&&s.Path==path)?.Entity??throw new ArgumentException("Unknown prepared log source path")).ToArray();
        }
        Source[] Select(string timeline,IReadOnlyList<uint> entities,string kind,int maximum)
        {
            if(!bounds.ContainsKey(timeline)||entities.Count>maximum||entities.Distinct().Count()!=entities.Count)throw new ArgumentException("Invalid text source selection");
            return entities.Select(id=>sources.SingleOrDefault(s=>s.Timeline==timeline&&s.Entity==id&&s.Kind==kind)??throw new ArgumentException("Unknown prepared text source")).ToArray();
        }
        static NormalizedComponentRow? At(IReadOnlyList<NormalizedComponentRow> rows,ComponentRowKey key,IReadOnlyList<NormalizedComponentRow> clears)
        {
            int lo=0,hi=rows.Count;while(lo<hi){int mid=lo+(hi-lo)/2;if(rows[mid].Key.CompareTo(key)<=0)lo=mid+1;else hi=mid;}
            if(lo==0)return null;var row=rows[lo-1];if(row.Count==0)return null;
            if(row.Key.Time!=long.MinValue)
            {
                int a=0,b=clears.Count;while(a<b){int mid=a+(b-a)/2;if(clears[mid].Key.CompareTo(key)<=0)a=mid+1;else b=mid;}
                if(a!=0&&clears[a-1].Key.CompareTo(row.Key)>0)return null;
            }
            return row;
        }
        static string Bounded(ReadOnlyMemory<byte> bytes,int maximum)
        {
            int end=Math.Min(bytes.Length,maximum);var span=bytes.Span;
            if(end<bytes.Length)while(end>0&&(span[end]&0xc0)==0x80)end--;
            return Encoding.UTF8.GetString(span.Slice(0,end));
        }
        static Entry? Token(JObject? value,IReadOnlyList<uint> entities)
        {
            if(value==null)return null;uint entity=PanelJson.UInt(value["entity_idx"]);
            string id=PanelJson.Text(value["row_id"],128);if(id.StartsWith("row_",StringComparison.Ordinal))id=id.Substring(4);
            if(!entities.Contains(entity)||id.Length!=32||id.Any(c=>!Uri.IsHexDigit(c)))throw new ArgumentException("Invalid original log page token");
            return new Entry{Entity=entity,Key=new ComponentRowKey(PanelJson.Long(value["t"]),ulong.Parse(id.Substring(0,16),NumberStyles.HexNumber,CultureInfo.InvariantCulture),ulong.Parse(id.Substring(16),NumberStyles.HexNumber,CultureInfo.InvariantCulture))};
        }
        public Task<LocalLogFrame> QueryLogsAsync(string timeline,IReadOnlyList<uint> entities,long start,long end,long cursor,int limit,IReadOnlyList<string> levels,string search,IReadOnlyList<string> paths,JObject? before,JObject? after,uint view,ulong request,CancellationToken cancellation)
        {
            if(entities.Count>256||levels.Count>32||paths.Count>256||search==null||search.Length>256||levels.Any(s=>s==null||s.Length>64)||paths.Any(p=>p==null||p.Length>4096))throw new ArgumentException("Text request exceeds input admission");
            uint[] selected=entities.ToArray();string[] severity=levels.ToArray(),selectedPaths=paths.ToArray();var older=(JObject?)before?.DeepClone();var newer=(JObject?)after?.DeepClone();
            return Task.Run(()=>Logs(timeline,selected,start,end,cursor,limit,severity,search,selectedPaths,older,newer,view,request,cancellation),cancellation);
        }
        async Task<LocalLogFrame> Logs(string timeline,uint[] entities,long start,long end,long cursor,int limit,string[] levels,string search,string[] paths,JObject? before,JObject? after,uint view,ulong request,CancellationToken cancellation)
        {
            var selected=Select(timeline,entities,"logs",256);var range=bounds[timeline];
            if(start>end||start<range.Start||end>range.End||cursor<start||cursor>end||limit<1||limit>256||levels.Length>32||paths.Length>256||before!=null&&after!=null)throw new ArgumentException("Invalid local log page request");
            var severity=new HashSet<string>(levels.Select(casing.UppercaseSeverity),StringComparer.Ordinal);
            if(severity.Count!=levels.Length)throw new ArgumentException("Duplicate log severity filter");
            byte[] needle=Encoding.UTF8.GetBytes(casing.LowercaseFilter(search));var selectedPaths=new HashSet<string>(paths,StringComparer.Ordinal);
            var beforeToken=Token(before,entities);var afterToken=Token(after,entities);
            await worker.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                long styleBytes=0,sourceBytes=0;int sourceCount=0,matched=0,below=0;
                var left=new SortedSet<Entry>(order);var right=new SortedSet<Entry>(order);
                void Charge(int bytes){styleBytes=checked(styleBytes+bytes);if(styleBytes>32L*1024*1024)throw new InvalidDataException("Log styles exceed32MiB; narrow the window");}
                foreach(var source in selected)
                {
                    cancellation.ThrowIfCancellationRequested();if(selectedPaths.Count!=0&&!selectedPaths.Contains(source.Path))continue;
                    var clearReader=await Reader(timeline,source.Entity,"RerunXR:effective_clear","bool",cancellation).ConfigureAwait(false);
                    var clears=await clearReader.RangeChargedAsync(start,end,true,cancellation,Charge).ConfigureAwait(false);
                    var levelReader=await Reader(timeline,source.Entity,"TextLog:level","utf8",cancellation).ConfigureAwait(false);
                    var sourceLevels=await levelReader.RangeChargedAsync(start,end,true,cancellation,Charge).ConfigureAwait(false);
                    var colorReader=await Reader(timeline,source.Entity,"TextLog:color","rgba8",cancellation).ConfigureAwait(false);
                    var colors=await colorReader.RangeChargedAsync(start,end,true,cancellation,Charge).ConfigureAwait(false);
                    var body=await Reader(timeline,source.Entity,"TextLog:text","utf8_text",cancellation).ConfigureAwait(false);
                    await body.VisitRangeAsync(start,end,false,row=>
                    {
                        cancellation.ThrowIfCancellationRequested();if(row.Key.Time==long.MinValue||row.Count==0)return;
                        if(row.Count!=2)throw new InvalidDataException("Log row lacks original/search text pair");
                        sourceCount++;var original=row.Utf8Bytes(0);sourceBytes=checked(sourceBytes+original.Length);
                        if(sourceCount>100000||sourceBytes>32L*1024*1024)throw new InvalidDataException("Log source exceeds100000rows/32MiB; narrow the window");
                        var level=At(sourceLevels,row.Key,clears);string label=level==null?"INFO":level.Text(0);
                        if(PanelJson.Utf8Size(label)>64)throw new InvalidDataException("Oversized prepared log severity");
                        if(severity.Count!=0&&!severity.Contains(label)||needle.Length!=0&&row.Utf8Bytes(1).Span.IndexOf(needle)<0)return;
                        matched++;var candidate=new Entry{Key=row.Key,Entity=source.Entity};SortedSet<Entry> target;bool keepLargest;
                        if(beforeToken!=null){if(order.Compare(candidate,beforeToken)>=0)return;below++;target=left;keepLargest=true;}
                        else if(afterToken!=null){if(order.Compare(candidate,afterToken)<=0){below++;return;}target=right;keepLargest=false;}
                        else if(row.Key.Time<=cursor){below++;target=left;keepLargest=true;}else{target=right;keepLargest=false;}
                        if(target.Count==limit&&(keepLargest?order.Compare(candidate,target.Min!)<=0:order.Compare(candidate,target.Max!)>=0))return;
                        candidate.Path=source.Path;candidate.Text=Bounded(original,16*1024);candidate.Level=label;candidate.Truncated=original.Length>16*1024;
                        var color=At(colors,row.Key,clears);if(color!=null)candidate.Rgba=color.Bytes.Skip(4).Take(4).ToArray();
                        candidate.Cost=checked(PanelJson.Utf8Size(candidate.Text)+PanelJson.Utf8Size(candidate.Path)+PanelJson.Utf8Size(label)+128);
                        target.Add(candidate);if(target.Count>limit)target.Remove(keepLargest?target.Min!:target.Max!);
                    },cancellation).ConfigureAwait(false);
                }
                int begin;Entry[] candidates;
                if(beforeToken!=null){begin=Math.Max(0,below-limit);candidates=left.ToArray();}
                else if(afterToken!=null){begin=below;candidates=right.ToArray();}
                else
                {
                    begin=Math.Min(Math.Max(0,below-limit/2),Math.Max(0,matched-limit));
                    candidates=left.Concat(right).Skip(begin-(below-left.Count)).Take(limit).ToArray();
                }
                var output=new JArray();int bytes=0,truncated=0;
                foreach(var row in candidates){cancellation.ThrowIfCancellationRequested();if(row.Cost>1024*1024-bytes)break;bytes+=row.Cost;output.Add(row.Json());if(row.Truncated)truncated++;}
                return new LocalLogFrame(new JObject{["rows"]=output,["has_before"]=begin>0,["has_after"]=begin+output.Count<matched,["source_count"]=sourceCount,["truncated_rows"]=truncated},view,request);
            }
            finally{worker.Release();}
        }
        public Task<JArray> QueryDocumentsAsync(string timeline,IReadOnlyList<uint> entities,long cursor,CancellationToken cancellation)
        {if(entities.Count>64)throw new ArgumentException("Document sources exceed admission");uint[] selected=entities.ToArray();return Task.Run(()=>Documents(timeline,selected,cursor,cancellation),cancellation);}
        async Task<JArray> Documents(string timeline,uint[] entities,long cursor,CancellationToken cancellation)
        {
            var selected=Select(timeline,entities,"documents",64);var range=bounds[timeline];
            if(cursor<range.Start||cursor>range.End)throw new ArgumentOutOfRangeException(nameof(cursor));
            await worker.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                var output=new JArray();int total=0;long retained=0;
                foreach(var source in selected)
                {
                    cancellation.ThrowIfCancellationRequested();long bytes=0;
                    void Charge(int count){bytes=checked(bytes+count);if(bytes>16L*1024*1024)throw new InvalidDataException("Document query exceeds row admission");}
                    var clearReader=await Reader(timeline,source.Entity,"RerunXR:effective_clear","bool",cancellation).ConfigureAwait(false);
                    var clears=await clearReader.RangeChargedAsync(cursor,cursor,true,cancellation,Charge).ConfigureAwait(false);
                    var textReader=await Reader(timeline,source.Entity,"TextDocument:text","utf8_text",cancellation).ConfigureAwait(false);
                    var texts=await textReader.RangeChargedAsync(cursor,cursor,true,cancellation,Charge).ConfigureAwait(false);
                    var key=new ComponentRowKey(cursor,ulong.MaxValue,ulong.MaxValue);var text=At(texts,key,clears);if(text==null)continue;
                    if(text.Count!=1)throw new InvalidDataException("Invalid normalized document body");
                    var mediaReader=await Reader(timeline,source.Entity,"TextDocument:media_type","utf8",cancellation).ConfigureAwait(false);
                    var media=await mediaReader.RangeChargedAsync(cursor,cursor,true,cancellation,Charge).ConfigureAwait(false);
                    string mediaType=At(media,key,clears)?.Text(0)??"text/plain";
                    if(PanelJson.Utf8Size(mediaType)>256)throw new InvalidDataException("Oversized document media type");
                    var body=text.Utf8Bytes(0);string display=Bounded(body,256*1024);total=checked(total+PanelJson.Utf8Size(display));
                    if(total>1024*1024)throw new InvalidDataException("Visible documents exceed1MiB");
                    retained=checked(retained+display.Length*2L+source.Path.Length*2L+mediaType.Length*2L+256);
                    if(retained>4L*1024*1024)throw new InvalidDataException("Document results exceed memory admission");
                    output.Add(new JObject{["entity_idx"]=source.Entity,["entity_path"]=source.Path,["text"]=display,["media_type"]=mediaType,["truncated"]=body.Length>256*1024,["sample_time"]=text.Key.Time==long.MinValue?JValue.CreateNull():new JValue(text.Key.Time)});
                }
                cancellation.ThrowIfCancellationRequested();return output;
            }
            finally{worker.Release();}
        }
    }
}
