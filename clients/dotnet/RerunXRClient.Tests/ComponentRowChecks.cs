using System.Buffers.Binary;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class ComponentRowChecks
{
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
            var textReader=await PackageComponentReader.OpenAsync(store,(uint)extra[1]!["directory_file"]!,default);
            var text=(await textReader.RangeAsync(0,0,false,default)).Single();
            Check(text.Text(0)=="Pa"&&text.Text(1)=="中文😀"&&text.Text(2)=="","Normalized source strings changed");
            var colorReader=await PackageComponentReader.OpenAsync(store,(uint)extra[2]!["directory_file"]!,default);
            var color=(await colorReader.RangeAsync(-5,-5,false,default)).Single();
            Check(color.Encoding=="rgba8"&&color.Bytes.AsSpan(4).SequenceEqual(new byte[]{255,48,48,255}),"Source color channels changed");
            // A page with a valid checksum still has to agree with its declared original-row ordering.
            var index=manifest.Files.Values.First(f=>f.Path.EndsWith("000001.idx"));string indexPath=Path.Combine(root,index.Path);
            byte[] corrupt=File.ReadAllBytes(indexPath);corrupt.AsSpan(32,24).CopyTo(corrupt.AsSpan(72,24));File.WriteAllBytes(indexPath,corrupt);
            try{await reader.RangeAsync(-5,10,false,default);throw new Exception("Unordered source row page accepted");}catch(InvalidDataException){}
        }
        finally{Directory.Delete(root,true);}
        Console.WriteLine("PASS: original component RowId ties, bit-exact f64/gaps, paged bootstrap, query admission and cancellation");
    }
}
