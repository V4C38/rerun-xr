using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;
internal static class DerivedPosePlotChecks
{
    public static void Run(){
        void Need(bool condition,string message){if(!condition)throw new Exception(message);}
        var source=new JObject{{"schema",1},{"derived",true},{"timeline","time"},{"unit","m"},{"entity_path","/world/camera_lowres"},{"source_sha256","3460e6d41abaf6f65800d93b99cd9c78f86256f66a4a124acaa9c3275f9222a0"},{"samples",new JArray(new JObject{{"t","8312877000000"},{"xyz",new JArray(1,2,3)}},new JObject{{"t","8312977000000"},{"xyz",new JArray(2,4,6)}},new JObject{{"t","8313977000000"},{"xyz",new JArray(4,8,12)}})}};
        var plot=new DerivedPosePlot(source);var frame=plot.Query(8312877000000,8313977000000,640);
        Need(frame.Series.Length==3&&frame.Series[0].Times.SequenceEqual(new long[]{8312877000000,8312977000000,8313977000000}),"Derived pose clock changed");
        Need(frame.Series[2].Values!.SequenceEqual(new float[]{3,6,12})&&frame.Series[0].Breaks![2],"Derived translation or gap changed");
        Need(frame.ToTile().Series.Length==3&&frame.Diagnostics.Single().Contains("Derived"),"Typed plot lost provenance");
        var narrow=plot.Query(8312900000000,8313000000000,640);Need(narrow.Series.All(series=>series.Times.Length==1)&&narrow.Series[1].Values![0]==4,"Derived plot window did not filter original times");
        void Reject(JObject input){try{new DerivedPosePlot(input);throw new Exception("Invalid derived camera plot accepted");}catch(InvalidDataException){}}
        var bad=(JObject)source.DeepClone();bad["unit"]="pixels";Reject(bad);
        bad=(JObject)source.DeepClone();bad["samples"]![1]!["t"]="8312877000000";Reject(bad);
        bad=(JObject)source.DeepClone();bad["samples"]![1]!["xyz"]=new JArray(1,2);Reject(bad);
        Console.WriteLine("PASS pose-derived plots preserve integer clocks, translations, gaps, viewport and provenance");
    }
}
