#nullable enable
using System;
using System.Buffers.Binary;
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
    public readonly struct ComponentRowKey : IComparable<ComponentRowKey>
    {
        public long Time { get; }
        public ulong High { get; }
        public ulong Low { get; }
        public ComponentRowKey(long time, ulong high, ulong low) { Time=time; High=high; Low=low; }
        public int CompareTo(ComponentRowKey other) { int result=Time.CompareTo(other.Time);if(result!=0)return result;result=High.CompareTo(other.High);return result!=0?result:Low.CompareTo(other.Low); }
        internal static ComponentRowKey Read(JToken token)
        {
            string time=PackageManifest.Text(token["time"],21), id=PackageManifest.Text(token["row_id"],32);
            if(id.Length!=32||id.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f'))||!long.TryParse(time,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long t))throw new InvalidDataException("Invalid original component row key");
            return new ComponentRowKey(t,ulong.Parse(id.Substring(0,16),NumberStyles.HexNumber,CultureInfo.InvariantCulture),ulong.Parse(id.Substring(16),NumberStyles.HexNumber,CultureInfo.InvariantCulture));
        }
    }
    public sealed class NormalizedComponentRow
    {
        public ComponentRowKey Key { get; }
        public byte[] Bytes { get; }
        public int Count { get; }
        public string Encoding { get; }
        internal NormalizedComponentRow(ComponentRowKey key, byte[] bytes, string encoding)
        { Key=key;Bytes=bytes;Encoding=encoding;Count=Validate(bytes,encoding); }
        internal static int Validate(byte[] bytes,string encoding)
        {
            if(bytes.Length<4||bytes.Length>8*1024*1024)throw new InvalidDataException("Invalid normalized component row length");
            uint count=BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            if(count>1000000)throw new InvalidDataException("Component row exceeds cell admission");
            if(encoding=="f64_tensor"){
                if(bytes.Length!=8+(long)count*8)throw new InvalidDataException("Tensor component vector length mismatch");
                uint present=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
                if(present>1||present==0&&count!=0)throw new InvalidDataException("Invalid tensor component presence");
                return (int)count;
            }
            int width=encoding switch {"f64"=>8,"f32" or "u32" or "rgba8"=>4,"u8" or "bool"=>1,"utf8" or "utf8_text"=>0,_=>throw new InvalidDataException("Unsupported component encoding")};
            if(width!=0)
            {
                if(bytes.Length!=4+(long)count*width)throw new InvalidDataException("Component vector length mismatch");
                if(encoding=="bool"&&bytes.Skip(4).Any(b=>b>1))throw new InvalidDataException("Invalid normalized boolean");
            }
            else
            {
                var utf8=new UTF8Encoding(false,true);int cursor=4;
                for(uint i=0;i<count;i++)
                {
                    if(cursor>bytes.Length-4)throw new InvalidDataException("Truncated component string");
                    uint length=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor));cursor+=4;
                    if(length>(encoding=="utf8"?4096:8*1024*1024-8)||length>bytes.Length-cursor)throw new InvalidDataException("Component string exceeds bound");
                    try { _=utf8.GetCharCount(bytes,cursor,(int)length); }catch(DecoderFallbackException error){throw new InvalidDataException("Invalid component UTF8",error);}
                    cursor+=(int)length;
                }
                if(cursor!=bytes.Length)throw new InvalidDataException("Trailing component string data");
            }
            return (int)count;
        }
        public ReadOnlyMemory<byte> Utf8Bytes(int column)
        {
            if(Encoding!="utf8"&&Encoding!="utf8_text")throw new InvalidOperationException("Component is not text");
            if(column<0||column>=Count)throw new ArgumentOutOfRangeException(nameof(column));
            int cursor=4;
            for(int i=0;i<=column;i++)
            {
                int length=(int)BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(cursor));cursor+=4;
                if(i==column)return Bytes.AsMemory(cursor,length);
                cursor+=length;
            }
            throw new InvalidDataException("Missing normalized string");
        }
        public string Text(int column)=>System.Text.Encoding.UTF8.GetString(Utf8Bytes(column).Span);
        public bool TensorPresent=>Encoding=="f64_tensor"?BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(4))==1:throw new InvalidOperationException("Component is not a tensor vector");
        public double Number(int column)
        {
            if(column<0||column>=Count)throw new ArgumentOutOfRangeException(nameof(column));
            return Encoding switch {
                "f64_tensor"=>BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(8+column*8))),
                "f64"=>BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Bytes.AsSpan(4+column*8))),
                "f32"=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(4+column*4))),
                "u32"=>BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(4+column*4)),
                "u8" or "bool"=>Bytes[4+column],_=>throw new InvalidOperationException("Component is not numeric")};
        }
    }

    /// <summary>Bounded original component ranges with RowId ties, static rows and latest-at bootstrap.
    /// Query providers interpret component semantics; this reader never coalesces equal timestamps.</summary>
    public sealed class PackageComponentReader
    {
        /// <summary>Query-scoped validated page cache. Two MiB retained leaves two MiB for decoding one page.</summary>
        internal sealed class IndexCache
        {
            readonly Dictionary<(uint,ComponentRowKey,ComponentRowKey,int),object> entries=new Dictionary<(uint,ComponentRowKey,ComponentRowKey,int),object>();long bytes;
            internal object? Get(uint file,ComponentRowKey first,ComponentRowKey last,int count)=>entries.TryGetValue((file,first,last,count),out var value)?value:null;
            internal void Put(uint file,ComponentRowKey first,ComponentRowKey last,int count,object value,long size){if(size>2L*1024*1024)return;if(bytes+size>2L*1024*1024){entries.Clear();bytes=0;}entries[(file,first,last,count)]=value;bytes+=size;}
        }
        IndexCache? queryIndexCache;
        internal void UseIndexCache(IndexCache cache)=>queryIndexCache=cache;
        sealed class Page { public uint File;public ComponentRowKey First,Last;public int Count; }
        readonly struct Record
        {
            internal readonly ComponentRowKey Key;internal readonly uint File;internal readonly int Length;internal readonly ulong Offset;
            internal Record(ReadOnlySpan<byte> bytes)
            {
                Key=new ComponentRowKey(BinaryPrimitives.ReadInt64LittleEndian(bytes),BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(16)),BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(8)));
                File=BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(24));uint length=BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(28));
                if(length<4||length>8*1024*1024)throw new InvalidDataException("Invalid component record length");
                Length=(int)length;Offset=BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(32));
            }
        }
        readonly IPackageStore store;readonly Page[] pages;
        public string TimelineId { get; }
        public uint EntityIndex { get; }
        public string Component { get; }
        public string Encoding { get; }
        public ulong RowCount { get; }
        PackageComponentReader(IPackageStore store,JObject directory)
        {
            this.store=store;TimelineId=PackageManifest.Text(directory["timeline_id"],4096);EntityIndex=PackageManifest.UInt(directory["entity_idx"]);
            Component=PackageManifest.Text(directory["component"],4096);
            if(TimelineId.Length==0||Component.Length==0)throw new InvalidDataException("Invalid normalized component identity");
            Encoding=PackageManifest.Text(directory["encoding"],16);
            if(Encoding=="f64_tensor"&&!store.Manifest.RequiredFeatures.Contains("bar_rows_v1"))throw new InvalidDataException("Tensor-vector query feature was not declared");
            _=NormalizedComponentRow.Validate(new byte[Encoding=="f64_tensor"?8:4],Encoding);
            RowCount=PackageManifest.ULong(directory["row_count"]);
            var result=new List<Page>();ulong count=0;
            foreach(var token in PackageManifest.Array(directory["pages"]))
            {
                uint size=PackageManifest.UInt(token["count"]);
                if(size>PackageIndex.MaximumPageBytes/40)throw new InvalidDataException("Component page count exceeds bound");
                var page=new Page{File=PackageManifest.UInt(token["file_id"]),First=ComponentRowKey.Read(token["first"]!),Last=ComponentRowKey.Read(token["last"]!),Count=checked((int)size)};
                if(size==0||size>PackageIndex.MaximumPageBytes/40||result.Count>=16384||page.First.CompareTo(page.Last)>0||result.Count!=0&&result[result.Count-1].Last.CompareTo(page.First)>=0||!store.Manifest.Files.ContainsKey(page.File))throw new InvalidDataException("Invalid component index pages");
                count=checked(count+size);result.Add(page);
            }
            if(count!=RowCount)throw new InvalidDataException("Component directory count mismatch");pages=result.ToArray();
        }
        public static async Task<PackageComponentReader> OpenAsync(IPackageStore store,uint fileId,CancellationToken cancellation)
        {
            if(!store.Manifest.Files.TryGetValue(fileId,out var file)||file.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Invalid component directory file");
            return new PackageComponentReader(store,PackageManifest.ParseObject(await store.ReadAsync(file.Id,0,(int)file.Length,cancellation).ConfigureAwait(false)));
        }
        async Task<Record[]> ReadIndex(Page page,CancellationToken cancellation)
        {
            if(queryIndexCache?.Get(page.File,page.First,page.Last,page.Count) is Record[] cached)return cached;
            var file=store.Manifest.Files[page.File];
            if(file.Length>PackageIndex.HeaderBytes+PackageIndex.MaximumPageBytes)throw new InvalidDataException("Component index exceeds page bound");
            byte[] bytes=await store.ReadAsync(page.File,0,(int)file.Length,cancellation).ConfigureAwait(false);
            if(PackageIndex.Validate(bytes,PackageIndexKind.ComponentRows)!=page.Count)throw new InvalidDataException("Component page count mismatch");
            var records=new Record[page.Count];
            for(int i=0;i<records.Length;i++)
            {
                var record=new Record(bytes.AsSpan(32+i*40,40));
                if(i!=0&&records[i-1].Key.CompareTo(record.Key)>=0||!store.Manifest.Files.TryGetValue(record.File,out var pack)||record.Offset>(ulong)pack.Length||(ulong)record.Length>(ulong)pack.Length-record.Offset)throw new InvalidDataException("Unordered or out-of-file component row");
                records[i]=record;
            }
            if(records[0].Key.CompareTo(page.First)!=0||records[records.Length-1].Key.CompareTo(page.Last)!=0)throw new InvalidDataException("Component page bounds mismatch");
            queryIndexCache?.Put(page.File,page.First,page.Last,page.Count,records,checked(records.Length*40L+64));
            return records;
        }
        public async Task VerifyAsync(CancellationToken cancellation,Action<NormalizedComponentRow>? inspect=null)
        {
            foreach(var page in pages)
                foreach(var record in await ReadIndex(page,cancellation).ConfigureAwait(false))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var row=new NormalizedComponentRow(record.Key,await store.ReadAsync(record.File,record.Offset,record.Length,cancellation).ConfigureAwait(false),Encoding);inspect?.Invoke(row);
                }
        }
        /// <summary>One source row, with native static precedence and greatest original RowId ties.</summary>
        public Task<NormalizedComponentRow?> LatestAsync(long cursor,CancellationToken cancellation)=>LatestChargedAsync(cursor,cancellation,null);
        internal async Task<NormalizedComponentRow?> LatestChargedAsync(long cursor,CancellationToken cancellation,Action<int>? charge)
        {
            cancellation.ThrowIfCancellationRequested();if(pages.Length==0)return null;
            var key=new ComponentRowKey(pages[0].First.Time==long.MinValue?long.MinValue:cursor,ulong.MaxValue,ulong.MaxValue);
            int lo=0,hi=pages.Length;while(lo<hi){int mid=lo+(hi-lo)/2;if(pages[mid].First.CompareTo(key)<=0)lo=mid+1;else hi=mid;}
            if(lo==0)return null;var rows=await ReadIndex(pages[lo-1],cancellation).ConfigureAwait(false);
            lo=0;hi=rows.Length;while(lo<hi){int mid=lo+(hi-lo)/2;if(rows[mid].Key.CompareTo(key)<=0)lo=mid+1;else hi=mid;}
            if(lo==0)return null;var record=rows[lo-1];charge?.Invoke(checked(record.Length+128));
            var bytes=await store.ReadAsync(record.File,record.Offset,record.Length,cancellation).ConfigureAwait(false);cancellation.ThrowIfCancellationRequested();return new NormalizedComponentRow(record.Key,bytes,Encoding);
        }
        /// <summary>Greatest RowId at exactly this clock, without static-precedence substitution.</summary>
        public Task<NormalizedComponentRow?> ExactAsync(long time,CancellationToken cancellation)
            => NeighborCore(time,true,true,true,cancellation,null);
        /// <summary>One nearest row clock; equal-time rows resolve to the greatest original RowId.</summary>
        public Task<NormalizedComponentRow?> NeighborAsync(long anchor,bool before,bool inclusive,CancellationToken cancellation)
            => NeighborCore(anchor,before,inclusive,false,cancellation,null);
        internal Task<NormalizedComponentRow?> ExactChargedAsync(long time,CancellationToken cancellation,Action<int> charge)
            => NeighborCore(time,true,true,true,cancellation,charge);
        internal Task<NormalizedComponentRow?> NeighborChargedAsync(long anchor,bool before,bool inclusive,CancellationToken cancellation,Action<int> charge)
            => NeighborCore(anchor,before,inclusive,false,cancellation,charge);
        async Task<NormalizedComponentRow?> NeighborCore(long anchor,bool before,bool inclusive,bool exact,CancellationToken cancellation,Action<int>? charge)
        {
            cancellation.ThrowIfCancellationRequested();if(pages.Length==0)return null;
            int lo=0,hi=pages.Length;
            // The inclusive upper key admits every RowId at the anchor. Strict boundaries
            // use clock comparisons, avoiding overflow at either signed-i64 endpoint.
            while(lo<hi){int mid=lo+(hi-lo)/2;bool skip=before?(inclusive?pages[mid].First.Time<=anchor:pages[mid].First.Time<anchor):(inclusive?pages[mid].Last.Time<anchor:pages[mid].Last.Time<=anchor);if(skip)lo=mid+1;else hi=mid;}
            int pageIndex=before?lo-1:lo;
            if(pageIndex<0||pageIndex>=pages.Length)return null;
            Record? selected=null;
            for(int i=pageIndex;i>=0&&i<pages.Length;i+=before?-1:1){
                var records=await ReadIndex(pages[i],cancellation).ConfigureAwait(false);
                if(before){for(int n=records.Length-1;n>=0;n--)if(inclusive?records[n].Key.Time<=anchor:records[n].Key.Time<anchor){selected=records[n];break;}}
                else{
                    for(int n=0;n<records.Length;n++)if(inclusive?records[n].Key.Time>=anchor:records[n].Key.Time>anchor){
                        // Keep scanning equal-clock rows, including a tie crossing a page edge.
                        selected=records[n];for(int j=n+1;j<records.Length&&records[j].Key.Time==selected.Value.Key.Time;j++)selected=records[j];break;
                    }
                    if(selected.HasValue){int next=i+1;while(next<pages.Length&&pages[next].First.Time==selected.Value.Key.Time){var ties=await ReadIndex(pages[next++],cancellation).ConfigureAwait(false);foreach(var record in ties){if(record.Key.Time!=selected.Value.Key.Time)break;selected=record;}}}
                }
                if(selected.HasValue)break;
            }
            if(!selected.HasValue||exact&&selected.Value.Key.Time!=anchor)return null;
            var value=selected.Value;charge?.Invoke(checked(value.Length+128));
            var bytes=await store.ReadAsync(value.File,value.Offset,value.Length,cancellation).ConfigureAwait(false);cancellation.ThrowIfCancellationRequested();return new NormalizedComponentRow(value.Key,bytes,Encoding);
        }
        public Task<IReadOnlyList<NormalizedComponentRow>> RangeAsync(long start,long end,bool bootstrap,CancellationToken cancellation,long maximumBytes=64L*1024*1024)
            => RangeCore(start,end,bootstrap,cancellation,maximumBytes,null,null);
        internal Task<IReadOnlyList<NormalizedComponentRow>> RangeChargedAsync(long start,long end,bool bootstrap,CancellationToken cancellation,Action<int> charge)
            => RangeCore(start,end,bootstrap,cancellation,64L*1024*1024,charge,null);
        /// <summary>Visit bounded payloads one at a time, without retaining the recording's text bodies.</summary>
        public async Task VisitRangeAsync(long start,long end,bool bootstrap,Action<NormalizedComponentRow> visitor,CancellationToken cancellation,long maximumBytes=128L*1024*1024)
        {if(visitor==null)throw new ArgumentNullException(nameof(visitor));await RangeCore(start,end,bootstrap,cancellation,maximumBytes,null,visitor).ConfigureAwait(false);}
        async Task<IReadOnlyList<NormalizedComponentRow>> RangeCore(long start,long end,bool bootstrap,CancellationToken cancellation,long maximumBytes,Action<int>? charge,Action<NormalizedComponentRow>? visitor)
        {
            if(start>end||maximumBytes<0||maximumBytes>(visitor==null?64L:128L)*1024*1024)throw new ArgumentOutOfRangeException(nameof(start));
            cancellation.ThrowIfCancellationRequested();
            var result=new List<NormalizedComponentRow>();long bytes=0,cells=0,rowCount=0;
            async Task Add(Record record)
            {
                cancellation.ThrowIfCancellationRequested();
                if(rowCount>=1000000||record.Length>maximumBytes-bytes)throw new InvalidDataException("Component query exceeds row/byte admission");
                charge?.Invoke(checked(record.Length+128));
                var row=new NormalizedComponentRow(record.Key,await store.ReadAsync(record.File,record.Offset,record.Length,cancellation).ConfigureAwait(false),Encoding);
                cells+=row.Count;if(cells>1000000)throw new InvalidDataException("Component query exceeds cell admission");
                bytes+=row.Bytes.Length;rowCount++;if(visitor==null)result.Add(row);else visitor(row);
            }
            // Static component rows participate in every range, just as upstream indexed queries do.
            foreach(var page in pages.TakeWhile(p=>p.First.Time==long.MinValue))
                foreach(var record in await ReadIndex(page,cancellation).ConfigureAwait(false))
                    if(record.Key.Time==long.MinValue)await Add(record).ConfigureAwait(false);
            if(bootstrap&&rowCount==0)
            {
                var page=pages.LastOrDefault(p=>p.First.Time<=start);
                if(page!=null)
                {
                    var records=await ReadIndex(page,cancellation).ConfigureAwait(false);Record? previous=null;
                    foreach(var record in records)if(record.Key.Time<=start)previous=record;
                    // Equal-time ties are all in the visible range; bootstrap only adds an older row.
                    if(previous.HasValue&&previous.Value.Key.Time<start)await Add(previous.Value).ConfigureAwait(false);
                }
            }
            foreach(var page in pages.Where(p=>p.Last.Time>=start&&p.First.Time<=end))
                foreach(var record in await ReadIndex(page,cancellation).ConfigureAwait(false))
                    if(record.Key.Time!=long.MinValue&&record.Key.Time>=start&&record.Key.Time<=end)await Add(record).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();return result;
        }
    }
}
