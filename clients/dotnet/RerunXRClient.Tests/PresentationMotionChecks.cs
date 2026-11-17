using System.Numerics;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class PresentationMotionChecks
{
    sealed class ClockTime:RerunXR.Client.Replay.IReplayTimeSource{public long Ticks{get;set;}public long Frequency=>90000;}
    static void Need(bool value,string message){if(!value)throw new Exception("Presentation motion: "+message);}
    static JObject Fixture()=>new(){["format"]="rerun-xr-motion/1",["binding"]=new JObject{["source_sha256"]="source",["replay_manifest_sha256"]="manifest",["store_id"]="store"},["timeline"]="frame_index",["intervals"]=new JArray(new JObject{["view"]=1,["entity"]=2,["kind"]="points",["blob"]="123",["start"]="9007199254740993",["end"]="9007199254740996",["poses"]=new JArray{new JArray(0,0,0,0,0,0,1,1,1,1, 3,6,9,0,0,0,-1,1,1,1)},["vertices"]=new JArray{new JArray(0,1,0,0)}})};
    static PresentationMotion Read(JObject data)=>new(data,"source","manifest","store");
    static void Reject(JObject data){try{Read(data);}catch(System.IO.InvalidDataException){return;}throw new Exception("Invalid motion admitted");}
    public static void Run(){
        var time=new ClockTime();var clock=new RerunXR.Client.Replay.LocalReplayClock(new TimelineDefinition{name="frame_index",time_type="sequence",range=new long[]{0,100}},time);clock.SetPlaying(true);time.Ticks=1000;
        Need(clock.Cursor==0&&clock.PresentationCursor>0&&clock.PresentationCursor<1,"presentation cursor lost sub-frame progress or changed original cursor");
        decimal firstPresentation=clock.PresentationCursor;time.Ticks=2000;Need(clock.Cursor==0&&clock.PresentationCursor>firstPresentation,"sequence interpolation remained capped at30Hz");clock.SetPlaying(false);time.Ticks=90000;Need(clock.PresentationCursor==clock.Cursor&&clock.Cursor==0,"pause did not restore original sample clock");
        var data=Fixture();var motion=Read(data);var entity=new SceneEntity{view_id=1,entity_idx=2,kind="points"};long t=9007199254740993;
        Need(motion.Find(entity,123,t-1)==null&&motion.Find(entity,124,t)==null,"future or wrong-blob interval escaped identity");
        var interval=motion.Find(entity,123,t)!;Need(interval.Offset(0,t)==Vector3.Zero,"source endpoint changed");
        Need(Vector3.Distance(interval.Offset(0,t+1),new Vector3(1,2,3))<.00001,"exact integer clock midpoint or quaternion shortest path failed");
        Need(Vector3.Distance(interval.Offset(0,t+3),new Vector3(3,6,9))<.00001&&motion.Find(entity,123,t+3)==null,"end boundary extrapolated");
        Need(Vector3.Distance(interval.Offset(0,t+.25m),new Vector3(.25f,.5f,.75f))<.00001,"fractional display interpolation rounded to source index");
        entity.entity_idx=3;Need(motion.Find(entity,123,t)==null,"cross-entity motion admitted");
        data=Fixture();data["binding"]!["store_id"]="other";Reject(data);
        data=Fixture();data["intervals"]![0]!["end"]=(t+7).ToString();Reject(data);
        data=Fixture();data["intervals"]![0]!["vertices"]![0]![0]=1;Reject(data);
        data=Fixture();data["intervals"]![0]!["poses"]![0]![3]=double.NaN;Reject(data);
        data=Fixture();((JArray)data["intervals"]!).Add(data["intervals"]![0]!.DeepClone());Reject(data);
        data=Fixture();data["intervals"]![0]!["placement"]=true;interval=Read(data).Find(new SceneEntity{view_id=1,entity_idx=2,kind="points"},123,t)!;
        Need(Vector3.Distance(Vector3.Transform(Vector3.Zero,interval.PlacementAt(t+1)),new Vector3(1,2,3))<.00001,"placement interpolation failed");
        Console.WriteLine("PRESENTATION_MOTION_PASS exact_clock identity quaternion gaps endpoints malformed_data original_samples_immutable");
    }
}
