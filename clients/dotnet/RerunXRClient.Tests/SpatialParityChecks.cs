using System;using System.IO;using System.Linq;using Newtonsoft.Json.Linq;using RerunXR.Client;
static class SpatialParityChecks {
 static int checks;
 static void Need(bool value,string why){if(!value)throw new Exception("Spatial parity: "+why);checks++;}
 static JObject Presentation()=>new JObject{{"axis_length",1},{"axis_length_fallback",false},{"axis_scene_fallback",false},{"axis_fallback_scale",.05},{"source_frames",1},{"show_frame",true},{"axis_frames",new JArray{new JObject{{"root_from_axes",new JArray(1,0,0,0,1,0,0,0,1,4,2,3)},{"frame","original_frame"},{"source_instance",0}}}}};
 static JObject Parameters()=>new JObject{{"archetypes",new JArray("rerun.archetypes.LineStrips3D")},{"axes_draws",new JArray{new JObject{{"blob_id",99UL},{"presentation",Presentation()}}}}};
 public static void Run(){
  var scene=new SceneState();SceneSnapshot Snapshot(JObject value)=>new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=7,view_id=3,kind="lines",blob_ids=new[]{98UL,99UL},Parameters=value}}};
  var valid=Parameters();scene.Apply(Snapshot(valid));var before=scene.Representations;var draws=AxisPresentation.ReadDraws(valid,new[]{98UL,99UL});Need(draws.Length==1&&draws[0].Key==99&&draws[0].Value.RootFromAxes[0][9]==4,"mixed native strips and axes must bind only their declared immutable blob");
  void Reject(JObject value){try{scene.Apply(Snapshot(value));}catch(InvalidDataException){Need(ReferenceEquals(before,scene.Representations),"invalid axes metadata replaced the current scene");return;}throw new Exception("Malformed transform axes accepted");}
  foreach(var mutate in new Action<JObject>[] {
   p=>p["axes_draws"]![0]!["blob_id"]=100,
   p=>((JArray)p["axes_draws"]!).Add(p["axes_draws"]![0]!.DeepClone()),
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]=new JArray(),
   p=>p["axes_draws"]![0]!["presentation"]!["axis_length"]=0,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_length"]=double.NaN,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_scene_fallback"]="false",
   p=>p["axes_draws"]![0]!["presentation"]!["axis_fallback_scale"]=-1,
   p=>p["axes_draws"]![0]!["presentation"]!["source_frames"]=0,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!["source_instance"]=-1,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!["source_instance"]=4294967296L,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!["root_from_axes"]![0]=double.PositiveInfinity,
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!["root_from_axes"]=new JArray(1,0),
   p=>p["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!["frame"]=new string('x',16385)
  }){var invalid=Parameters();mutate(invalid);Reject(invalid);}
  var tooMany=Parameters();var template=tooMany["axes_draws"]![0]!["presentation"]!["axis_frames"]![0]!;tooMany["axes_draws"]![0]!["presentation"]!["axis_frames"]=new JArray(Enumerable.Range(0,AxisPresentation.MaximumFrames+1).Select(_=>template.DeepClone()));Reject(tooMany);
  var golden=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_SPATIAL_PARITY_GOLDEN")??"tests/fixtures/spatial-parity.json"));foreach(var row in golden["cases"]!){var bytes=Convert.FromHexString((string)row["frame_hex"]!);var tile=new LineTile(bytes);Need(tile.Strips==row["strips"]!.Count(),"independent LINE strip count");Need(tile.MaxWorldRadius>=0&&tile.MaxScreenRadius>=0,"bounded signed radii");var bad=(byte[])bytes.Clone();bad[32]=255;try{new LineTile(bad);throw new Exception("Invalid LINE flags accepted");}catch(InvalidDataException){checks++;}}
  Console.WriteLine("PASS spatial parity typed per-blob axes, bounded frames, strict malformed/atomic scenes and independent LINE wire; checks="+checks);
 }
}
