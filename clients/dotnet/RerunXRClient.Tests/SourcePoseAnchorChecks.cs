using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class SourcePoseAnchorChecks
{
    static void Need(bool value,string message){if(!value)throw new Exception("Source pose anchors: "+message);}
    static JObject Fixture()=>new JObject{["format"]="rerun-xr-source-pose-anchors/1",["binding"]=new JObject{["source_sha256"]=new string('a',64),["replay_manifest_sha256"]=new string('b',64),["store_id"]="source"},["timeline"]="timestamp",["entity_path"]="/world/ego",["source_frame"]="world",["maximum_gap_ticks"]="150000000",["range"]=new JArray("1557539924499810048","1557539925499810048"),["evidence"]=new JObject{["rrd_rows_verified"]=2},["samples"]=new JArray(new JObject{["time"]="1557539924499810048",["source_row_id"]=new string('1',32),["translation"]=new JArray(1,2,3)},new JObject{["time"]="1557539925499810048",["source_row_id"]=new string('2',32),["translation"]=new JArray(4,5,6)})};
    static SourcePoseAnchorTrack Read(JObject value)=>new(value,new string('a',64),new string('b',64),"source");
    static void Reject(JObject value){try{Read(value);}catch(InvalidDataException){return;}throw new Exception("Malformed pose sidecar admitted");}
    public static void Run(){
        PresentationMotionChecks.Run();
        var data=Fixture();var track=Read(data);long first=1557539924499810048,last=1557539925499810048;
        Need(!track.TryAt(first-1,out _),"future pose used before first sample");Need(track.TryAt(first,out var p)&&p.SequenceEqual(new float[]{1,2,3}),"wrong original first pose");p[0]=99;Need(track.TryAt(first+1,out p)&&p[0]==1,"result mutation changed source or nanosecond rounding");
        Need(track.TryAt(first+150000000,out _)&&!track.TryAt(first+150000001,out _),"pose gap expiry ignored");Need(track.TryAt(last,out p)&&p[0]==4&&!track.TryAt(last+1,out _),"last sample lifetime escaped source coverage");
        Need(track.TryInterpolatedAt(first+50000000,out p)&&p[0]==1,"interpolation crossed oversized gap");
        var dense=Fixture();dense["samples"]![1]!["time"]=(first+100000000).ToString();dense["range"]![1]=(first+100000000).ToString();var smooth=Read(dense);
        Need(smooth.TryInterpolatedAt(first+50000000,out p)&&p.SequenceEqual(new float[]{2.5f,3.5f,4.5f}),"incorrect interpolated midpoint");
        Need(smooth.TryAt(first+50000000,out p)&&p[0]==1,"presentation interpolation changed original query");
        data=Fixture();data["binding"]!["source_sha256"]=new string('c',64);Reject(data);data=Fixture();data["binding"]!["replay_manifest_sha256"]=new string('d',64);Reject(data);data=Fixture();data["binding"]!["store_id"]="other";Reject(data);
        data=Fixture();data["samples"]![1]!["time"]=first.ToString();Reject(data);data=Fixture();data["samples"]![0]!["translation"]![0]=double.NaN;Reject(data);data=Fixture();data["samples"]![0]!["time"]=first;Reject(data);
        Console.WriteLine("SOURCE_POSE_ANCHORS_PASS exact_integer_clock source_manifest_store_binding latest_at_no_interpolation gap_expiry invalid_values immutable_results");
    }
}
