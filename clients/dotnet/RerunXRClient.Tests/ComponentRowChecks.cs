using System.Buffers.Binary;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class ComponentRowChecks
{
    // Nine complete original/search pairs contain exactly32MiB of original text.
    // Their framing exceeds64MiB, but visiting them must not retain all those bytes.
    sealed class StreamingTextStore:IPackageStore
    {
        readonly int[] lengths=new int[9];readonly byte[] index,directory;
        public PackageManifest Manifest{get;}
        public int LargestRead,PayloadReads;
        public StreamingTextStore(JObject metadata)
        {
            var files=new JArray();index=new byte[32+9*40];Encoding.ASCII.GetBytes("RXPK").CopyTo(index,0);
            BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(4),1);BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(6),6);
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(8),32);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(12),40);BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16),9);
            void File(uint id,string path,int count)=>files.Add(new JObject{["id"]=id,["path"]=path,["length"]=count,["sha256"]=new string('0',64)});
            for(int i=0;i<9;i++)
            {
                lengths[i]=32*1024*1024/9+(i<32*1024*1024%9?1:0);int size=12+2*lengths[i];
                File((uint)i,"components/large/rows-"+i+".pack",size);var row=index.AsSpan(32+i*40,40);
                BinaryPrimitives.WriteInt64LittleEndian(row,i);BinaryPrimitives.WriteUInt64LittleEndian(row.Slice(8),(ulong)i+1);
                BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(24),(uint)i);BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(28),(uint)size);
            }
            JObject Key(int time)=>new JObject{["time"]=time.ToString(System.Globalization.CultureInfo.InvariantCulture),["row_id"]=(time+1).ToString("x32")};
            directory=Encoding.UTF8.GetBytes(new JObject{["timeline_id"]="frame",["entity_idx"]=42,["component"]="TextLog:text",["encoding"]="utf8_text",["row_count"]=9,["pages"]=new JArray(new JObject{["file_id"]=9,["count"]=9,["first"]=Key(0),["last"]=Key(8)})}.ToString());
            File(9,"components/large/rows.idx",index.Length);File(10,"components/large/directory.json",directory.Length);
            metadata=(JObject)metadata.DeepClone();metadata["files"]=files;
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString()),new HashSet<string>{"component_rows_v1"});
        }
        public Task<byte[]> ReadAsync(uint file,ulong offset,int length,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(file==9)return Task.FromResult(index.AsSpan((int)offset,length).ToArray());
            if(file==10)return Task.FromResult(directory.AsSpan((int)offset,length).ToArray());
            Check(file<9&&offset==0&&length==12+2*lengths[file],"Streaming reader made an unbounded or partial row read");
            LargestRead=Math.Max(LargestRead,length);PayloadReads++;
            var bytes=new byte[length];Array.Fill(bytes,(byte)'a');BinaryPrimitives.WriteUInt32LittleEndian(bytes,2);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4),(uint)lengths[file]);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8+lengths[file]),(uint)lengths[file]);
            return Task.FromResult(bytes);
        }
        public void Dispose(){}
    }
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/component-rows.json"));
        var manifest=new PackageManifest(Encoding.UTF8.GetBytes((string)fixture["manifest_json"]!),new HashSet<string>{"component_rows_v1"},(string)fixture["manifest_sha256"]!);
        string parent=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new Exception("External builds root required");
        string root=Path.Combine(parent,"standalone","component-tests",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            foreach(var file in (JArray)fixture["files"]!){string path=Path.Combine(root,(string)file["path"]!);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,Convert.FromHexString((string)file["hex"]!));}
            using var store=new LocalPackageStore(root,manifest);await store.VerifyAsync(default);
            var reader=await PackageComponentReader.OpenAsync(store,(uint)fixture["directory_file"]!,default);
            Check(reader.EntityIndex==42&&reader.Component=="Scalars:scalars"&&reader.RowCount==4,"Original component identity lost");
            var ties=await reader.RangeAsync(-5,-5,true,default);
            Check(ties.Count==2&&ties[0].Key.Low==1&&ties[1].Key.Low==2,"Equal-time source rows were coalesced across pages");
            Check(BitConverter.DoubleToInt64Bits(ties[0].Number(0))==long.MinValue&&BitConverter.DoubleToInt64Bits(ties[0].Number(1))==0x7ff8000000000042L,"Source float bits changed");
            var latest=await reader.LatestAsync(-5,default);Check(latest!=null&&latest.Key.Low==2&&latest.Number(0)==2,"Latest-at did not select greatest original RowId across pages");
            Check(await reader.LatestAsync(-6,default)==null,"Latest-at invented a row before source history");
            var bootstrap=await reader.RangeAsync(-4,-1,true,default);
            Check(bootstrap.Count==1&&bootstrap[0].Key.Low==2&&bootstrap[0].Number(0)==2,"Latest RowId bootstrap differs");
            Check((await reader.RangeAsync(-4,-1,false,default)).Count==0,"Range added unwanted bootstrap");
            var all=await reader.RangeAsync(long.MinValue,long.MaxValue,false,default);
            Check(all.Count==4&&all[2].Count==0&&all[2].Key.High==0x8000000000000000UL&&double.IsPositiveInfinity(all[3].Number(0)),"Empty clears, unsigned RowIds or infinity changed");
            try{await reader.RangeAsync(-5,10,false,default,4);throw new Exception("Query byte budget ignored");}catch(InvalidDataException){}
            using var canceled=new CancellationTokenSource();canceled.Cancel();
            try{await reader.RangeAsync(-5,10,false,canceled.Token);throw new Exception("Canceled range returned");}catch(OperationCanceledException){}
            var extra=(JArray)fixture["streams"]!;
            var staticReader=await PackageComponentReader.OpenAsync(store,(uint)extra[0]!["directory_file"]!,default);
            var staticRows=await staticReader.RangeAsync(1000,2000,false,default);
            Check(staticRows.Count==1&&staticRows[0].Key.Time==long.MinValue&&staticRows[0].Key.High==ulong.MaxValue&&staticRows[0].Number(0)==100,"Static rows or unsigned source IDs were omitted from a range");
            Check((await staticReader.LatestAsync(2000,default))?.Number(0)==100,"Latest-at lost static precedence");
            var textReader=await PackageComponentReader.OpenAsync(store,(uint)extra[1]!["directory_file"]!,default);
            var text=(await textReader.RangeAsync(0,0,false,default)).Single();
            Check(text.Text(0)=="Pa"&&text.Text(1)=="中文😀"&&text.Text(2)=="","Normalized source strings changed");
            var colorReader=await PackageComponentReader.OpenAsync(store,(uint)extra[2]!["directory_file"]!,default);
            var color=(await colorReader.RangeAsync(-5,-5,false,default)).Single();
            Check(color.Encoding=="rgba8"&&color.Bytes.AsSpan(4).SequenceEqual(new byte[]{255,48,48,255}),"Source color channels changed");
            var longReader=await PackageComponentReader.OpenAsync(store,(uint)extra[3]!["directory_file"]!,default);
            var longText=(await longReader.RangeAsync(-5,-5,false,default)).Single();
            Check(longText.Encoding=="utf8_text"&&longText.Text(0)==(string)fixture["long_text_case"]!["original"]!&&longText.Text(1)==(string)fixture["long_text_case"]!["lowercase"]!,"Long original log/search body was truncated or changed");
            await longReader.VerifyAsync(default);
            var visited=new List<NormalizedComponentRow>();
            await reader.VisitRangeAsync(-5,10,false,visited.Add,default);
            Check(visited.Select(r=>r.Key.Low).SequenceEqual(all.Select(r=>r.Key.Low)),"Streaming source visits changed original row order");
            int visitCount=0;using var stopVisit=new CancellationTokenSource();
            try{await reader.VisitRangeAsync(-5,10,false,_=>{visitCount++;stopVisit.Cancel();},stopVisit.Token);throw new Exception("Streaming query ignored cancellation");}catch(OperationCanceledException){}
            Check(visitCount==1,"Streaming cancellation delivered obsolete rows");
            using(var large=new StreamingTextStore(manifest.Metadata))
            {
                var streaming=await PackageComponentReader.OpenAsync(large,10,default);long originalBytes=0;int count=0;
                await streaming.VisitRangeAsync(0,8,false,row=>{count++;originalBytes+=row.Utf8Bytes(0).Length;},default);
                Check(count==9&&originalBytes==32L*1024*1024&&large.LargestRead<=8*1024*1024,"Streaming text scan lost admitted original text or exceeded the per-read bound");
                try{await streaming.RangeAsync(0,8,false,default);throw new Exception("Retained query ignored its64MiB arena");}catch(InvalidDataException){}
            }
            // A page with a valid checksum still has to agree with its declared original-row ordering.
            var index=manifest.Files.Values.First(f=>f.Path.EndsWith("000001.idx"));string indexPath=Path.Combine(root,index.Path);
            byte[] corrupt=File.ReadAllBytes(indexPath);corrupt.AsSpan(32,24).CopyTo(corrupt.AsSpan(72,24));File.WriteAllBytes(indexPath,corrupt);
            try{await reader.RangeAsync(-5,10,false,default);throw new Exception("Unordered source row page accepted");}catch(InvalidDataException){}
        }
        finally{Directory.Delete(root,true);}
        Console.WriteLine("PASS: original component RowId ties, bit-exact f64/gaps, paged bootstrap, query admission and cancellation");
    }
}
