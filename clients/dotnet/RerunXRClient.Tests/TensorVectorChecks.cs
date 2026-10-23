using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class TensorVectorChecks
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static async Task Run()
    {
        var fixture=JObject.Parse(await File.ReadAllTextAsync("tests/fixtures/tensor-vector-rows.json"));
        string root=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")!,"standalone","tensor-vector-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var manifest=new PackageManifest(Encoding.UTF8.GetBytes((string)fixture["manifest_json"]!),new HashSet<string>{"component_rows_v1","bar_rows_v1"},(string)fixture["manifest_sha256"]!);
            foreach(var file in (JArray)fixture["files"]!){string path=Path.Combine(root,(string)file["path"]!);Directory.CreateDirectory(Path.GetDirectoryName(path)!);await File.WriteAllBytesAsync(path,Convert.FromHexString((string)file["hex"]!));}
            using var store=new LocalPackageStore(root,manifest);await store.VerifyAsync(default);var reader=await PackageComponentReader.OpenAsync(store,2,default);
            var rows=await reader.RangeAsync(-2,0,false,default);
            Check(rows.Count==3&&!rows[0].TensorPresent&&rows[0].Count==0&&rows[1].TensorPresent&&rows[1].Count==0,"Absent tensor and present empty tensor were conflated");
            Check(rows[2].TensorPresent&&rows[2].Key.High==0x8000000000000000UL&&rows[2].Key.Low==9&&BitConverter.DoubleToInt64Bits(rows[2].Number(0))==long.MinValue&&BitConverter.DoubleToInt64Bits(rows[2].Number(1))==0x7ff8000000000042,"Tensor vector bits or unsigned original RowId changed");
            string pack=Path.Combine(root,manifest.Files[0].Path);byte[] original=await File.ReadAllBytesAsync(pack),bad=(byte[])original.Clone();bad[4]=2;await File.WriteAllBytesAsync(pack,bad);
            try{await reader.RangeAsync(-2,-2,false,default);throw new Exception("Invalid tensor presence accepted");}catch(InvalidDataException){}
            await File.WriteAllBytesAsync(pack,original);
        }finally{Directory.Delete(root,true);}
        Console.WriteLine("PASS: independent tensor-vector golden retains missing/empty distinction, IEEE bits and original unsigned RowIds");
    }
}
