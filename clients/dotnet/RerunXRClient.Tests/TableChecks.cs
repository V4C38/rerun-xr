using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class TableChecks
{
 public static void Run(){
  JObject Summary()=>new(){["timeline"]=JValue.CreateNull(),["range"]=JValue.CreateNull(),["not_null"]=JValue.CreateNull(),["latest_at"]=false,["auto_scroll"]=true,["selected_columns"]=JValue.CreateNull()};
  var descriptor=new JObject{["version"]=1,["epoch"]="table_epoch",["timeline"]="recording",["cursor"]=1700000000000000001L,["navigation_only"]=false,["source_ids"]=new JArray(4),["query"]=Summary()};
  var d=TablePanel.Read(18,4,descriptor);if(d.Cursor!=1700000000000000001L||d.Sources[0]!=4)throw new Exception("Table descriptor lost source/clock");
  JObject Column(bool component)=>new(){["id"]=component?"component:/a:Scalars:scalars":"time:recording",["entity_idx"]=component?4:JValue.CreateNull(),["entity_path"]=component?"/a":JValue.CreateNull(),["component"]=component?"Scalars:scalars":JValue.CreateNull(),["timeline"]=component?JValue.CreateNull():"recording",["datatype"]=component?"List(Float64)":"TimestampNs",["static_data"]=false};
  JObject Cell(string text,bool missing=false)=>new(){["text"]=text,["null"]=missing,["instances"]=missing?0:1,["truncated"]=false,["source_time"]=missing?JValue.CreateNull():1700000000000000001L,["source_row_id"]=missing?JValue.CreateNull():"row_00000000000000000000000000000001"};
  var wire=new JObject{["type"]="table_page",["view_id"]=18,["request_id"]=3,["epoch"]="table_epoch",["page"]=new JObject{["version"]=1,["timeline"]="recording",["time_type"]="temporal",["column_count"]=2,["column_offset"]=0,["columns"]=new JArray{Column(false),Column(true)},["rows"]=new JArray{new JObject{["time"]=1700000000000000001L,["cells"]=new JArray{Cell("1700000000000000001"),Cell("[0.25]")}},new JObject{["time"]=1700000000000000002L,["cells"]=new JArray{Cell("1700000000000000002"),Cell("",true)}}},["has_before"]=false,["has_after"]=true,["previous"]=JValue.CreateNull(),["next"]=1700000000000000002L,["scanned_candidates"]=3,["query"]=Summary(),["diagnostic"]=JValue.CreateNull()}};
  foreach(var row in (JArray)wire["page"]!["rows"]!){row["cells"]![0]!["source_time"]=JValue.CreateNull();row["cells"]![0]!["source_row_id"]=JValue.CreateNull();}
  var timestamp=(JObject)wire.DeepClone(); timestamp["page"]!["rows"]![0]!["cells"]![0]!["text"]="2023-11-14T22:13:20.000000001Z";
  var decoded=TablePage.Read(StrictJson.ControlObject(timestamp.ToString()));
  if(decoded.Rows[0].Cells[0].Text!="2023-11-14T22:13:20.000000001Z")throw new Exception("Clock preview string changed during control decoding");
  var parsed=TablePage.Read(wire);if(parsed.Rows[0].Time!=1700000000000000001L||parsed.Rows[1].Cells[1].Null!=true||parsed.Rows[0].Cells[1].SourceTime!=1700000000000000001L||parsed.Columns[1].EntityIndex!=4)throw new Exception("Table typed cells/provenance differ");
  void Reject(Action<JObject> edit){var copy=(JObject)wire.DeepClone();edit(copy);try{TablePage.Read(copy);}catch(InvalidDataException){return;}throw new Exception("Malformed table admitted");}
  Reject(v=>v["page"]!["rows"]![0]!["time"]=1700000000000000001.0);Reject(v=>v["page"]!["rows"]![1]!["time"]=1700000000000000000L);Reject(v=>v["page"]!["rows"]![0]!["cells"]=new JArray());Reject(v=>v["page"]!["rows"]![1]!["cells"]![1]!["text"]="not null");Reject(v=>v["page"]!["rows"]![0]!["cells"]![1]!["text"]=new string('x',513));Reject(v=>v["page"]!["rows"]![0]!["cells"]![1]!["source_row_id"]="fake");Reject(v=>v["page"]!["columns"]![1]!["entity_idx"]=-1);Reject(v=>v["page"]!["columns"]![1]!["entity_path"]=JValue.CreateNull());Reject(v=>v["page"]!["columns"]![1]!["id"]="time:recording");Reject(v=>v["page"]!["next"]=JValue.CreateNull());Reject(v=>v["page"]!["column_count"]=1);Reject(v=>v["page"]!["scanned_candidates"]=130);Reject(v=>v["page"]!["time_type"]="guess");
  Reject(v=>{var rows=(JArray)v["page"]!["rows"]!;while(rows.Count<129)rows.Add(rows[0]!.DeepClone());});
  var clear=(JObject)wire.DeepClone();var clearCell=clear["page"]!["rows"]![0]!["cells"]![1]!;clearCell["text"]="[]";clearCell["instances"]=0;clearCell["source_time"]=JValue.CreateNull();clearCell["source_row_id"]=JValue.CreateNull();clearCell["derived_clear"]=true;if(!TablePage.Read(clear).Rows[0].Cells[1].DerivedClear)throw new Exception("SDK clear provenance missing");Reject(v=>v["page"]!["rows"]![0]!["cells"]![1]!["derived_clear"]=true);
  var scene=new SceneState();SceneEntity Entity(JObject table,uint view=18)=>new(){entity_idx=4,view_id=view,kind="table",Parameters=new JObject{["table"]=table}};
  scene.Apply(new SceneSnapshot{entities=new[]{Entity(descriptor)}});var committed=scene.Entities;var invalid=(JObject)descriptor.DeepClone();invalid["source_ids"]=new JArray(5);try{scene.Apply(new SceneSnapshot{entities=new[]{Entity(invalid)}});throw new Exception("Invalid table scene committed");}catch(InvalidDataException){}if(!ReferenceEquals(committed,scene.Entities))throw new Exception("Rejected table changed scene");
  try{scene.Apply(new SceneSnapshot{entities=Enumerable.Range(0,9).Select(i=>Entity(descriptor,(uint)i)).ToArray()});throw new Exception("Table admission unbounded");}catch(InvalidDataException){}
  Console.WriteLine("Table exact-clock/null/type/provenance + malformed/allocation/transaction checks PASS");
 }
}
