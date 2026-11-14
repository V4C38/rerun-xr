using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class LocalTensorChecks
{
    static void Need(bool value,string why){if(!value)throw new Exception(why);}
    sealed class TensorStore:IPackageStore
    {
        readonly Dictionary<uint,byte[]> data=new();readonly JArray files=new();uint next;
        public PackageManifest Manifest{get;private set;}=null!;
        public int SourceReads;
        public JObject Catalogue{get;}
        public ulong Blob{get;}
        public TensorStore(bool orthogonal=false)
        {
            var raw=new byte[VolumeTile.ValuesOffset+24*2];Encoding.ASCII.GetBytes("VOLM").CopyTo(raw,0);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),1);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(20),(uint)(raw.Length-24));
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(24),4);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(26),3);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(28),2);raw[30]=VolumeTile.F16;raw[31]=1;
            for(int i=0;i<3;i++)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(32+i*4),BitConverter.SingleToInt32Bits(1));
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(48),BitConverter.SingleToInt32Bits(23));BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(52),BitConverter.SingleToInt32Bits(1));BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),BitConverter.SingleToInt32Bits(1));
            for(int i=0;i<24;i++)BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(VolumeTile.ValuesOffset+i*2),BitConverter.HalfToUInt16Bits((Half)i));
            Blob=ResourceContentId.Compute(raw);BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(8),Blob);uint pack=Add("blobs/data.pack",raw);
            var index=Index(PackageIndexKind.Blobs,1);BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(32),Blob);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(40),pack);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(44),(uint)raw.Length);Encoding.ASCII.GetBytes("VOLM").CopyTo(index,56);BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(60),1);Convert.FromHexString(PackageManifest.ComputeHash(raw)).CopyTo(index,64);
            uint blobIndex=Add("blobs/index.bin",index);Json("blobs/directory.json",new JObject{["pages"]=new JArray(new JObject{["file_id"]=blobIndex,["count"]=1,["first"]=Blob.ToString("x16"),["last"]=Blob.ToString("x16")})});
            var blueprint=new JObject{["views"]=new JArray(new JObject{["view_id"]=0,["class"]="Tensor",["name"]="Original slices"},new JObject{["view_id"]=1,["class"]="Spatial3D",["name"]="Volume"})};
            if(orthogonal)foreach(uint view in new uint[]{2,3})((JArray)blueprint["views"]!).Add(new JObject{["view_id"]=view,["class"]="Tensor",["name"]="Orthogonal "+view});
            var state=new JObject{["timeline_id"]="clock",["t"]=7,["next_ordinal"]=0,["provenance"]=new JObject(),["blueprint"]=blueprint,["scene"]=new JObject{["timeline"]="clock",["t"]=7,["entities"]=new JArray(new JObject{["view_id"]=1,["entity_idx"]=1,["kind"]="volume",["blob_ids"]=new JArray(Blob),["params"]=new JObject{["entity_path"]="/volume",["world_from_volume"]=new JArray(1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1),["source_dimensions"]=new JArray(4,3,2),["source_sample_time"]=7,["sample_time"]=7,["static_data"]=false}})}};
            uint stateFile=Json("timelines/0000/state.pack",state);var checkpoint=Index(PackageIndexKind.Checkpoints,1);BinaryPrimitives.WriteInt64LittleEndian(checkpoint.AsSpan(32),7);BinaryPrimitives.WriteUInt32LittleEndian(checkpoint.AsSpan(48),stateFile);BinaryPrimitives.WriteUInt32LittleEndian(checkpoint.AsSpan(52),(uint)data[stateFile].Length);uint checkpoints=Add("timelines/0000/checkpoints.idx",checkpoint);
            var steps=Index(PackageIndexKind.Steps,1);BinaryPrimitives.WriteInt64LittleEndian(steps.AsSpan(32),7);uint stepFile=Add("timelines/0000/steps.idx",steps);
            Json("timelines/0000/directory.json",new JObject{["timeline_id"]="clock",["range"]=new JArray("7","7"),["checkpoints"]=new JArray(new JObject{["file_id"]=checkpoints,["count"]=1,["first"]="7",["last"]="7"}),["steps"]=new JArray(new JObject{["file_id"]=stepFile,["count"]=1,["first"]="7",["last"]="7"}),["transitions"]=new JArray()});
            Json("metadata/recording.json",new JObject{["store_id"]="Recording:tensor:source",["application_id"]="tensor-source",["timelines"]=new JArray(new JObject{["name"]="clock",["time_type"]="sequence",["range"]=new JArray(7,7),["playback_rate"]=1}),["entities"]=new JArray(new JObject{["entity_idx"]=1,["path"]="/volume"})});
            Catalogue=new JObject{["schema"]=1,["store_id"]="Recording:tensor:source",["sources"]=new JArray(new JObject{["view_id"]=0,["entity_idx"]=1,["entity_path"]="/volume",["timeline"]="clock",["sample_time"]="7",["static_data"]=false,["row_id"]="00000000000000000000000000000042",["component"]="Volume3D:values",["encoding"]="volume_f16",["blob_id"]=Blob.ToString(CultureInfo.InvariantCulture),["dimensions"]=new JArray(new JObject{["size"]=2,["name"]="up"},new JObject{["size"]=3,["name"]="back"},new JObject{["size"]=4,["name"]="right"}),["value_range"]=new JArray(0,23),["default_controls"]=Controls(1)})};
            if(orthogonal)foreach(uint view in new uint[]{2,3}){var sibling=(JObject)Catalogue["sources"]![0]!.DeepClone();sibling["view_id"]=view;((JArray)Catalogue["sources"]!).Add(sibling);}
            Json("queries/tensors.json",Catalogue);uint report=Json("metadata/report.json",new JObject{["complete"]=true});
            var metadata=JObject.Parse((string)JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"))["manifest_json"]!);
            metadata["application_id"]="tensor-source";metadata["store_id"]="Recording:tensor:source";metadata["default_timeline"]="clock";metadata["timelines"]=new JArray("clock");metadata["extensions"]=new JArray("tensor_slices","volume_f16","volumes");metadata["required_features"]=new JArray("tensor_rows_v1","tensor_slices","volume_f16","volumes");metadata["files"]=files;metadata["report_file"]=report;
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString(Formatting.None)),new HashSet<string>{"tensor_rows_v1","tensor_slices","volume_f16","volumes"});
        }
        static byte[] Index(PackageIndexKind kind,int count){var data=new byte[32+PackageIndex.Stride(kind)*count];Encoding.ASCII.GetBytes("RXPK").CopyTo(data,0);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4),1);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6),(ushort)kind);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8),32);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12),(uint)PackageIndex.Stride(kind));BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16),(ulong)count);return data;}
        uint Add(string path,byte[] bytes){uint id=next++;data.Add(id,bytes);files.Add(new JObject{["id"]=id,["path"]=path,["length"]=bytes.Length,["sha256"]=PackageManifest.ComputeHash(bytes)});return id;}
        uint Json(string path,JObject value)=>Add(path,Encoding.UTF8.GetBytes(value.ToString(Formatting.None)));
        public Task<byte[]> ReadAsync(uint id,ulong offset,int length,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();if(Manifest.Files[id].Path=="blobs/data.pack")SourceReads++;return Task.FromResult(data[id].AsSpan(checked((int)offset),length).ToArray());}
        public void Dispose(){}
    }
    static JObject Controls(int hidden)=>new JObject{["selection"]=new JObject{["width"]=new JObject{["dimension"]=2,["invert"]=false},["height"]=new JObject{["dimension"]=0,["invert"]=true},["indices"]=new JObject{["1"]=hidden},["sliders"]=new JArray(1)},["colormap"]="Viridis",["gamma"]=1,["filter"]="Nearest",["value_range"]=JValue.CreateNull()};
    static ScalarImageTile Image(RerunXRSession session)=>new(session.Blobs.Get(session.Scene.Representations.Single(e=>e.kind=="tensor_panel").blob_ids.Single())!);
    static void CheckOriginalPlane(ScalarImageTile image,int hidden){Need(image.Width==4&&image.Height==2,"Original selected dimensions were changed");for(int y=0;y<2;y++)for(int x=0;x<4;x++)Need(image.Scalar(y*4+x)==(1-y)*12+hidden*4+x,"Original f16 value/axis/inversion changed");}
    public static async Task Run()
    {
        using var store=new TensorStore();using var session=new RerunXRSession();await session.OpenLocalAsync(store,default);session.MarkPresented(session.SceneRevision);
        var key=new PresentationKey(0,1);CheckOriginalPlane(Image(session),1);Need(store.SourceReads==1,"Original tensor source was read repeatedly at open");
        Need(session.Hello==null&&TransportTestAccess.Get(session)==null,"Local tensor fabricated transport state");long cursor=session.Timeline.Current.t;var old=Image(session);long presented=session.PresentedRevision;
        await session.SetTensorControlsAsync(key,Controls(2),default);
        Need(session.PresentedRevision==presented&&Image(session).Header.BlobId==old.Header.BlobId,"Tensor controls published before coherent presentation");session.MarkPresented(session.SceneRevision);CheckOriginalPlane(Image(session),2);Need(session.Timeline.Current.t==cursor,"Tensor controls moved geometry time");
        ulong id=Image(session).Header.BlobId;var style=Controls(2);style["gamma"]=2;style["colormap"]="Magma";style["filter"]="Linear";await session.SetTensorControlsAsync(key,style,default);session.MarkPresented(session.SceneRevision);
        Need(Image(session).Header.BlobId==id&&new TensorParameters(session.Scene.Representations.Single(e=>e.Key.Equals(key)).Parameters).Gamma==2,"Style query changed scalar values or missed parameters");
        var axes=new JObject{["selection"]=new JObject{["width"]=new JObject{["dimension"]=1,["invert"]=false},["height"]=new JObject{["dimension"]=2,["invert"]=false},["indices"]=new JObject{["0"]=1},["sliders"]=new JArray(0)},["colormap"]="Viridis",["gamma"]=1,["filter"]="Nearest",["value_range"]=JValue.CreateNull()};
        await session.SetTensorControlsAsync(key,axes,default);session.MarkPresented(session.SceneRevision);var plane=Image(session);Need(plane.Width==3&&plane.Height==4,"Axis swap did not change original slice dimensions");for(int y=0;y<4;y++)for(int x=0;x<3;x++)Need(plane.Scalar(y*3+x)==12+x*4+y,"Swapped original plane used another index/stride");
        long revision=session.SceneRevision;var bad=Controls(3);try{await session.SetTensorControlsAsync(key,bad,default);throw new Exception("Out-of-shape tensor index accepted");}catch(InvalidDataException){}Need(session.SceneRevision==revision&&Image(session).Header.BlobId==plane.Header.BlobId,"Rejected tensor query changed valid presentation");
        var burst=new List<Task>();for(int i=0;i<12;i++)burst.Add(session.SetTensorControlsAsync(key,Controls(i%3),default));foreach(var work in burst)try{await work;}catch(OperationCanceledException){}session.MarkPresented(session.SceneRevision);CheckOriginalPlane(Image(session),2);
        Need(store.SourceReads==1,"Slicing/style requests duplicated original volume IO instead of sharing its resource lease");
        await session.SetViewsAsync(Array.Empty<uint>(),default);session.MarkPresented(session.SceneRevision);Need(!session.Scene.Representations.Any(e=>e.kind=="tensor_panel"),"Hidden tensor view kept its derived representation");
        await session.SetViewsAsync(new uint[]{0},default);session.MarkPresented(session.SceneRevision);CheckOriginalPlane(Image(session),2);Need(store.SourceReads==2,"Tensor view reopen did not reacquire its released original resource");
        session.SetLocalSuspended(true);try{await session.SetTensorControlsAsync(key,Controls(0),default);throw new Exception("Suspended tensor query accepted");}catch(OperationCanceledException){}session.SetLocalSuspended(false);
        await session.StopLocalQueriesAsync();Need(session.LocalReplayDiagnostics["retained_framed_bytes"]!.Value<long>()<=4096,"Small original tensor query exceeded charged resource admission");
        await CheckBatch();
        Console.WriteLine("PASS: exact original-f16 tensor planes, axis/index/style controls, coherent commit, supersession, source sharing, hide/reopen and socket-free lifecycle");
    }
    static async Task CheckBatch()
    {
        using var store=new TensorStore(true);using var session=new RerunXRSession();await session.OpenLocalAsync(store,default);session.MarkPresented(session.SceneRevision);
        var keys=new[]{new PresentationKey(0,1),new PresentationKey(2,1),new PresentationKey(3,1)};
        JObject Current(PresentationKey key)=>new TensorParameters(session.Scene.Representations.Single(e=>e.Key.Equals(key)&&e.kind=="tensor_panel").Parameters).Controls();
        ulong Scalar(PresentationKey key)=>session.Scene.Representations.Single(e=>e.Key.Equals(key)&&e.kind=="tensor_panel").blob_ids.Single();
        var previous=keys.ToDictionary(key=>key,Current);var scalars=keys.ToDictionary(key=>key,Scalar);long cursor=session.Timeline.Current.t,revision=session.SceneRevision;
        var batch=keys.ToDictionary(key=>key,key=>{var c=Current(key);c["colormap"]="Magma";c["gamma"]=2;return c;});
        await session.SetTensorControlsBatchAsync(batch,default);
        Need(session.SceneRevision==revision+1,"Three related tensor styles were not one coherent scene update");
        foreach(var key in keys)Need(JToken.DeepEquals(Current(key),previous[key]),"Batch published an individual tensor before the presentation boundary");
        session.MarkPresented(session.SceneRevision);
        foreach(var key in keys){Need((string?)Current(key)["colormap"]=="Magma"&&Current(key)["gamma"]!.Value<int>()==2,"Batch lost a sibling style");Need(JToken.DeepEquals(Current(key)["selection"],previous[key]["selection"])&&Scalar(key)==scalars[key],"Style batch changed independent source selection or scalars");}
        revision=session.SceneRevision;var invalid=keys.ToDictionary(key=>key,Current);invalid[keys[0]]["gamma"]=3;invalid[keys[2]]["selection"]!["indices"]!["1"]=3;
        try{await session.SetTensorControlsBatchAsync(invalid,default);throw new Exception("Partly invalid tensor batch was accepted");}catch(InvalidDataException){}
        Need(session.SceneRevision==revision&&keys.All(key=>Current(key)["gamma"]!.Value<int>()==2),"Invalid batch partly changed a sibling");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{await session.SetTensorControlsBatchAsync(batch,cancelled.Token);throw new Exception("Cancelled batch was accepted");}catch(OperationCanceledException){}
        Need(session.SceneRevision==revision&&session.Timeline.Current.t==cursor&&store.SourceReads==1,"Rejected batch changed timeline, revision or original source admission");
    }
    public static async Task RunPrepared(string root)
    {
        var bytes=await File.ReadAllBytesAsync(Path.Combine(root,"manifest.json"));var metadata=JObject.Parse(Encoding.UTF8.GetString(bytes));
        var manifest=new PackageManifest(bytes,metadata["required_features"]!.Select(f=>(string)f!).ToHashSet());using var store=new LocalPackageStore(root,manifest);await store.VerifyAsync(default);
        var catalogue=JObject.Parse(await File.ReadAllTextAsync(Path.Combine(root,"queries/tensors.json")));var source=(JObject)catalogue["sources"]![0]!;
        var dimensions=((JArray)source["dimensions"]!).Select(d=>d["size"]!.Value<int>()).ToArray();var key=new PresentationKey(source["view_id"]!.Value<uint>(),source["entity_idx"]!.Value<uint>());ulong originalId=ulong.Parse((string)source["blob_id"]!,CultureInfo.InvariantCulture);
        using var session=new RerunXRSession();await session.OpenLocalAsync(store,default,allowDiagnostics:true);session.MarkPresented(session.SceneRevision);
        var original=new VolumeTile(session.Blobs.Get(originalId)!);Need(original.Format==VolumeTile.F16&&original.Width==dimensions[2]&&original.Height==dimensions[1]&&original.Depth==dimensions[0],"Prepared MRI did not preserve its full original dimensions");
        long cursor=session.Timeline.Current.t;long compared=0;
        for(int width=0;width<3;width++)for(int height=0;height<3;height++)
        {
            if(width==height)continue;int hidden=3-width-height;int selected=dimensions[hidden]/3;
            bool flipX=width%2==0,flipY=height%2!=0;
            var controls=(JObject)source["default_controls"]!.DeepClone();controls["selection"]=new JObject{["width"]=new JObject{["dimension"]=width,["invert"]=flipX},["height"]=new JObject{["dimension"]=height,["invert"]=flipY},["indices"]=new JObject{[hidden.ToString(CultureInfo.InvariantCulture)]=selected},["sliders"]=new JArray(hidden)};
            await session.SetTensorControlsAsync(key,controls,default);session.MarkPresented(session.SceneRevision);
            var entity=session.Scene.Representations.Single(e=>e.Key.Equals(key)&&e.kind=="tensor_panel");var image=new ScalarImageTile(session.Blobs.Get(entity.blob_ids.Single())!);
            Need(image.Width==dimensions[width]&&image.Height==dimensions[height],"Prepared original MRI axes were resized");
            for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++)
            {
                var index=new int[3];index[hidden]=selected;index[width]=flipX?image.Width-1-x:x;index[height]=flipY?image.Height-1-y:y;
                int scalar=(index[0]*dimensions[1]+index[1])*dimensions[2]+index[2];float expected=VolumeTile.Half(original.Bits(scalar));
                Need(BitConverter.SingleToUInt32Bits(image.Scalar(y*image.Width+x))==BitConverter.SingleToUInt32Bits(expected),"Prepared original MRI scalar bits changed");compared++;
            }
            Need(session.Timeline.Current.t==cursor&&session.Scene.Representations.Any(e=>e.kind=="volume"&&e.blob_ids.Contains(originalId)),"MRI query changed geometry clock or original volume");
        }
        Need(session.Hello==null&&TransportTestAccess.Get(session)==null,"Prepared MRI query opened transport");await session.StopLocalQueriesAsync();
        Console.WriteLine("PASS: prepared original MRI "+string.Join("×",dimensions)+"; "+compared+" exact f16→f32 scalar comparisons across six axis pairs, original volume retained, geometry clock unchanged, no socket");
    }
}
