using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class TextCaseChecks
{
    public static void Run(string path)
    {
        var fixture=PackageManifest.ParseObject(File.ReadAllBytes(path));
        var table=new LocalTextCaseTable((JObject)fixture["table"]!);
        int count=0;
        foreach(var row in (JArray)fixture["cases"]!)
        {
            string source=(string)row["source"]!,expected=(string)row["lowercase"]!;
            if(table.LowercaseFilter(source)!=expected)throw new Exception("Prepared Unicode lowercase differs from native: "+source);
            if(table.UppercaseSeverity(source)!=(string)row["uppercase"]!)throw new Exception("Prepared Unicode uppercase differs from native: "+source);
            count++;
        }
        try{table.LowercaseFilter(new string('x',257));throw new Exception("Oversized filter accepted");}catch(ArgumentException){}
        try{table.LowercaseFilter("\ud800");throw new Exception("Unpaired surrogate filter accepted");}catch(ArgumentException){}
        var malformed=(JObject)fixture["table"]!.DeepClone();
        ((JArray)malformed["context"]!).Insert(1,malformed["context"]![0]!.DeepClone());
        try{_=new LocalTextCaseTable(malformed);throw new Exception("Overlapping case context accepted");}catch(InvalidDataException){}
        Console.WriteLine($"PASS: prepared Unicode log-filter lowercase matches {count} native cases, including contextual sigma, expansions, astral scalars and malformed/admission rejection");
    }
}
