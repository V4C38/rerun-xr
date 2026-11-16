using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;

static class PackageLoadingIntegrityChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static async Task Reject(Func<Task> action){try{await action();}catch(InvalidDataException){return;}throw new Exception("Corrupt lazy package data was accepted");}
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    sealed class Fixture:IDisposable
    {
        public readonly string Root;
        public readonly PackageManifest Manifest;
        public readonly ulong BlobId;
        public readonly byte[] Blob;
        public const uint Pack=20,Index=21,Directory=22;
        public Fixture(int unusedBytes=1024*1024)
        {
            Root=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new Exception("Run through scripts/dev"),"loading-integrity",Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Root);
            var source=JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"));
            var metadata=JObject.Parse((string)source["manifest_json"]!);
            foreach(var item in source["files"]!){var path=Path.Combine(Root,(string)item["path"]!);System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,Convert.FromHexString((string)item["hex"]!));}
            void Add(uint id,string path,byte[] bytes)
            {
                string full=Path.Combine(Root,path);System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);File.WriteAllBytes(full,bytes);
                ((JArray)metadata["files"]!).Add(new JObject{["id"]=id,["path"]=path,["length"]=bytes.Length,["sha256"]=Hash(bytes)});
            }
            Blob=Convert.FromHexString((string)JObject.Parse(File.ReadAllText("tests/fixtures/images.json"))["frame_hex"]!);
            BinaryPrimitives.WriteUInt32LittleEndian(Blob.AsSpan(16),0);
            BlobId=ResourceContentId.Compute(Blob);BinaryPrimitives.WriteUInt64LittleEndian(Blob.AsSpan(8),BlobId);
            var pack=new byte[Blob.Length+unusedBytes];Blob.CopyTo(pack,0);Add(Pack,"blobs/data-0000.pack",pack);
            var index=new byte[96];Encoding.ASCII.GetBytes("RXPK").CopyTo(index,0);
            BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(4),1);BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(6),1);
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(8),32);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(12),64);BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16),1);
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(32),BlobId);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(40),Pack);BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(44),(uint)Blob.Length);
            Blob.AsSpan(0,4).CopyTo(index.AsSpan(56));BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(60),BinaryPrimitives.ReadUInt16LittleEndian(Blob.AsSpan(4)));
            SHA256.HashData(Blob).CopyTo(index,64);Add(Index,"blobs/index-0000.idx",index);
            Add(Directory,"blobs/directory.json",Encoding.UTF8.GetBytes(new JObject{["pages"]=new JArray(new JObject{["file_id"]=Index,["first"]=BlobId.ToString("x16"),["last"]=BlobId.ToString("x16"),["count"]=1})}.ToString(Formatting.None)));
            for(uint i=30;i<40;i++)Add(i,"metadata/eviction-"+i+".json",Encoding.UTF8.GetBytes("{}"));
            Manifest=new PackageManifest(Encoding.UTF8.GetBytes(metadata.ToString(Formatting.None)),new HashSet<string>{"scene_v1"});
        }
        public LocalPackageStore Open()=>LocalPackageStore.OpenBundled(Root,Manifest,Manifest.Identity);
        public void Flip(uint file,int offset){string path=Path.Combine(Root,Manifest.Files[file].Path);using var stream=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);stream.Position=offset;int value=stream.ReadByte();stream.Position=offset;stream.WriteByte((byte)(value^1));}
        public void Dispose(){System.IO.Directory.Delete(Root,true);}
    }
    public static async Task Run()
    {
        using(var fixture=new Fixture())
        {
            try{using var rejected=LocalPackageStore.OpenBundled(fixture.Root,fixture.Manifest,new string('f',64));throw new Exception("Unpinned bundled manifest accepted");}catch(InvalidDataException){}
            fixture.Flip(Fixture.Pack,fixture.Blob.Length+17);
            using var store=fixture.Open();
            Check(store.AuthenticateOnRead,"Bundled store did not enable authentication");
            var reader=await PackageAssetReader.OpenAsync(store,Fixture.Directory,default);
            var blob=await reader.ReadBlobAsync(fixture.BlobId,default);
            Check(blob.SequenceEqual(fixture.Blob),"Validated range changed blob bytes");
            Check(store.HashBytesRead==0&&store.RangeBytesRead<4096,"Blob lookup hashed unused pack data");
            Check(store.HashFileCount==2,"Directory and index were not independently authenticated");
            Check((await reader.ReadBlobAsync(fixture.BlobId,default)).SequenceEqual(blob),"Unused future corruption blocked the initial blob");
            await Reject(()=>store.ReadAsync(Fixture.Pack,0,1,default));
            await Reject(()=>store.VerifyAsync(default));
            Check(store.ReservedReadBytes==0,"Failed authentication leaked read admission");
        }
        foreach(uint file in new uint[]{0,2,5,Fixture.Directory,Fixture.Index,Fixture.Pack})
        {
            using var fixture=new Fixture();fixture.Flip(file,0);using var store=fixture.Open();
            await Reject(()=>store.ReadAsync(file,0,1,default));
            Check(store.ReservedReadBytes==0,"Corrupt member leaked admission");
        }
        using(var fixture=new Fixture())
        {
            fixture.Flip(Fixture.Pack,fixture.Blob.Length-1);using var store=fixture.Open();var reader=await PackageAssetReader.OpenAsync(store,Fixture.Directory,default);
            await Reject(()=>reader.ReadBlobAsync(fixture.BlobId,default));
            Check(store.HashBytesRead==0,"Corrupt blob triggered a containing-pack scan");
        }
        using(var fixture=new Fixture())
        {
            using var store=fixture.Open();var file=fixture.Manifest.Files[0];
            var first=await store.ReadAsync(0,7,17,default);long hashes=store.HashFileCount,bytes=store.HashBytesRead;
            var slices=await Task.WhenAll(Enumerable.Range(0,32).Select(_=>store.ReadAsync(0,7,17,default)));
            Check(slices.All(slice=>slice.SequenceEqual(first))&&store.HashFileCount==hashes&&store.HashBytesRead==bytes,"Retained-handle reads repeated hashing or mixed offsets");
            for(uint id=30;id<40;id++)await store.ReadAsync(id,0,2,default);
            await store.ReadAsync(0,7,17,default);
            Check(store.HashFileCount==hashes+11&&store.HashBytesRead==bytes+file.Length,"Evicted handle retained authentication state");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            try{await store.ReadAsync(Fixture.Pack,0,1,cancelled.Token);throw new Exception("Canceled authentication completed");}catch(OperationCanceledException){}
            await store.ReadAsync(Fixture.Pack,0,1,default);
            Check(store.ReservedReadBytes==0,"Canceled authentication leaked admission");
            store.Dispose();try{await store.ReadAsync(0,0,1,default);throw new Exception("Disposed store read succeeded");}catch(ObjectDisposedException){}
        }
        using(var fixture=new Fixture(32*1024*1024))
        {
            using var store=fixture.Open();using var cancellation=new CancellationTokenSource();
            var cancelThread=new Thread(()=>{if(SpinWait.SpinUntil(()=>store.HashBytesRead>0,TimeSpan.FromSeconds(10)))cancellation.Cancel();});
            cancelThread.Start();
            try{await store.ReadAsync(Fixture.Pack,0,1,cancellation.Token);throw new Exception("Cancellation during file hashing was ignored");}catch(OperationCanceledException){}
            finally{cancelThread.Join();}
            Check(store.HashFileCount==0&&store.ReservedReadBytes==0,"Partial authentication was cached or leaked admission");
            await store.ReadAsync(Fixture.Pack,0,1,default);
            Check(store.HashFileCount==1&&store.ReservedReadBytes==0,"Canceled authentication could not be retried");
        }
        Console.WriteLine("PASS: demand-authenticated members and indexed blobs, deferred unused corruption, handle eviction, concurrent offsets and cancellation");
    }
}
