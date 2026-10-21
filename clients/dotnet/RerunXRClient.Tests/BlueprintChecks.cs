using System;using System.IO;using System.Linq;using Newtonsoft.Json.Linq;using RerunXR.Client;
internal static class BlueprintChecks {
 static void Check(bool value,string message){if(!value)throw new Exception(message);}static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed recorded layout accepted");}
 static JObject Fixture()=>JObject.Parse("""
 {"source":"recording","root_container":10,"views":[{"view_id":1,"class":"Spatial3D","name":"World","space_origin":"/world"},{"view_id":2,"class":"Spatial3D","name":"Robot","space_origin":"/robot"},{"view_id":3,"class":"Spatial2D","space_origin":"/camera"},{"view_id":4,"class":"TimeSeries","space_origin":"/"},{"view_id":5,"class":"Map","space_origin":"/"}],"containers":[{"container_id":10,"kind":"Horizontal","children":[{"container_id":11,"share":3},{"container_id":12,"share":2}]},{"container_id":11,"kind":"Grid","grid_columns":2,"col_shares":[3,2],"row_shares":[1],"children":[{"view_id":1},{"view_id":2}]},{"container_id":12,"kind":"Vertical","row_shares":[2,3],"children":[{"view_id":3},{"container_id":13}]},{"container_id":13,"kind":"Tabs","active_tab":0,"children":[{"view_id":4},{"view_id":5}]}]}
 """);
 static void Near(double actual,double expected){Check(Math.Abs(actual-expected)<1e-12,$"Layout fraction {actual} != {expected}");}
 public static void Run(){var input=Fixture();var layout=BlueprintLayout.Read(input);var rects=layout.Resolve();Check(rects.Count==4&&!rects.ContainsKey(5),"Inactive recorded tab extracted");Near(rects[1].Width,.36);Near(rects[2].X,.36);Near(rects[2].Width,.24);Near(rects[3].X,.6);Near(rects[3].Height,.4);Near(rects[4].Y,.4);Near(rects[4].Height,.6);
  rects=layout.Resolve(new System.Collections.Generic.Dictionary<uint,int>{{13,1}});Check(rects.ContainsKey(5)&&!rects.ContainsKey(4),"Tab override failed");Check(layout.Resolve().ContainsKey(4),"Tab override mutated recorded defaults");
  var zero=Fixture();zero["containers"]![1]!["col_shares"]=new JArray(0,1);rects=BlueprintLayout.Read(zero).Resolve();Check(!rects.ContainsKey(1)&&rects[2].Width==.6,"Zero share changed into visible extraction");
  var maximized=Fixture();maximized["maximized_view"]=5;rects=BlueprintLayout.Read(maximized).Resolve();Check(rects.Count==1&&rects[5].Width==1,"Recorded maximized view ignored");
  foreach(var corrupt in new Action<JObject>[] {v=>v["containers"]![0]!["children"]![0]!["container_id"]=10,v=>v["containers"]![1]!["col_shares"]=new JArray(1),v=>v["containers"]![1]!["col_shares"]=new JArray(-1,2),v=>v["containers"]![3]!["active_tab"]=4,v=>v["views"]![1]!["view_id"]=1,v=>v["containers"]![2]!["children"]![0]!["view_id"]=1}){var bad=Fixture();corrupt(bad);Reject(()=>BlueprintLayout.Read(bad));}
  var scene=new SceneState();var valid=new SceneEntity{view_id=1,entity_idx=7,Parameters=JObject.Parse("{view_from_root:[1,0,0,0,1,0,0,0,1,-10,0,0],view_origin:'/world',view_coordinates:'FLU'}")};scene.Apply(new SceneSnapshot{entities=new[]{valid}});var old=scene.Representations;var badContext=new SceneEntity{view_id=1,entity_idx=7,Parameters=JObject.Parse("{view_from_root:[1,0,0,0,1,0,0,0,1,0,0,0],view_origin:'/robot',view_coordinates:'RRF'}")};Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{badContext}}));Check(ReferenceEquals(old,scene.Representations),"Bad origin mutated accepted scene");
  GroupedDepth();LargeInventory();Documents();NativeSnapshots();Console.WriteLine("PASS: recorded layout shares/grid/tabs/zero-area/maximize, malformed graph atomicity, per-view origin and exact-PTS bounded native overlays");
 }
 static void GroupedDepth(){
  JObject Projection(float x)=>JObject.Parse($$"""{intrinsics:[2,2,1,1],root_from_rdf:[1,0,0,0,1,0,0,0,1,{{x}},0,0],bounds_min:[0,0,0],bounds_max:[20,30,40],depth_range:[0,3],point_fill_ratio:1,colormap:5,color_blob_id:null}""");
  var entity=new SceneEntity{view_id=7,entity_idx=11,kind="depth",blob_ids=new ulong[]{42},Parameters=new JObject{["entity_path"]="/depth",["color_blob_id"]=99,["depth_samples"]=new JArray(new JObject{["blob_id"]=42,["sample_time"]=1700000000000000001L,["projection"]=Projection(10)},new JObject{["blob_id"]=42,["sample_time"]=1700000000000000002L,["projection"]=Projection(20)})}};
  var samples=DepthSamples.Read(entity);Check(samples.Count==2&&samples[0].Blob==samples[1].Blob,"Immutable repeated depth resource lost sample multiplicity");Check(samples[1].SampleTime-samples[0].SampleTime==1,"Depth original i64 PTS lost");Check(DepthProjection.Read(samples[0].Parameters).root_from_rdf[9]==10&&DepthProjection.Read(samples[1].Parameters).root_from_rdf[9]==20,"Per-sample calibration replaced by group metadata");Check(samples.All(sample=>sample.Parameters["color_blob_id"]!.Type==JTokenType.Null),"Old group RGB leaked into unregistered historical sample");
  Check(!new DepthSampleKey(entity.Key,0).Equals(new DepthSampleKey(entity.Key,1)),"Depth sample indirect args alias");
  var scene=new SceneState();scene.Apply(new SceneSnapshot{entities=new[]{entity}});Check(scene.Representations.Count==1,"Grouped depth dropped from actual scene representations");var old=scene.Representations;
  entity.Parameters["depth_samples"]![1]!["blob_id"]=43;Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{entity}}));Check(ReferenceEquals(old,scene.Representations),"Malformed depth group mutated committed scene");entity.Parameters["depth_samples"]![1]!["blob_id"]=42;
  entity.Parameters["depth_samples"]![1]!["sample_time"]=1;Reject(()=>DepthSamples.Read(entity));
 }
 static JObject Overlay(int x)=>JObject.Parse($$"""
 {"source_resolution":[640,480],"target_pts":0,"image_from_pixel":[1,0,0,1,4,8],"overlay_layers":[{"entity_idx":9,"entity_path":"/camera/points","source_kind":"Points2D","source_primitives":1,"primitives":[{"kind":"point","positions":[[{{x}},20]],"rgba":[255,0,0,255],"radius":-3,"closed":false,"source_instance":0}]}]}
 """);
 static void NativeSnapshots(){var cache=new VideoCanvasSnapshots();var key=new PresentationKey(4,7);var basePts=1_700_000_000_000_000_001L;for(var i=0;i<32;i++)cache.Add(key,basePts+i,ImageComposition.ReadNative(Overlay(i)));Check(cache.Count==8&&cache.Bytes>0&&cache.Bytes<=VideoCanvasSnapshots.MaximumBytes,"Native metadata ring not bounded");Check(!cache.TryGet(key,basePts,out _),"Obsolete overlay metadata retained");Check(cache.TryGet(key,basePts+29,out var snapshot)&&snapshot!.Composition.Overlays[0].Primitives[0].Positions[0][0]==29,"Original PTS associated with wrong overlay");Check(!cache.TryGet(key,basePts+40,out _),"Future metadata applied to stale frame");var peer=new PresentationKey(5,7);cache.Add(peer,basePts+29,ImageComposition.ReadNative(Overlay(99)));cache.Remove(key);Check(cache.TryGet(peer,basePts+29,out snapshot)&&snapshot!.Composition.Overlays[0].Primitives[0].Positions[0][0]==99,"One view removed peer metadata");cache.Clear();Check(cache.Count==0&&cache.Bytes==0,"Native snapshot disposal leaked metadata");}
 static void Documents(){
  RecordedDocument Doc(uint id,string path,string text,string type="text/plain")=>RecordedDocument.Read(new JObject{["entity_idx"]=id,["entity_path"]=path,["text"]=text,["media_type"]=type,["truncated"]=false});
  var first=Doc(10,"/a","**alpha**","text/markdown");var second=Doc(11,"/b","<b>literal</b>");
  var sources=new[]{new DocumentSource(11,"/b",second),new DocumentSource(12,"/cleared",null),new DocumentSource(10,"/a",first)};
  var collection=new DocumentCollection(sources);Check(collection.SourceCount==3&&collection.Rows.Length==collection.SourceIds.Length,"Document source membership lost");
  Check(collection.Rows.Contains("<b>alpha</b>")&&collection.Rows.Any(row=>row.Contains("<noparse><</noparse>b>literal")),"Document Markdown or literal escaping changed");
  Check(collection.Rows.Contains("No document at cursor")&&collection.SourceIds.Distinct().Count()==3,"Cleared document hid a peer source");
  var huge=Doc(10,"/a",new string('x',200000));collection=new DocumentCollection(new[]{new DocumentSource(10,"/a",huge),new DocumentSource(11,"/b",second)});Check(collection.TruncatedSources==1&&collection.SourceIds.Contains(11u)&&collection.Text.Contains("literal"),"Large document silently removed a smaller peer");
  Reject(()=>new DocumentCollection(new[]{new DocumentSource(10,"/a",first),new DocumentSource(10,"/a",first)}));
  Reject(()=>new DocumentSource(99,"/a",first));
 }

 static void LargeInventory(){
  var views=new JArray();var children=new JArray();for(uint i=1;i<=10000;i++){views.Add(new JObject{["view_id"]=i,["class"]="TextDocument",["name"]="Document "+i,["space_origin"]="/docs/"+i,["visible"]=i<=32});if(i<=32)children.Add(new JObject{["view_id"]=i});}
  var raw=new JObject{["source"]="auto",["root_container"]=0,["views"]=views,["containers"]=new JArray(new JObject{["container_id"]=0,["kind"]="Vertical",["children"]=children})};
  var layout=BlueprintLayout.Read(raw);Check(layout.Views.Count==10000&&layout.Resolve().Count==32,"Bounded auto subset dropped inactive metadata");
  Reject(()=>layout.Resolve(visibility:new System.Collections.Generic.Dictionary<uint,bool>{{10000,true}}));
  var swapped=layout.Resolve(visibility:new System.Collections.Generic.Dictionary<uint,bool>{{1,false},{10000,true}});Check(swapped.Count==32&&!swapped.ContainsKey(1)&&swapped.ContainsKey(10000),"Inactive source view could not replace an active view");
 }

}
