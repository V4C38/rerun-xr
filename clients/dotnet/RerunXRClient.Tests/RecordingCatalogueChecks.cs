using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class RecordingCatalogueChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed recording catalogue accepted");}
    public static void Run(byte[] manifestBytes,HashSet<string> supported)
    {
        var manifest=new PackageManifest(manifestBytes,supported);
        long bytes=manifestBytes.LongLength+manifest.Files.Values.Sum(f=>f.Length);
        var entry=new JObject{["manifest_sha256"]=manifest.Identity,["title"]="机器人 🦾",["description"]="Original source recording",["license"]="CC0-1.0",["source_url"]="https://example.org/source",["package_url"]="https://example.org/immutable/",["download_bytes"]=bytes.ToString(CultureInfo.InvariantCulture),["payload_minor"]=manifest.PayloadMinor,["required_features"]=new JArray(manifest.RequiredFeatures)};
        RecordingCatalogue Read(JToken value)=>new(Encoding.UTF8.GetBytes(new JObject{["schema"]=1,["recordings"]=new JArray(value)}.ToString(Formatting.None)));
        var catalogue=Read(entry);var valid=catalogue.Entries.Single();
        valid.ValidateManifest(manifestBytes);
        Check(valid.Identity==manifest.Identity&&valid.Title=="机器人 🦾"&&valid.CompatibilityIssue(supported)==null,"Catalogue lost source metadata or compatibility");
        Check(catalogue.Entries is not RecordingCatalogueEntry[]&&valid.RequiredFeatures is not string[],"Catalogue exposes mutable arrays");
        void Bad(Action<JObject> change){var copy=(JObject)entry.DeepClone();change(copy);Reject(()=>Read(copy));}
        Bad(v=>v["download_bytes"]=bytes);Bad(v=>v["download_bytes"]="01");Bad(v=>v["download_bytes"]="-1");Bad(v=>v["download_bytes"]="9223372036854775808");
        Bad(v=>v["package_url"]="http://example.org/data/");Bad(v=>v["package_url"]="https://example.org/data/?token=secret");Bad(v=>v["package_url"]="https://user:password@example.org/data/");Bad(v=>v["package_url"]="file:///tmp/source/");Bad(v=>v["package_url"]="https://example.org/data");
        Bad(v=>v["license"]=" ");Bad(v=>v["manifest_sha256"]=new string('a',63));Bad(v=>v["unexpected"]=true);Bad(v=>v.Remove("source_url"));Bad(v=>v["required_features"]=new JArray("a","a"));
        Reject(()=>new RecordingCatalogue(new byte[RecordingCatalogue.MaximumBytes+1]));
        Reject(()=>new RecordingCatalogue(Encoding.UTF8.GetBytes(new JObject{["schema"]=1,["recordings"]=new JArray(entry,entry)}.ToString())));
        var future=(JObject)entry.DeepClone();future["payload_minor"]=2;Check(Read(future).Entries.Single().CompatibilityIssue(supported)!=null,"Future payload advertised compatible");
        var missing=(JObject)entry.DeepClone();missing["required_features"]=new JArray("future_provider");Check(Read(missing).Entries.Single().CompatibilityIssue(supported)!=null,"Unsupported catalogue feature advertised compatible");
        var wrongSize=(JObject)entry.DeepClone();wrongSize["download_bytes"]=(bytes+1).ToString(CultureInfo.InvariantCulture);Reject(()=>Read(wrongSize).Entries.Single().ValidateManifest(manifestBytes));
        var wrongHash=(JObject)entry.DeepClone();wrongHash["manifest_sha256"]=new string('a',64);Reject(()=>Read(wrongHash).Entries.Single().ValidateManifest(manifestBytes));
        var wrongFeatures=(JObject)entry.DeepClone();wrongFeatures["required_features"]=new JArray(manifest.RequiredFeatures.Concat(new[]{"extra"}));Reject(()=>Read(wrongFeatures).Entries.Single().ValidateManifest(manifestBytes));
        var large=(JObject)entry.DeepClone();large["download_bytes"]="9007199254740993";Check(Read(large).Entries.Single().DownloadBytes==9007199254740993,"Catalogue size passed through floating point");
        Check(RecordingCatalogue.DownloadUri("http://127.0.0.1:9876/catalogue.json").IsLoopback,"Loopback verification URL rejected");
        Console.WriteLine("PASS: bounded immutable catalogue, exact sizes, compatibility, URL validation and pinned manifest agreement");
    }
}
