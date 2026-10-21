using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor {
 /// <summary>Exact SDK-authored mapping regression. Sensor values are explicitly synthetic.</summary>
 [InitializeOnLoad] public static class ComponentMappingReplayVerification {
  const string Active="rerunxr.mapping.active",Deadline="rerunxr.mapping.deadline";
  static int stage,index,stable,pixels;static long revision;static Task request;static uint stateView;static string repeated;static uint source;
  static JToken[] go2Samples;static JObject go2Reference,syntheticReference;
  static readonly long[] Seeks={15,0,5,10,15,5,15};
  static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"component-mappings");
  static ComponentMappingReplayVerification(){EditorApplication.update+=Update;}
  public static void Run(){SessionState.SetBool("rerunxr.mapping.go2",false);RunCommon();}
  public static void RunGo2(){SessionState.SetBool("rerunxr.mapping.go2",true);RunCommon();}
  static void RunCommon(){Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
  static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Component mappings: "+message);}
  static bool Settled(CategoricalPanelRenderer panel)=>panel.Interactive&&panel.GetComponent<CanvasGroup>().alpha>.99f;
  static void Queue(WorkspacePresenter p,object payload){revision=p.Session.SceneRevision;stable=0;request=p.Session.SendAsync(payload,CancellationToken.None);}
  static StateTimelinePanelRenderer States(WorkspacePresenter p)=>p.StatePanels.Single(v=>v.ViewId==stateView);
  static void Seek(WorkspacePresenter p,long time)=>Queue(p,new{type="time_request",timeline="frame",t=time,mode="paused"});
  static void Update(){if(!SessionState.GetBool(Active,false))return;try {
   Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"deadline stage "+stage+" seek "+index);
   if(!EditorApplication.isPlaying)return;
   var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");if(!p.Ready||p.Session?.ActiveTimeline==null)return;
   if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
   if(SessionState.GetBool("rerunxr.mapping.go2",false)){UpdateGo2(p);return;}
   if(stage==0){if(p.StatePanels.Count()!=1||p.BarPanels.Count()!=1)return;stateView=p.StatePanels.Single().ViewId;Seek(p,15);stage=1;return;}
   if(p.Loading||p.Session.SceneRevision<=revision||!Settled(States(p))||!Settled(p.BarPanels.Single())||++stable<3)return;
   if(stage==1){var panel=States(p);Queue(p,new{type="categorical_view_request",view_id=stateView,epoch=panel.Data.Epoch,controls=new{window=new[]{-1L,20L},lane_offset=0}});stage=2;return;}
   if(stage==2){Verify(p);var state=States(p);Need(state.Data.WindowStart==-1&&state.Data.WindowEnd==20,"authored control window");string snapshot=JsonConvert.SerializeObject(state.Data);if(index==0)repeated=snapshot;else if(index==4||index==6)Need(snapshot==repeated,"repeat seek changed original row provenance");
    if(index==0){pixels+=Capture(state,"mapped-states.png");pixels+=Capture(p.BarPanels.Single(),"mapped-bars.png");var ray=RayAt(state.transform,new Vector2(153,182));state.Pointer(ray,true,true);Need(state.Captured,"Mappings pointer did not capture");state.Pointer(ray,false,false);Need(!state.Captured,"Mappings pointer did not release");Need(state.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t=>t.text.Contains("/sensors/points")&&t.text.Contains(state.Data.MappingDiagnostics[0].InstructionId)),"Named mapping diagnostic not visible");}
    if(++index<Seeks.Length){Seek(p,Seeks[index]);return;}Finish(true,null);
   }
  }catch(Exception error){Debug.LogException(error);Finish(false,error.ToString());}}
  static void UpdateGo2(WorkspacePresenter p){
   if(go2Reference==null){go2Reference=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_MAPPING_REFERENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"mappings-next/source/go2.reference.json")));var rows=(JArray)go2Reference["samples"][(string)go2Reference["timeline"]];var selected=rows.GroupBy(v=>(string)v["path"]).SelectMany(g=>{var transitions=new List<JToken>();string previous=null;foreach(var row in g){double value=(double)row["values"][0]["value"];string bits=value==0?"zero":(string)row["values"][0]["bits"];if(bits!=previous&&!double.IsNaN(value)&&!double.IsInfinity(value))transitions.Add(row);previous=bits;}Need(transitions.Count>0,"Go2 source has no finite states");return new[]{0,transitions.Count/2,transitions.Count-1}.Distinct().Select(i=>transitions[i]);}).ToArray();go2Samples=selected.Concat(selected.Reverse().Take(4)).ToArray();}
   var row=go2Samples[index];long time=(long)row["time"];string timeline=(string)go2Reference["timeline"];
   if(stage==0){if(p.StatePanels.Count()!=1)return;stateView=p.StatePanels.Single().ViewId;Queue(p,new{type="time_request",timeline,t=time,mode="paused"});stage=1;return;}
   if(p.Loading||p.Session.SceneRevision<=revision||!Settled(States(p))||++stable<3)return;
   var panel=States(p);
   if(stage==1){Queue(p,new{type="categorical_view_request",view_id=stateView,epoch=panel.Data.Epoch,controls=new{window=new[]{time-1,time+1},lane_offset=0}});stage=2;return;}
   Need(panel.Data.Lanes.Length==8&&panel.MappingDiagnosticCount==0,"actual Go2 mapped layout");
   var lanes=panel.Data.Lanes.Where(l=>l.EntityPath==(string)row["path"]).ToArray();Need(lanes.Length==2&&lanes.Select(l=>l.InstructionId).Distinct().Count()==2,"original Go2 source instructions");
   foreach(var lane in lanes){var phase=lane.Phases.Single(f=>f.SourceRowId==(string)row["row_id"]&&f.Content!=null);Need(phase.SourceStart==time&&!phase.SourceStatic,"original Go2 clock changed");long actual=BitConverter.DoubleToInt64Bits(double.Parse(phase.Content.Value,CultureInfo.InvariantCulture));long expected=unchecked((long)ulong.Parse((string)row["values"][0]["bits"],NumberStyles.HexNumber,CultureInfo.InvariantCulture));Need(actual==expected||((actual&long.MaxValue)==0&&(expected&long.MaxValue)==0),"original Go2 scalar label changed");Need(lane.ComponentSources.Any(c=>c.Origin=="recording"&&c.StoreId==(string)go2Reference["source_store_id"]&&c.Component=="Scalars:scalars"),"Go2 source provenance changed");}
   if(index==0)pixels+=Capture(panel,"actual-go2-mappings.png");if(++index==go2Samples.Length){Finish(true,null);return;}row=go2Samples[index];Queue(p,new{type="time_request",timeline,t=(long)row["time"],mode="paused"});stage=1;
  }
  static Ray RayAt(Transform panel,Vector2 local){Vector3 point=panel.TransformPoint(new Vector3(local.x,local.y,0));return new Ray(point-panel.forward*.2f,panel.forward);}
  static void Verify(WorkspacePresenter p){
   if(syntheticReference==null)syntheticReference=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("RERUN_XR_MAPPING_REFERENCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"mappings-next/source/synthetic.reference.json")));
   var originals=new HashSet<string>(syntheticReference["source_rows"].Select(r=>(string)r["row_id"]));
   var state=States(p);Need(state.Data.Lanes.Length==6&&state.Data.TotalLanes==6,"valid instruction lanes lost");Need(state.MappingDiagnosticCount==1,"pinned invalid selector did not preserve valid siblings");
   source=state.Data.Lanes.First().EntityIndex;Need(state.Data.Lanes.All(l=>l.EntityIndex==source&&l.EntityPath=="/sensors/points"),"fabricated source identities");Need(state.Data.Lanes.Select(l=>l.InstructionId).Distinct().Count()==4,"original instruction UUIDs collapsed");
   foreach(var lane in state.Data.Lanes){Need(lane.Phases.All(f=>f.SourceRowId!=null&&originals.Contains(f.SourceRowId)),"original transition RowIds missing");if(lane.Selector==".x"||lane.Selector==".z"){
     float factor=lane.Selector==".x"?1:10;
     Need(lane.Phases.Length==(lane.SourceInstance==0?5:4),"ragged source/default lane shape");
     if(lane.SourceInstance==0)Need(lane.Phases[0].SourceStatic&&lane.Phases[0].SourceStart==null&&lane.Phases[0].Content?.Value=="900","view default acquired a fabricated sensor time");
     else Need(lane.Phases.All(f=>!f.SourceStatic),"missing default instance was invented");
     Need(double.Parse(lane.Phases.Single(f=>f.SourceStart==0).Content.Value,CultureInfo.InvariantCulture)==factor*(lane.SourceInstance==0?1:2),"original first selected value");
     Need(lane.Phases.Single(f=>f.SourceStart==0).Content.Color.SequenceEqual(lane.Selector==".x"?new byte[]{220,80,100,255}:new byte[]{60,180,210,255}),"instruction-scoped original RGBA");
     Need(lane.Phases.Single(f=>f.SourceStart==10).Content==null,"original Clear not respected");
     double final=lane.Selector==".x"?(lane.SourceInstance==0?5:6):(lane.SourceInstance==0?50:100);Need(double.Parse(lane.Phases.Single(f=>f.SourceStart==15).Content.Value,CultureInfo.InvariantCulture)==final,"original last selected value");
    }else{Need(lane.Phases.Length==2&&lane.Phases[0].SourceStatic&&lane.Phases[0].SourceStart==null&&lane.Phases[0].End==10&&lane.Phases[1].Content==null,"blueprint value clear lifetime");Need(lane.Phases[0].Content.Value=="900"||lane.Phases[0].Content.Value=="800","original blueprint value");}}
   var bar=p.BarPanels.Single();Need(bar.Data.Charts.Length==2&&bar.Data.Charts.Select(c=>c.InstructionId).Distinct().Count()==2,"bar mapping UUIDs collapsed");Need(bar.Data.Charts.All(c=>c.EntityPath=="/sensors/tensor"),"bar source identity");foreach(var chart in bar.Data.Charts){Need(originals.Contains(chart.SourceRowId)&&chart.ComponentSources.Length>0,"bar provenance");}
  }
  static int Capture(CategoricalPanelRenderer panel,string filename){
   var root=new GameObject("Independent mapping capture");var camera=root.AddComponent<Camera>();camera.transform.SetPositionAndRotation(panel.transform.position-panel.transform.forward*.8f,panel.transform.rotation);camera.orthographic=true;camera.orthographicSize=235*panel.transform.lossyScale.y;camera.nearClipPlane=.01f;camera.farClipPlane=4;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var item in layers)item.Key.gameObject.layer=28;camera.cullingMask=1<<28;
   var target=new RenderTexture(720,470,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D image=null;try{Canvas.ForceUpdateCanvases();foreach(var text in panel.GetComponentsInChildren<TMPro.TMP_Text>())text.ForceMeshUpdate();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;image=new Texture2D(720,470,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,720,470),0,0);image.Apply();}finally{RenderTexture.active=previous;}
    File.WriteAllBytes(Path.Combine(Output,filename),image.EncodeToPNG());int count=image.GetPixels32().Count(c=>Math.Max(c.r,Math.Max(c.g,c.b))-Math.Min(c.r,Math.Min(c.g,c.b))>20&&Math.Max(c.r,Math.Max(c.g,c.b))>35);Need(count>100,"production mapped geometry has no colored pixels");
    if(panel is StateTimelinePanelRenderer state){for(int i=0;i<state.Data.Lanes.Length;i++){var phase=state.Data.Lanes[i].Phases.FirstOrDefault(f=>f.Content!=null&&f.End>f.Start);if(phase==null)continue;float x=-194+(float)((state.Data.Fraction(phase.Start)+state.Data.Fraction(phase.End))*.5)*524;float y=170-i*40-33;var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(new Vector3(x,y,0)));Color expected=new Color32(phase.Content.Color[0],phase.Content.Color[1],phase.Content.Color[2],phase.Content.Color[3]);if(QualitySettings.activeColorSpace==ColorSpace.Linear)expected=expected.linear;var actual=image.GetPixel(Mathf.Clamp((int)screen.x,0,719),Mathf.Clamp((int)screen.y,0,469));Need(Mathf.Max(Mathf.Abs(actual.r-expected.r),Mathf.Abs(actual.g-expected.g),Mathf.Abs(actual.b-expected.b))<.035f,"mapped phase GPU color differs from original wire RGBA lane "+i);count++;}}
    return count;
   }finally{if(image!=null)UnityEngine.Object.DestroyImmediate(image);foreach(var item in layers)if(item.Key!=null)item.Key.gameObject.layer=item.Value;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);}
  }
  static void Finish(bool passed,string error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{passed,error,source=SessionState.GetBool("rerunxr.mapping.go2",false)?"Original Go2 source chunks; SDK-authored presentation only":"explicitly synthetic original SDK mapping fixture",seeks=index,pixels,physical_headset=false},Formatting.Indented));EditorApplication.isPlaying=false;EditorApplication.Exit(passed?0:1);}
 }
}
