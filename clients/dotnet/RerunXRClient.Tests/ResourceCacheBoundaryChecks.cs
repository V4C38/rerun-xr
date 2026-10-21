using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client;
static class ResourceCacheBoundaryChecks
{
 static void Need(bool value,string why){if(!value)throw new Exception("Cache boundary: "+why);}
 static byte[] Frame(int length,ushort minor=0){var frame=new byte[24+length];Encoding.ASCII.GetBytes("MESH").CopyTo(frame,0);BitConverter.GetBytes(minor).CopyTo(frame,4);BitConverter.GetBytes(length).CopyTo(frame,20);frame[^1]=(byte)length;BitConverter.GetBytes(ResourceContentId.Compute(frame)).CopyTo(frame,8);return frame;}
 static async Task<CachedResource?> Read(DiskResourceCache cache,ResourceCacheScope scope,ulong id){Need(cache.TryRead(scope,id,out var task),"read queue");return await task;}
 public static async Task Run(string path){
  Directory.CreateDirectory(path);var scope=new ResourceCacheScope("origin","source/store","wire");var a=Frame(200);var b=Frame(300,1);var c=Frame(400);ulong ai=BinaryHeader.Read(a).BlobId,bi=BinaryHeader.Read(b).BlobId,ci=BinaryHeader.Read(c).BlobId;
  var cache=new DiskResourceCache(path,new ResourceCacheOptions{QuotaBytes=2000,StagingBytes=1024,MaximumEntries=2});
  try{
   Need(cache.TryStore(scope,a)&&cache.TryStore(scope,b),"stores");await cache.FlushAsync();
   using(var hit=await Read(cache,scope,ai))Need(hit!=null,"LRU touch");Need(cache.TryStore(scope,c),"third store");await cache.FlushAsync();Need(cache.EntryCount==2,"entry bound");using(var miss=await Read(cache,scope,bi))Need(miss==null,"least recent evicted");
   using(var lease=await Read(cache,scope,ci)){Need(lease!=null,"staging read");Need(!cache.TryStore(scope,Frame(700)),"staging reference admission bound");}
   var arbitrary=(byte[])a.Clone();BitConverter.GetBytes(123UL).CopyTo(arbitrary,8);Need(cache.TryStore(scope,arbitrary),"arbitrary queue");await cache.FlushAsync();using(var miss=await Read(cache,scope,123))Need(miss==null,"arbitrary non-content ID persisted");
   using(var readonlyCache=new Wrapper(new DiskResourceCache(path,new ResourceCacheOptions{ReadOnly=true}))){using(var hit=await Read(readonlyCache.Value,scope,ai))Need(hit!=null,"read-only hit");Need(readonlyCache.Value.Status.Contains("Read-only"),"read-only status");await readonlyCache.Value.ClearAsync();Need(cache.EntryCount==2,"read-only clear removed owned entries");}
   cache.Enabled=false;Need(!cache.TryStore(scope,a),"disabled writes");cache.Enabled=true;
   using var canceled=new CancellationTokenSource();canceled.Cancel();Need(cache.TryRead(scope,ai,out var canceledRead,canceled.Token),"cancel admission");using(var noRead=await canceledRead)Need(noRead==null,"canceled read performed");
   var directoryEntries=Directory.GetFiles(path,"*.rrxc");var orphan=directoryEntries[0]+".0123456789abcdef0123456789abcdef.tmp";File.WriteAllBytes(orphan,new byte[50]);
  }finally{await cache.DisposeAsync();}
  var reopened=new DiskResourceCache(path);try{await reopened.FlushAsync();Need(Directory.GetFiles(path,"*.tmp").Length==0,"crash orphan cleanup");}finally{await reopened.DisposeAsync();}
  var bad=Path.Combine(path,"not-a-directory");File.WriteAllText(bad,"ordinary unrelated file");var fallback=new DiskResourceCache(bad);try{await fallback.FlushAsync();Need(fallback.Status.Contains("unavailable"),"unavailable diagnostic");Need(File.ReadAllText(bad)=="ordinary unrelated file","fallback touched foreign file");}finally{await fallback.DisposeAsync();}
  var offPath=Path.Combine(path,"disabled-initially");var off=new DiskResourceCache(offPath,new ResourceCacheOptions{Enabled=false});try{await off.FlushAsync();Need(!Directory.Exists(offPath),"disabled cache touched disk");off.Enabled=true;Need(off.TryStore(scope,a),"enable after initial optout");await off.FlushAsync();Need(off.EntryCount==1,"deferred initialization did not persist");}finally{await off.DisposeAsync();}
  var readOnlyPath=Path.Combine(path,"absent-readonly");var absent=new DiskResourceCache(readOnlyPath,new ResourceCacheOptions{ReadOnly=true});try{await absent.FlushAsync();Need(!Directory.Exists(readOnlyPath),"read-only cache created directory");}finally{await absent.DisposeAsync();}
  Console.WriteLine("Cache LRU/entry/staging bounds, canonical identity, read-only, cancellation, orphan cleanup and disk-unavailable fallback PASS");
 }
 sealed class Wrapper:IDisposable{public DiskResourceCache Value;public Wrapper(DiskResourceCache value){Value=value;}public void Dispose()=>Value.DisposeAsync().GetAwaiter().GetResult();}
}
