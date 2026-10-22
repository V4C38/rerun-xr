using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class CameraProjectionChecks
{
    public static void Run()
    {
        var original=JObject.Parse("{intrinsics:[400,500,123,234],resolution:[640,480],root_from_rdf:[1,0,0,0,1,0,0,0,1,12,13,14]}");
        var camera=CameraProjection.Read(original);
        if(camera.Intrinsics[2]!=123||camera.RootFromRdf[11]!=14)throw new Exception("Camera calibration changed source values");
        void Reject(Action<JObject> mutate){var value=(JObject)original.DeepClone();mutate(value);try{CameraProjection.Read(value);}catch(InvalidDataException){return;}throw new Exception("Malformed camera accepted");}
        Reject(value=>value["intrinsics"]![0]=-1);
        Reject(value=>value["resolution"]![0]=0);
        Reject(value=>value["root_from_rdf"]![0]=0);
        Reject(value=>value["root_from_rdf"]![9]=double.PositiveInfinity);
        Reject(value=>value["resolution"]="640x480");
        Reject(value=>value["root_from_rdf"]![8]="1");
        Reject(value=>value["root_from_rdf"]!.Last!.Remove());
        foreach(var value in new JToken?[]{null,JValue.CreateNull(),new JArray()}){try{CameraProjection.Read(value);}catch(InvalidDataException){continue;}throw new Exception("Missing camera calibration accepted");}
        var tiny=(JObject)original.DeepClone();foreach(var index in new[]{0,4,8})tiny["root_from_rdf"]![index]=.000001;
        CameraProjection.Read(tiny);
        Console.WriteLine("PASS: calibrated camera source and malformed-input checks");
    }
}
