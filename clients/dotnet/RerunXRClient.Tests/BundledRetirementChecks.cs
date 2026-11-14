using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class BundledRetirementChecks
{
    static void Need(bool value,string message){if(!value)throw new Exception(message);}
    public static void Run()
    {
        var scratch=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??Path.GetTempPath(),"bundled-retirement-"+Guid.NewGuid().ToString("N"));
        var root=Path.Combine(scratch,"BundledRecordings");Directory.CreateDirectory(root);
        var active=new string('a',64);var obsolete=new string('b',64);var borrowed=new string('c',64);var imported=new string('d',64);var linked=new string('e',64);
        string Add(string id,string hash){var p=Path.Combine(root,id,hash);Directory.CreateDirectory(p);File.WriteAllText(Path.Combine(p,"owned.txt"),"fixture");return p;}
        var current=Add("go2-moving",active);var old=Add("go2-moving",obsolete);var reader=Add("urdf",borrowed);var custom=Add("custom-import",imported);
        var outside=Path.Combine(scratch,"custom-source");Directory.CreateDirectory(outside);File.WriteAllText(Path.Combine(outside,"source.txt"),"preserve");
        var link=Path.Combine(root,"arkit-scenes",linked);Directory.CreateDirectory(Path.GetDirectoryName(link)!);Directory.CreateSymbolicLink(link,outside);
        var catalogue=new Dictionary<string,string>{{"go2-moving",active}};
        try {
            var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"));var manifest=new PackageManifest(Encoding.UTF8.GetBytes((string)fixture["manifest_json"]!),new HashSet<string>{"scene_v1"});
            foreach(var entry in (JArray)fixture["files"]!){var path=Path.Combine(reader,(string)entry["path"]!);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,Convert.FromHexString((string)entry["hex"]!));}
            using var store=new LocalPackageStore(reader,manifest);
            Need(BundledCacheRetirement.Retire(root,catalogue,active,()=>false,default).Count==0,"Stale source generation retired caches");
            var removed=BundledCacheRetirement.Retire(root,catalogue,active,()=>true,default);
            Need(removed.SequenceEqual(new[]{old})&&!Directory.Exists(old),"Obsolete owned cache was not retired exactly");
            Need(Directory.Exists(current)&&Directory.Exists(reader)&&Directory.Exists(custom)&&File.Exists(Path.Combine(outside,"source.txt")),"Current/custom/leased/linked source was deleted");
            using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
            var verification=Task.Run(()=>store.VerifyAsync(default,_=>{entered.Set();release.Wait();}));
            Need(entered.Wait(TimeSpan.FromSeconds(10)),"Verification worker never started");store.Dispose();
            try {Need(BundledCacheRetirement.Retire(root,catalogue,active,()=>true,default).Count==0&&Directory.Exists(reader),"Disposed store's borrowed worker lost its root lease");}
            finally {release.Set();}
            try{verification.GetAwaiter().GetResult();}catch(OperationCanceledException){}
            Need(BundledCacheRetirement.Retire(root,catalogue,active,()=>true,default).SequenceEqual(new[]{reader}),"Completed reader did not release inactive cache");
            Need(Directory.Exists(current)&&Directory.Exists(custom)&&File.Exists(Path.Combine(outside,"source.txt")),"Retirement crossed ownership scope");
            Console.WriteLine("PASS: bundled cache retirement source generation, active/custom/link preservation and borrowed-reader lifecycle");
        } finally {Directory.Delete(link);Directory.Delete(scratch,true);}
    }
}
