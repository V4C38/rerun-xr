using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
internal static class LiveChecks
{
    public static void Run()
    {
static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed live facts accepted");}
var timeline=new TimelineView();timeline.Synchronize(100,200,100);
const long epoch=1_700_000_000_000_000_001;
timeline.Apply(new TimeSnapshot{timeline="recording",t=epoch,mode="follow_live",speed=1,ts_server=200});
Check(timeline.Cursor(1000,true)==epoch,"Follow-live extrapolated past newest delivered sample");
timeline.Apply(new TimeSnapshot{timeline="frame",t=17,mode="follow_live",speed=1,ts_server=200});Check(timeline.Cursor(1000,false,30)==17,"Sequence live cursor extrapolated");
Reject(()=>timeline.Apply(new TimeSnapshot{mode="invented"}));Check(timeline.Current.t==17,"Malformed time mutated authoritative facts");
timeline.Apply(new TimeSnapshot{t=epoch,mode="playing",speed=1,ts_server=200});Check(timeline.Cursor(101,true)==epoch+1_000_000_000,"Recorded playback interpolation changed");
var catalog=new LiveSourceCatalog();
JObject Source(ulong revision,string state,bool ready=false)=>new JObject{{"type","source_state"},{"source_id","robot"},{"revision",revision},{"state",state},{"transport_ready",ready},{"reason",JValue.CreateNull()},{"upstream_history_complete",JValue.CreateNull()}};
Check(catalog.Apply(Source(1,"connecting")),"Initial source rejected");Check(catalog.Apply(Source(2,"streaming",true)),"Streaming source rejected");
Check(!catalog.Apply(Source(1,"failed")),"Stale source rewound status");Check(!catalog.Apply(Source(2,"streaming",true)),"Duplicate source was not idempotent");Reject(()=>catalog.Apply(Source(2,"failed")));
Reject(()=>catalog.Apply(Source(3,"failed",true)));Check(catalog.Sources["robot"].Phase==LiveSourcePhase.Streaming,"Malformed status mutated state");
Check(catalog.Apply(Source(3,"reconnecting")),"Reconnect state rejected");Check(catalog.Apply(Source(4,"resync_required")),"Resync requirement hidden");Check(catalog.Sources["robot"].UpstreamHistoryComplete==null,"Unknown proxy history fabricated complete");
var hello=new JObject{{"extensions",new JArray("live")}};Check((string?)LiveSourceCatalog.FollowRequest(hello,true)["mode"]=="follow_live","Explicit follow control missing");Check((string?)LiveSourceCatalog.FollowRequest(hello,false)["mode"]=="paused","Explicit follow exit missing");
try{LiveSourceCatalog.FollowRequest(new JObject(),true);throw new Exception("Unnegotiated live accepted");}catch(InvalidOperationException){}
var recording=JObject.Parse("{\"store_id\":\"same\",\"history_truncated\":false,\"timelines\":[{\"name\":\"recording\",\"time_type\":\"temporal\",\"range\":[1700000000000000001,1700000000000000009],\"playback_rate\":30}],\"entities\":[{\"entity_idx\":42}],\"image_activity\":[\"retained\"]}");
var update=JObject.Parse("{\"store_id\":\"same\",\"revision\":1,\"history_truncated\":true,\"upstream_history_complete\":null,\"timelines\":[{\"name\":\"recording\",\"time_type\":\"temporal\",\"range\":[1700000000000000005,1700000000000000017],\"playback_rate\":30}]}");
var delta=LiveRecordingDelta.Read(recording,update);Check(delta.Timelines[0].Bounds.End==epoch+16,"Live range lost i64 precision");Check(JToken.DeepEquals(delta.Recording["entities"],recording["entities"]),"Live metadata discarded source catalog");Check(delta.Recording["image_activity"]!=null,"Incremental metadata discarded other metadata");Check((bool)recording["history_truncated"]! ==false,"Incremental parsing mutated prior recording");
var malformed=(JObject)update.DeepClone();malformed["store_id"]="other";Reject(()=>LiveRecordingDelta.Read(recording,malformed));malformed=(JObject)update.DeepClone();malformed["timelines"]![0]!["range"]=new JArray(3,2);Reject(()=>LiveRecordingDelta.Read(recording,malformed));malformed=(JObject)update.DeepClone();malformed["history_truncated"]=false;Reject(()=>LiveRecordingDelta.Read(delta.Recording,malformed));
var catalogCurrent=(JObject)recording.DeepClone();catalogCurrent["entities"]=new JArray(new JObject{{"path","/world/z"},{"entity_idx",7}});
var catalogUpdate=(JObject)update.DeepClone();catalogUpdate["entities"]=new JArray(new JObject{{"path","/world/a"},{"entity_idx",8}},new JObject{{"path","/world/z"},{"entity_idx",7}});
Check((uint)LiveRecordingDelta.Read(catalogCurrent,catalogUpdate).Recording["entities"]![1]!["entity_idx"]! ==7,"Live insertion changed old source identity");
catalogUpdate["entities"]![1]!["entity_idx"]=9;Reject(()=>LiveRecordingDelta.Read(catalogCurrent,catalogUpdate));
var prefs=new Prefs();var a=new PresentationPreferences(prefs,"app/a");var b=new PresentationPreferences(prefs,"app/b");a.SaveMapScale(.03f);a.SavePlaybackSpeed(2);Check(a.MapScale(1)==.03f&&b.MapScale(1)==1,"Application map scales collided");Check(b.PlaybackSpeed()==1&&a.PlaybackSpeed()==2,"Application replay speeds collided");Check(prefs.Keys.TrueForAll(key=>!key.Contains("app/a")&&!key.Contains("app/b")&&!key.Contains("token")),"Preference keys leaked source/session identity");
foreach(float speed in new float[]{.5f,1,2,3,5,10})
{
    a.SavePlaybackSpeed(speed);Check(new PresentationPreferences(prefs,"app/a").PlaybackSpeed()==speed,"Saved speed did not round trip");
    timeline.Apply(new TimeSnapshot{t=epoch,mode="playing",speed=speed,ts_server=200});
    Check(timeline.Cursor(101,true)==epoch+(long)(speed*1_000_000_000d),"Host time extrapolation lost selectable speed");
    Check(new ReplayResumePoint("original","recording",epoch,"playing",speed).Speed==speed,"Transport resume lost speed");
}
foreach(float speed in new float[]{0,.75f,4,16,float.NaN,float.PositiveInfinity})
{
    try{a.SavePlaybackSpeed(speed);throw new Exception("Unsupported speed preference accepted");}catch(ArgumentOutOfRangeException){}
    Reject(()=>timeline.Apply(new TimeSnapshot{speed=speed}));
}
var session=new RerunXRSession();Check(session.Timeline.Current.mode=="paused"&&session.LiveSources.Sources.Count==0,"New session silently followed/restored source facts");session.Dispose();
LiveTransportChecks.Run();
Console.WriteLine("PASS: authoritative live cursor, source lifecycle/resync, negotiation, atomic precise metadata and per-application preferences");

    }
sealed class Prefs:IPresentationPreferenceStore {readonly Dictionary<string,float> values=new();public List<string> Keys=>new(values.Keys);public float GetFloat(string key,float fallback)=>values.TryGetValue(key,out var value)?value:fallback;public void SetFloat(string key,float value)=>values[key]=value;}

}
