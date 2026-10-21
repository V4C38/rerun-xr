using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class GraphChecks
{
 public static void Run(){
  JObject Node(uint entity,string id)=>new(){["entity_idx"]=entity,["instance"]=0,["id"]=id,["label"]=id,["rgba"]=new JArray(1,2,3,255),["position"]=new JArray(10,20),["radius"]=4,["fixed"]=true,["implicit"]=false};
  var graph=new JObject{["sample_times"]=new JObject{["4"]=1700000000000000001L,["5"]=JValue.CreateNull()},["version"]=1,["revision"]=7,["settled"]=true,["nodes"]=new JArray{Node(4,"a"),Node(4,"b"),Node(5,"a")},["edges"]=new JArray{new JObject{["entity_idx"]=4,["instance"]=0,["source"]=0,["target"]=1,["directed"]=true}}};
  var parsed=GraphPanel.Parse(19,4,graph);if(parsed.Nodes.Length!=3||parsed.Nodes[2].EntityIndex!=5||!parsed.Edges[0].Directed||parsed.Revision!=7||parsed.SampleTimes[4]!=1700000000000000001L)throw new Exception("Graph source identities/styles differ");
  void Reject(Action<JObject> mutation){var copy=(JObject)graph.DeepClone();mutation(copy);try{GraphPanel.Parse(19,4,copy);}catch(InvalidDataException){return;}throw new Exception("Malformed graph admitted");}
  Reject(g=>g["nodes"]![0]!["position"]=new JArray(1));Reject(g=>g["nodes"]![0]!["position"]![0]=double.PositiveInfinity);Reject(g=>g["nodes"]![0]!["rgba"]![0]=256);Reject(g=>g["nodes"]![0]!["id"]="");Reject(g=>g["nodes"]![0]!["label"]=new string('x',4097));Reject(g=>g["nodes"]![1]!["id"]="a");Reject(g=>g["edges"]![0]!["target"]=3);Reject(g=>g["edges"]![0]!["target"]=2);Reject(g=>g["edges"]![0]!["source"]=-1);Reject(g=>g["edges"]![0]!["directed"]=1);Reject(g=>g["version"]=2);Reject(g=>g["revision"]=1.5);
  Reject(g=>g["visual_bounds"]=new JArray(0,0,1,2));Reject(g=>g["background"]=new JArray(1,2,300,4));Reject(g=>g["nodes"]![0]!["interactive"]=3);
  Reject(g=>g["sample_times"]!["4"]=1.5);Reject(g=>g["sample_times"]!["4"]="1700000000000000001");
  Reject(g=>{var nodes=(JArray)g["nodes"]!;while(nodes.Count<=GraphPanel.MaxNodes)nodes.Add(Node(4,"n"+nodes.Count));});
  var filtered=parsed.VisibleSources(id=>id==5);if(filtered.Nodes.Length!=1||filtered.Nodes[0].EntityIndex!=5||filtered.Edges.Length!=0||parsed.Nodes.Length!=3)throw new Exception("Graph source hide remapped source IDs or retained edges");
  var state=new SceneState();SceneEntity Entity(JObject g,uint view=19)=>new(){entity_idx=4,view_id=view,kind="graph",Parameters=new JObject{["graph"]=g}};
  state.Apply(new SceneSnapshot{entities=new[]{Entity(graph)}});var accepted=state.Entities;
  var invalid=(JObject)graph.DeepClone();invalid["edges"]![0]!["target"]=99;try{state.Apply(new SceneSnapshot{entities=new[]{Entity(invalid)}});throw new Exception("Malformed graph scene committed");}catch(InvalidDataException){}if(!ReferenceEquals(accepted,state.Entities))throw new Exception("Rejected graph changed scene");
  try{state.Apply(new SceneSnapshot{entities=Enumerable.Range(0,17).Select(i=>Entity(graph,(uint)i)).ToArray()});throw new Exception("Aggregate graph panels escaped bound");}catch(InvalidDataException){}
  Console.WriteLine("Graph bounded typed snapshots: source IDs/direction +malformed/admission/rollback cases PASS");
 }
}
