using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using ZstdSharp;
using ZstdSharp.Unsafe;

static class BundledArchiveChecks
{
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    public static void RunPrepared(string indexPath,string archives)
    {
        string root=Path.Combine(Path.GetTempPath(),"rerun-real-bundles-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var index=JObject.Parse(File.ReadAllText(indexPath));
            foreach(var entry in index["recordings"]!)
            {
                string id=(string)entry["id"]!;string destination=Path.Combine(root,id);
                BundledReplayArchive.Extract(Path.Combine(archives,(string)entry["archive_file"]!),destination,
                    (long)entry["archive_bytes"]!,(string)entry["archive_sha256"]!,(long)entry["unpacked_bytes"]!,
                    (string)entry["manifest_sha256"]!,CancellationToken.None);
                Console.WriteLine("PASS: exact real bundled archive extraction "+id+" original bytes="+entry["unpacked_bytes"]);
            }
        }
        finally {Directory.Delete(root,true);}
    }
    public static void Run()
    {
        BundledRetirementChecks.Run();
        string root=Path.Combine(Path.GetTempPath(),"rerun-bundles-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            byte[] payload=Enumerable.Range(0,200000).Select(i=>(byte)(i%251)).ToArray();
            byte[] manifest=Encoding.UTF8.GetBytes(new JObject { ["files"]=new JArray(new JObject { ["path"]="blobs/original.pack",["length"]=payload.Length,["sha256"]=Hash(payload) }) }.ToString());
            var valid=new[]{("manifest.json",manifest),("blobs/original.pack",payload)};
            void Case(string name,(string,byte[])[] files,bool accept,long? total=null,Func<byte[],byte[]>? mutate=null,CancellationToken cancellation=default,bool trailer=false,int window=0,bool wrongHash=false,Action<double>? onProgress=null)
            {
                using var raw=new MemoryStream();using(var writer=new BinaryWriter(raw,Encoding.UTF8,true))
                {
                    writer.Write(Encoding.ASCII.GetBytes("RXBA0001"));writer.Write((uint)files.Length);
                    foreach(var (path,data) in files){byte[] text=Encoding.UTF8.GetBytes(path);writer.Write((ushort)text.Length);writer.Write((ulong)data.Length);writer.Write(SHA256.HashData(data));writer.Write(text);writer.Write(data);}
                }
                if(trailer)raw.WriteByte(42);
                using var compressor=new Compressor(10);if(window!=0)compressor.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog,window);compressor.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag,1);
                byte[] compressed=compressor.Wrap(raw.ToArray()).ToArray();if(mutate!=null)compressed=mutate(compressed);
                string archive=Path.Combine(root,name+".zst"),destination=Path.Combine(root,name);File.WriteAllBytes(archive,compressed);
                bool succeeded=false;var reported=new List<double>();
                var metrics=new ExampleLoadMetrics();
                try { BundledReplayArchive.Extract(archive,destination,compressed.Length,wrongHash?new string('f',64):Hash(compressed),total??files.Sum(f=>(long)f.Item2.Length),Hash(manifest),cancellation,value=>{reported.Add(value);onProgress?.Invoke(value);},metrics);succeeded=true; }
                catch(Exception error) when(!accept && (error is IOException||error is InvalidDataException||error is OperationCanceledException||error is ZstdException))
                { if(name=="large-window")Check(error.Message.Contains("memory",StringComparison.OrdinalIgnoreCase)||error.Message.Contains("window",StringComparison.OrdinalIgnoreCase),"Oversized window did not fail at decoder admission: "+error.Message); }
                Check(succeeded==accept,"Bundle admission differed: "+name);
                if(!accept)Check(!Directory.Exists(destination),"Failed bundle left partial content: "+name);
                else {Check(reported.Count>=4&&reported[^1]==1&&reported.All(v=>v>=0&&v<=1)&&reported.Zip(reported.Skip(1)).All(pair=>pair.First<=pair.Second),"Extraction progress is not measured, monotonic and complete");Check(File.ReadAllBytes(Path.Combine(destination,"blobs/original.pack")).SequenceEqual(payload),"Original package bits changed");Check((long?)metrics.Snapshot()["bytes"]?["archive_read"]==compressed.Length,"Archive hash did not consume exactly one complete compressed stream");}
            }
            Case("valid",valid,true);
            Case("traversal",new[]{("manifest.json",manifest),("../escape",payload)},false);
            Case("absolute",new[]{("manifest.json",manifest),("/escape",payload)},false);
            Case("backslash",new[]{("manifest.json",manifest),("blobs\\escape",payload)},false);
            Case("duplicate",new[]{("manifest.json",manifest),("MANIFEST.JSON",manifest)},false);
            Case("inventory",new[]{("manifest.json",manifest),("other.pack",payload)},false);
            Case("bomb",valid,false,1);
            Case("trailer",valid,false,trailer:true);
            Case("large-window",new[]{("manifest.json",manifest),("huge",new byte[9*1024*1024])},false,window:24);
            Case("truncated",valid,false,mutate:bytes=>bytes[..^3]);
            Case("checksum",valid,false,mutate:bytes=>{bytes[^1]^=1;return bytes;});
            Case("wrong-compressed-hash",valid,false,wrongHash:true);
            Case("compressed-trailer",valid,false,mutate:bytes=>bytes.Concat(new byte[]{42}).ToArray());
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();Case("cancelled",valid,false,cancellation:cancelled.Token);
            using var during=new CancellationTokenSource();Case("cancelled-during-extraction",valid,false,cancellation:during.Token,onProgress:_=>during.Cancel());
            Check(!File.Exists(Path.Combine(root,"escape")),"Archive escaped extraction root");
            Console.WriteLine("PASS: bounded streaming zstd bundles retain original files; reject traversal, collisions, inventory mismatch, bombs, truncation, corruption and cancellation without partial extraction");
        }
        finally {Directory.Delete(root,true);}
    }
}
