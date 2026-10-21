using RerunXR.Client;
using Newtonsoft.Json.Linq;
using System.IO;
internal static class PickChecks
{
 public static void Run(){
  var tap=new TapGesture();tap.Begin(0,1,0,0,0);if(!tap.Release(.199,1,.009,0,0))throw new Exception("Short stationary pinch did not tap");
  tap.Begin(0,1,0,0,0);if(tap.Release(.201,1,0,0,0))throw new Exception("Long pinch became tap");
  tap.Begin(0,1,0,0,0);tap.Move(.05,1,.011,0,0);if(tap.Release(.1,1,0,0,0))throw new Exception("Moved grab became tap after returning");
  tap.Begin(0,1,0,0,0);if(tap.Release(.1,2,0,0,0))throw new Exception("Changed tracked device became tap");
  tap.Begin(0,1,0,0,0);tap.Cancel();if(tap.Release(.1,1,0,0,0))throw new Exception("Lost tracking became tap");
  var hit=new PickResult(ulong.MaxValue,new PresentationKey(2,3),"/points","/world",PickPrimitiveKind.Point,17,2,ulong.MaxValue,new[]{1d,2d,3d},.75,long.MinValue,ulong.MaxValue);
  var changed=hit.Position;changed[0]=99;if((double)hit.SelectionRequest()["hit"]!["pos"]![0]! !=1)throw new Exception("Pick source position was mutable");
  var selected=JObject.Parse("{\"type\":\"selection\",\"request_id\":18446744073709551615,\"offer_id\":18446744073709551615,\"view_id\":2,\"entity_idx\":3,\"entity_path\":\"/points\",\"space_origin\":\"/world\",\"timeline\":\"time\",\"t\":-9223372036854775808,\"hit\":{\"kind\":\"point\",\"primitive_index\":17,\"pose_index\":2,\"blob_id\":18446744073709551615,\"pos\":[1,2,3]},\"components\":[{\"component\":\"Points3D:positions\",\"preview\":true,\"value\":[[1,2,3]]}],\"truncated\":false,\"rate\":{\"rate_class\":\"points\",\"class_cap\":10,\"hz\":7,\"effective_hz\":7,\"source_hz\":30,\"delivered_hz\":7}}");
  var source=new SourceSelection(selected);if(source.RequestId!=ulong.MaxValue||source.OfferId!=ulong.MaxValue||source.Time!=long.MinValue||source.Rate!.Effective!=7)throw new Exception("Selection integer precision lost");
  foreach(var mutate in new Action<JObject>[] {x=>x["offer_id"]=-1,x=>x["offer_id"]=null,x=>x["hit"]!["pos"]=new JArray(1,2),x=>x["rate"]!["effective_hz"]=11,x=>x["view_id"]=-1,x=>x["components"]=new JArray(Enumerable.Repeat(new JObject{{"component","a"}},65)),x=>x["rate"]!["hz"]=0}){var invalid=(JObject)selected.DeepClone();mutate(invalid);try{_=new SourceSelection(invalid);throw new Exception("Malformed selection accepted");}catch(InvalidDataException){}}
  var scene=new SceneState();var snapshot=new SceneSnapshot{selection_offer=JToken.FromObject(ulong.MaxValue),timeline="frame",t=0};scene.Apply(snapshot);if(scene.SelectionOffer!=ulong.MaxValue)throw new Exception("Offered scene precision lost");snapshot.selection_offer=JToken.FromObject(-1);try{scene.Apply(snapshot);throw new Exception("Invalid offer accepted");}catch(InvalidDataException){}if(scene.SelectionOffer!=ulong.MaxValue)throw new Exception("Rejected offer partially committed scene");
  selected["hit"]=null;_=new SourceSelection(selected);selected["rate"]=null;_=new SourceSelection(selected);
  NullHitSessionChecks.Run().GetAwaiter().GetResult();
  Console.WriteLine("PASS: tap/grab/tracking separation, immutable view-origin hits, exact u64/i64 and bounded typed selection/rate controls");
 }
}
