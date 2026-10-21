using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class ResourceCacheChecks
{
 static void Check(bool value,string message){if(!value)throw new Exception(message);}
 static byte[] Frame(string fourcc,int count,ushort minor=0){var frame=new byte[24+count];Encoding.ASCII.GetBytes(fourcc).CopyTo(frame,0);BitConverter.GetBytes(minor).CopyTo(frame,4);BitConverter.GetBytes(count).CopyTo(frame,20);for(int i=0;i<count;i++)frame[24+i]=(byte)(i%251);BitConverter.GetBytes(ResourceContentId.Compute(frame)).CopyTo(frame,8);return frame;}
 static async Task<CachedResource?> Read(DiskResourceCache cache,ResourceCacheScope scope,ulong id){Check(cache.TryRead(scope,id,out var read),"read admission");return await read.WaitAsync(TimeSpan.FromSeconds(5));}
 public static async Task Run(){
 var root=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("Resource cache checks require external RERUN_XR_BUILDS");
 var args=new[]{"tests/fixtures/resource-cache/content-id-goldens.json",Path.Combine(root,"resource-cache-managed",Guid.NewGuid().ToString("N")),"tests/fixtures/meshes.json"};
 var golden=JObject.Parse(File.ReadAllText(args[0]));int count=0;
 foreach(var item in (JArray)golden["cases"]!){var frame=Frame((string)item["fourcc"]!,(int)item["payload_length"]!);Check(BinaryHeader.Read(frame).BlobId==ulong.Parse((string)item["blob_id"]!),"BLAKE3 golden "+item);count++;}
 Console.WriteLine("BLAKE3 independent boundary goldens PASS "+count);
 string path=args[1];Directory.CreateDirectory(path);var scope=new ResourceCacheScope("host","original-store","minor1/content-v1");var other=new ResourceCacheScope("other-host","original-store","minor1/content-v1");var frame0=Frame("MESH",1020);var id=BinaryHeader.Read(frame0).BlobId;
 await using(var unused=new AsyncCache(new DiskResourceCache(path,new ResourceCacheOptions{QuotaBytes=16000}))){var cache=unused.Value;Check(cache.TryStore(scope,frame0),"store");await cache.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));Check(cache.EntryCount==1,"entry");using(var lease=await Read(cache,scope,id)){Check(lease!=null&&lease.Frame.SequenceEqual(frame0),"minor0 exact hit");Check(cache.StagedBytes==frame0.Length,"lease staging accounted");}Check(cache.StagedBytes==0,"lease release");using(var lease=await Read(cache,other,id))Check(lease==null,"host isolation");}
 await using(var reopened=new AsyncCache(new DiskResourceCache(path))){var cache=reopened.Value;using(var lease=await Read(cache,scope,id))Check(lease!=null,"restart persistence");await cache.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));var file=Directory.GetFiles(path,"*.rrxc").Single();var corrupt=File.ReadAllBytes(file);corrupt[^1]^=1;File.WriteAllBytes(file,corrupt);using(var lease=await Read(cache,scope,id))Check(lease==null,"corruption miss");Check(cache.EntryCount==0,"corrupt eviction");Check(cache.TryStore(scope,frame0),"store after corruption");await cache.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));await cache.SetQuotaAsync(100);Check(cache.EntryCount==0&&cache.ResidentBytes==0,"quota eviction");await cache.SetQuotaAsync(16000);Check(cache.TryStore(scope,frame0),"restored quota");await cache.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));cache.Enabled=false;Check(!cache.TryRead(scope,id,out _),"optout read");Check(!cache.TryStore(scope,frame0),"optout store");cache.Enabled=true;await cache.ClearAsync();Check(cache.EntryCount==0,"clear");}
 Console.WriteLine("Persistent cache minor0/restart/corruption/isolation/quota/lease/optout/clear PASS");
 await ResourceCacheBoundaryChecks.Run(Path.Combine(args[1],"boundary"));
 await ResourceCacheSessionChecks.Run(args[2],Path.Combine(args[1],"session"));
 }
 sealed class AsyncCache:IAsyncDisposable{public DiskResourceCache Value;public AsyncCache(DiskResourceCache value){Value=value;}public ValueTask DisposeAsync()=>new(Value.DisposeAsync());}
}
