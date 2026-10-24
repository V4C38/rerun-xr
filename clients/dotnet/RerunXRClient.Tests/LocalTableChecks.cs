using System.Text;
using System.Buffers.Binary;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;
using RerunXR.Client;

static class LocalTableChecks
{
    sealed class GoldenStore : IPackageStore
    {
        readonly Dictionary<uint,byte[]> files=new();
        public int PayloadReads;
        public PackageManifest Manifest{get;}
        public GoldenStore(JObject fixture)
        {
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes((string)fixture["manifest_json"]!),new HashSet<string>{"component_rows_v1"});
            foreach(var entry in (JArray)fixture["files"]!){string path=(string)entry["path"]!;files.Add(Manifest.Files.Values.Single(f=>f.Path==path).Id,Convert.FromHexString((string)entry["hex"]!));}
        }
        public Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(Manifest.Files[id].Path.EndsWith(".pack",StringComparison.Ordinal))PayloadReads++;
            return Task.FromResult(files[id].AsSpan(checked((int)offset),length).ToArray());
        }
        public void Dispose(){}
    }
    sealed class TableGoldenStore : IPackageStore
    {
        readonly Dictionary<uint,byte[]> files=new();readonly JArray entries=new();uint next;readonly bool staticOnly;string Timeline=>staticOnly?"@static_navigation":"frame";
        public PackageManifest Manifest{get;private set;}=null!;
        public JObject Catalogue{get;}public JObject Settings{get;}
        public int LargestRead,PayloadReads;public uint CatalogueFile;
        public JObject Descriptor=>new JObject{["version"]=1,["epoch"]="table_golden",["timeline"]=Timeline,["cursor"]=staticOnly?0:10,["navigation_only"]=staticOnly,["source_ids"]=new JArray(42),["query"]=new JObject{["timeline"]=null,["range"]=null,["not_null"]=null,["latest_at"]=false,["auto_scroll"]=false,["selected_columns"]=null}};
        uint Add(string path,byte[] data){uint id=next++;files[id]=data;entries.Add(new JObject{["id"]=id,["path"]=path,["length"]=data.Length,["sha256"]=PackageManifest.ComputeHash(data)});return id;}
        uint Json(string path,JObject json)=>Add(path,Encoding.UTF8.GetBytes(json.ToString(Formatting.None)));
        static JObject Cell(string text,long? sourceTime=null,bool derived=false,bool empty=false)=>new JObject{["text"]=text,["null"]=empty,["instances"]=empty||derived?0:1,["truncated"]=false,["derived_clear"]=derived,["source_time"]=sourceTime.HasValue?new JValue(sourceTime.Value):JValue.CreateNull(),["source_row_id"]=empty||derived?JValue.CreateNull():new JValue("row_0000000000000000000000000000002A")};
        uint Lane(string name,string encoding,(long Time,JObject? Cell)[] rows)
        {
            if(staticOnly)rows=rows.Take(1).Select(r=>{var cell=r.Cell==null?null:(JObject)r.Cell.DeepClone();if(cell!=null)cell["source_time"]=JValue.CreateNull();return(0L,cell);}).ToArray();
            using var packed=new MemoryStream();var records=new byte[32+rows.Length*40];Encoding.ASCII.GetBytes("RXPK").CopyTo(records,0);BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(4),1);BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(6),6);BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(8),32);BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(12),40);BinaryPrimitives.WriteUInt64LittleEndian(records.AsSpan(16),(ulong)rows.Length);
            uint packId=next;
            for(int i=0;i<rows.Length;i++){
                byte[] body;if(encoding=="bool")body=new byte[]{1,0,0,0,1};else{var json=Encoding.UTF8.GetBytes(rows[i].Cell!.ToString(Formatting.None));body=new byte[8+json.Length];BinaryPrimitives.WriteUInt32LittleEndian(body,1);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),(uint)json.Length);json.CopyTo(body,8);}
                var r=records.AsSpan(32+i*40,40);BinaryPrimitives.WriteInt64LittleEndian(r,rows[i].Time);BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(24),packId);BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(28),(uint)body.Length);BinaryPrimitives.WriteUInt64LittleEndian(r.Slice(32),(ulong)packed.Position);packed.Write(body);
            }
            Add("components/table/"+name+".pack",packed.ToArray());uint index=Add("components/table/"+name+".idx",records);JObject Key(long t)=>new JObject{["time"]=t.ToString(System.Globalization.CultureInfo.InvariantCulture),["row_id"]=new string('0',32)};
            return Json("components/table/"+name+"/directory.json",new JObject{["timeline_id"]=Timeline,["entity_idx"]=7,["component"]=name,["encoding"]=encoding,["row_count"]=rows.Length,["pages"]=rows.Length==0?new JArray():new JArray(new JObject{["file_id"]=index,["count"]=rows.Length,["first"]=Key(rows[0].Time),["last"]=Key(rows[^1].Time)})});
        }
        public TableGoldenStore(bool staticOnly=false)
        {
            this.staticOnly=staticOnly;
            Settings=new JObject{["timeline"]=null,["range"]=null,["not_null"]=null,["latest_at"]=false,["auto_scroll"]=false,["select"]=null,["entity_order"]=new JArray()};
            var column=new JObject{["id"]="component:/sensor:Scalars:scalars",["entity_idx"]=42,["entity_path"]="/sensor",["component"]="Scalars:scalars",["timeline"]=null,["datatype"]="Float64",["static_data"]=staticOnly};
            var all=new[]{10L,20L,30L,40L}.Select(t=>(t,(JObject?)null)).ToArray();
            uint candidates=Lane("candidates","bool",all),sparse=Lane("sparse_presence","bool",new[]{all[0],all[2]}),filled=Lane("filled_presence","bool",all);
            uint sparseCells=Lane("sparse_cells","utf8_text",new[]{(10L,(JObject?)Cell("[0.25]",10)),(30L,(JObject?)Cell("[]",30))});
            uint filledCells=Lane("filled_cells","utf8_text",new[]{(10L,(JObject?)Cell("[0.25]",10)),(20L,(JObject?)Cell("",empty:true)),(30L,(JObject?)Cell("[]",30)),(40L,(JObject?)Cell("[]",derived:true))});
            Catalogue=new JObject{["schema"]=1,["views"]=new JArray(new JObject{["view_id"]=7,["epoch"]="table_golden",["source_ids"]=new JArray(42),["settings"]=Settings.DeepClone(),["contexts"]=new JArray(new JObject{["timeline"]=Timeline,["time_type"]="sequence",["navigation_only"]=staticOnly,["range"]=staticOnly?new JArray("0","0"):new JArray("10","40"),["columns"]=new JArray(column),["filters"]=new JArray(new JObject{["selector"]=null,["candidates"]=candidates,["sparse_rows"]=sparse,["latest_at_rows"]=filled}),["sparse"]=new JObject{["cells"]=new JArray(sparseCells)},["latest_at"]=new JObject{["cells"]=new JArray(filledCells)}})})};
            CatalogueFile=Json("queries/tables.json",Catalogue);Json("metadata/recording.json",new JObject{["entities"]=new JArray(new JObject{["entity_idx"]=42,["path"]="/sensor"})});
            uint dummy=Add("timelines/checkpoint.idx",new byte[64]);Json("timelines/0000/directory.json",new JObject{["timeline_id"]=Timeline,["range"]=staticOnly?new JArray("0","0"):new JArray("10","40"),["checkpoints"]=new JArray(new JObject{["file_id"]=dummy,["first"]=staticOnly?"0":"10",["last"]=staticOnly?"0":"10",["count"]=1}),["transitions"]=new JArray(),["steps"]=new JArray()});
            var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/component-rows.json"));var metadata=JObject.Parse((string)fixture["manifest_json"]!);metadata["default_timeline"]=Timeline;metadata["timelines"]=new JArray(Timeline);metadata["required_features"]=new JArray("component_rows_v1","table_panels","table_rows_v1");metadata["files"]=entries;metadata["report_file"]=CatalogueFile;
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString()),new HashSet<string>{"component_rows_v1","table_panels","table_rows_v1"});
        }
        public void ReplaceCatalogue(JObject value){files[CatalogueFile]=Encoding.UTF8.GetBytes(value.ToString(Formatting.None));var metadata=Manifest.Metadata;var file=((JArray)metadata["files"]!).Single(f=>(uint)f["id"]! ==CatalogueFile);file["length"]=files[CatalogueFile].Length;file["sha256"]=PackageManifest.ComputeHash(files[CatalogueFile]);Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString()),Manifest.RequiredFeatures.ToHashSet());}
        public Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken ct){ct.ThrowIfCancellationRequested();LargestRead=Math.Max(LargestRead,length);if(Manifest.Files[id].Path.EndsWith(".pack"))PayloadReads++;return Task.FromResult(files[id].AsSpan(checked((int)offset),length).ToArray());}
        public void Dispose(){}
    }
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    public static async Task Run()
    {
        // Independent Python-authored RXPK fixture includes a RowId tie crossing pages.
        var fixture=JObject.Parse(await File.ReadAllTextAsync("tests/fixtures/component-rows.json"));
        using var store=new GoldenStore(fixture);var reader=await PackageComponentReader.OpenAsync(store,(uint)fixture["directory_file"]!,default);
        Check((await reader.ExactAsync(-5,default))?.Key.Low==2,"Exact clock did not choose greatest cross-page RowId");
        Check(await reader.ExactAsync(-4,default)==null,"Exact clock substituted a prior source row");
        var expected=(await reader.RangeAsync(long.MinValue,long.MaxValue,false,default)).GroupBy(r=>r.Key.Time).Select(g=>g.Last()).ToArray();
        foreach(long anchor in new[]{long.MinValue,-6L,-5L,-4L,-1L,0L,1L,10L,long.MaxValue})foreach(bool before in new[]{false,true})foreach(bool inclusive in new[]{false,true}){
            var candidates=expected.Where(r=>before?(inclusive?r.Key.Time<=anchor:r.Key.Time<anchor):(inclusive?r.Key.Time>=anchor:r.Key.Time>anchor));
            var oracle=before?candidates.LastOrDefault():candidates.FirstOrDefault();
            int reads=store.PayloadReads;var actual=await reader.NeighborAsync(anchor,before,inclusive,default);
            Check(actual?.Key.CompareTo(oracle!.Key)==0||actual==null&&oracle==null,"Neighbor differs from independent full-row oracle");
            Check(store.PayloadReads-reads==(oracle==null?0:1),"Neighbor loaded more than its selected payload");
        }
        var staticReader=await PackageComponentReader.OpenAsync(store,(uint)fixture["streams"]![0]!["directory_file"]!,default);
        Check((await staticReader.ExactAsync(long.MinValue,default))?.Number(0)==100,"Exact static clock lost its row");
        Check(await staticReader.ExactAsync(1000,default)==null,"Exact lookup silently applied static precedence");
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        try{await reader.NeighborAsync(0,false,false,canceled.Token);throw new Exception("Neighbor ignored cancellation");}catch(OperationCanceledException){}
        var canonical=new JObject{["entities"]=new JArray(new JObject{["view_id"]=7,["entity_idx"]=42,["kind"]="table",["params"]=new JObject{["table"]=new JObject{["cursor"]=0}}})};
        var anchors=new JObject{["query_anchors"]=new JArray(new JObject{["view_id"]=7,["entity_idx"]=42,["kind"]="table",["pointer"]="/params/table/cursor",["anchor"]=new JObject{["clock"]=new JObject{["mode"]="cursor"},["floor"]=null}})};
        foreach(long cursor in new[]{long.MinValue,1700000000000000001L,long.MaxValue})Check((long)PackageProvenance.Materialize(canonical,anchors,cursor)["entities"]![0]!["params"]!["table"]!["cursor"]! ==cursor,"Prepared table cursor anchor lost exact requested time");
        Check((long)canonical["entities"]![0]!["params"]!["table"]!["cursor"]! ==0,"Table anchor mutated immutable prepared source");
        var wrongPolicy=(JObject)anchors.DeepClone();wrongPolicy["query_anchors"]![0]!["anchor"]!["clock"]=new JObject{["mode"]="sequence",["stride"]=2};
        try{PackageProvenance.Materialize(canonical,wrongPolicy,5);throw new Exception("Table cursor accepted a quantized source-clock policy");}catch(InvalidDataException){}
        wrongPolicy=(JObject)anchors.DeepClone();wrongPolicy["query_anchors"]![0]!["anchor"]!["floor"]=1;
        try{PackageProvenance.Materialize(canonical,wrongPolicy,5);throw new Exception("Table cursor accepted a fabricated lifetime floor");}catch(InvalidDataException){}
        canonical["entities"]![0]!["kind"]="points";anchors["query_anchors"]![0]!["kind"]="points";
        try{PackageProvenance.Materialize(canonical,anchors,1);throw new Exception("Table cursor anchor targeted another representation");}catch(InvalidDataException){}
        await ProviderGolden();
        Console.WriteLine("PASS: independent paged exact/neighbor lookup, cross-page RowId ties, i64 endpoints and selected-payload-only reads");
    }
    static JObject Window(long? anchor=null,bool before=false,int rows=2)=>new JObject{["anchor"]=anchor.HasValue?new JValue(anchor.Value):JValue.CreateNull(),["direction"]=before?"before":"after",["rows"]=rows,["column_offset"]=0,["columns"]=1};
    static async Task ProviderGolden()
    {
        using var store=new TableGoldenStore();var provider=await LocalTableQueryProvider.OpenAsync(store,default);await provider.VerifyCatalogueAsync(default);
        var tampered=store.Descriptor;tampered["query"]!["latest_at"]=true;
        try{provider.VerifyDescriptor(7,42,tampered);throw new Exception("Checksum-valid table descriptor changed authored settings");}catch(InvalidDataException){}
        var page=await provider.QueryAsync("frame",10,7,42,store.Descriptor,Window(),null,default);
        Check(page["rows"]!.Select(r=>(long)r["time"]!).SequenceEqual(new[]{10L,30L})&&(int)page["scanned_candidates"]! ==3&&(long)page["next"]! ==30,"Sparse eligibility or keyset scan holes changed");
        var nullable=(JObject)store.Settings.DeepClone();nullable["timeline"]=new JValue((string?)null);
        var normalized=await provider.QueryAsync("frame",10,7,42,store.Descriptor,Window(),nullable,default);
        Check(JToken.DeepEquals(page,normalized),"Null-valued string controls differ from wire JSON null semantics");
        var filled=(JObject)store.Settings.DeepClone();filled["latest_at"]=true;
        page=await provider.QueryAsync("frame",10,7,42,store.Descriptor,Window(rows:4),filled,default);
        Check(page["rows"]!.Count()==4&&(bool)page["rows"]![1]!["cells"]![0]!["null"]!&&(bool)page["rows"]![3]!["cells"]![0]!["derived_clear"]!,"Filled explicit null or derived clear became stale cell data");
        page=await provider.QueryAsync("frame",40,7,42,store.Descriptor,Window(40,true,1),null,default);
        Check(page["rows"]!.Count()==1&&(long)page["rows"]![0]!["time"]! ==30&&(long)page["previous"]! ==20,"Reverse scan/previous keyset changed");
        var invalid=(JObject)store.Settings.DeepClone();invalid["range"]=new JArray(9,40);
        try{await provider.QueryAsync("frame",10,7,42,store.Descriptor,Window(),invalid,default);throw new Exception("Query escaped exported interval");}catch(ArgumentException){}
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{await provider.QueryAsync("frame",10,7,42,store.Descriptor,Window(),null,cancelled.Token);throw new Exception("Cancelled table query ran");}catch(OperationCanceledException){}
        var changed=(JObject)store.Catalogue.DeepClone();changed["views"]![0]!["contexts"]![0]!["columns"]![0]!["entity_path"]="/relabelled";store.ReplaceCatalogue(changed);
        try{await LocalTableQueryProvider.OpenAsync(store,default);throw new Exception("Checksum-valid relabelled table schema accepted");}catch(InvalidDataException){}
        Check(store.LargestRead<64*1024,"Small provider golden made a history-sized read");
        using var staticStore=new TableGoldenStore(true);var staticProvider=await LocalTableQueryProvider.OpenAsync(staticStore,default);await staticProvider.VerifyCatalogueAsync(default);
        page=await staticProvider.QueryAsync("@static_navigation",0,7,42,staticStore.Descriptor,Window(),null,default);
        Check((int)page["scanned_candidates"]! ==0&&page["rows"]!.Count()==1&&page["rows"]![0]!["time"]!.Type==JTokenType.Null&&page["rows"]![0]!["cells"]![0]!["source_time"]!.Type==JTokenType.Null,"Static table fabricated source clock or scanned temporal candidates");
    }
    public static async Task RunPrepared(string root)
    {
        var package=Path.Combine(root,"package");var bytes=await File.ReadAllBytesAsync(Path.Combine(package,"manifest.json"));var metadata=JObject.Parse(Encoding.UTF8.GetString(bytes));var manifest=new PackageManifest(bytes,metadata["required_features"]!.Values<string>().ToHashSet()!);
        using var store=new LocalPackageStore(package,manifest);await store.VerifyAsync(default);await PackageVerifier.VerifyAsync(store,default);var provider=await LocalTableQueryProvider.OpenAsync(store,default);
        var reference=StrictJson.ControlObject(await File.ReadAllTextAsync(Path.Combine(root,"table-reference.json")));int count=0;
        foreach(var item in (JArray)reference["cases"]!){var actual=await provider.QueryAsync((string)item["viewer_timeline"]!,long.Parse((string)item["viewer_cursor"]!,System.Globalization.CultureInfo.InvariantCulture),(uint)item["view_id"]!,(uint)item["owner"]!,(JObject)item["descriptor"]!,(JObject)item["window"]!,item["controls"] as JObject,default);Check(JToken.DeepEquals(actual,item["expected"]),"Native prepared table case differs: "+item+"\nactual: "+actual);count++;}
        Check(count>0,"Native table reference had no cases");
        using(var session=new RerunXRSession()){
            await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);var entity=session.Scene.Representations.First(e=>e.kind=="table");string epoch=(string)entity.Parameters["table"]!["epoch"]!;
            var catalogue=PackageManifest.ParseObject(await File.ReadAllBytesAsync(Path.Combine(package,"queries/tables.json")));var authored=(JObject)catalogue["views"]!.Single(v=>(uint)v["view_id"]! ==entity.view_id)["settings"]!;
            var controls=(JObject)authored.DeepClone();controls["latest_at"]=false;TablePage? observed=null;Task? reentered=null;
            session.TableReceived+=page=>{observed=page;if(page.RequestId==2)reentered=session.RequestTableAsync(entity.view_id,3,epoch,Window(),null,default);};
            await session.RequestTableAsync(entity.view_id,1,epoch,Window(),controls,default);controls=(JObject)controls.DeepClone();controls["latest_at"]=true;
            await session.RequestTableAsync(entity.view_id,2,epoch,Window(),controls,default);Check(reentered!=null,"Accepted table page did not dispatch its queued callback");await reentered!;
            Check(observed?.RequestId==3&&(bool)observed.Query["latest_at"]!,"Reentrant null-controls request missed the just-committed settings");
        }
        await SyntheticInstallation(package,manifest,bytes);
        Console.WriteLine("PASS: "+count+" exact native/offline table windows including provenance/keysets and reentrant committed controls");
    }

    static async Task SyntheticInstallation(string source,PackageManifest original,byte[] originalBytes)
    {
        // This complete manifest is explicitly synthetic installation plumbing evidence.
        // The actual native development package and its incomplete report stay unchanged.
        string parent=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new Exception("External builds root required");
        string root=Path.Combine(parent,"standalone","synthetic-table-install-"+Guid.NewGuid().ToString("N"));
        var metadata=original.Metadata;metadata["complete"]=true;metadata["omissions"]=new JArray();((JObject)metadata["provenance"]!)["synthetic_installation_test"]=true;
        byte[] bytes=Encoding.UTF8.GetBytes(metadata.ToString(Formatting.None));var supported=original.RequiredFeatures.ToHashSet();var manifest=new PackageManifest(bytes,supported);var library=new RecordingLibrary(root,supported);
        try{
            var installed=await library.InstallAsync(bytes,manifest.Identity,async(file,target,ct)=>await File.WriteAllBytesAsync(target,await File.ReadAllBytesAsync(Path.Combine(source,file.Path),ct),ct),default);
            Check(library.List().Single().Compatible&&installed.Manifest.RequiredFeatures.Contains("table_rows_v1"),"Validated prepared tables were not admitted to the synthetic library");
            await library.DeleteAsync(manifest.Identity,default);
            var entry=original.Files.Values.Single(f=>f.Path=="queries/tables.json");var corrupted=PackageManifest.ParseObject(await File.ReadAllBytesAsync(Path.Combine(source,entry.Path)));
            corrupted["views"]![0]!["settings"]!["latest_at"]=!(bool)corrupted["views"]![0]!["settings"]!["latest_at"]!;
            byte[] badCatalogue=Encoding.UTF8.GetBytes(corrupted.ToString(Formatting.None));var fileMetadata=((JArray)metadata["files"]!).Single(f=>(uint)f["id"]! ==entry.Id);fileMetadata["length"]=badCatalogue.Length;fileMetadata["sha256"]=PackageManifest.ComputeHash(badCatalogue);
            bytes=Encoding.UTF8.GetBytes(metadata.ToString(Formatting.None));var badManifest=new PackageManifest(bytes,supported);
            try{await library.InstallAsync(bytes,badManifest.Identity,async(file,target,ct)=>await File.WriteAllBytesAsync(target,file.Id==entry.Id?badCatalogue:await File.ReadAllBytesAsync(Path.Combine(source,file.Path),ct),ct),default);throw new Exception("Checksum-valid mismatched table settings installed");}catch(InvalidDataException){}
            Check(library.List().Count==0,"Rejected table package became available offline");
            Check((await File.ReadAllBytesAsync(Path.Combine(source,"manifest.json"))).SequenceEqual(originalBytes),"Synthetic installation changed actual package completeness");
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

}
