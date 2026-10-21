#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor {
/// <summary>Independent public-SDK authored temporal-placement regression. Genuine Go2 is separate.</summary>
[InitializeOnLoad] public static class PlacementReplayVerification {
 const string Active="rerunxr.placement.active",Deadline="rerunxr.placement.deadline";
 static int stage,index,settled,checks,gpuChecks;static long revision,target;static Task request;static uint owner;
 static readonly int[] Times={19,8,19};static readonly Dictionary<string,string> geometry=new Dictionary<string,string>();
 static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"placement");
 static PlacementReplayVerification(){EditorApplication.update+=Update;}
 static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Retained placement: "+message);}
 public static void Run(){var source=Environment.GetEnvironmentVariable("RERUN_XR_PLACEMENT_SOURCE")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"placement-next","source","placement.rrd");Need(File.Exists(source),"missing authored source corpus");using(var sha=SHA256.Create())SessionState.SetString("rerunxr.placement.source.sha256",BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(source))).Replace("-","").ToLowerInvariant());SessionState.SetString("rerunxr.placement.source.path",source);Directory.CreateDirectory(Output);WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture));EditorApplication.isPlaying=true;}
 static string PathOf(SceneEntity e)=>(string)e.Parameters["entity_path"]??"";
 static void Seek(WorkspacePresenter p,int time){target=time;revision=p.Session.SceneRevision;settled=0;request=p.Session.SendAsync(new{type="time_request",timeline="frame",t=(long)time,mode="paused"},CancellationToken.None);}
 static bool Ready(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&p.Session.Scene.MatchesCursor("frame",target)&&!p.Loading&&++settled>=8;
 static void Update(){if(!SessionState.GetBool(Active,false))return;try{
  Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage "+stage);
  if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
  var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null||!p.Ready||p.Session?.ActiveTimeline==null)return;Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
  if(stage==0){Need((string)p.Session.Recording["application_id"]=="retained-placement-regression","endpoint serves another recording");foreach(var name in new[]{"points","meshes","images","depth"})p.VerifyDesiredLoadRate(name,1);p.VerifyDesiredLoadRate("transforms",3);revision=p.Session.SceneRevision;request=p.Session.SendAsync(new{type="budget_request",rates=new{points=1,meshes=1,images=1,depth=1,transforms=3}},CancellationToken.None);stage=1;return;}
  if(stage==1){if(p.Session.SceneRevision<=revision||p.Loading)return;Need(p.Session.Hello["extensions"].Values<string>().Contains("retained_placements"),"extension not negotiated");Seek(p,Times[0]);stage=2;return;}
  if(stage==2){if(!Ready(p))return;Verify(p,target==19?.1:0,target==19?10:0);if(++index<Times.Length){Seek(p,Times[index]);return;}var cloud=p.Session.Scene.Representations.First(e=>e.kind=="points"&&PathOf(e)=="/world/points");var source=((JArray)cloud.Parameters["transform_sources"]).Single(v=>(string)v["path"]=="/world");owner=(uint)source["entity_idx"];p.SetSelection(cloud.Key);stage=3;return;}
  if(stage==3){if(p.SelectedSource==null||p.SelectedSource.Path!="/world/points"||!p.SelectionPanel.Visible)return;Need(p.SelectedSource.TransformSources.Any(v=>(string)v["path"]=="/world"),"parent missing from source inspector");var panel=p.SelectionPanel;var local=SelectionPanelRenderer.TransformRect.center;var world=panel.transform.TransformPoint(new Vector3(local.x,local.y,0));var ray=new Ray(world-panel.transform.forward*.1f,panel.transform.forward);panel.Pointer(ray,true,true);panel.Release();stage=4;return;}
  if(stage==4){if(p.SelectedSource?.Key.EntityIndex!=owner||p.SelectionPanel.CurrentRate?.Class!="transforms")return;Need(p.SelectedSource.OwnTreeTransformSource,"transform-only parent mislabelled as Instance poses");Need(p.SelectedSource.ComponentQueryTime==10&&p.SelectedSource.Time==19,"inspector substituted newer current transform rows");revision=p.Session.SceneRevision;settled=0;p.SetEntityRate(1);stage=5;return;}
  if(stage==5){if(!Ready(p)||p.SelectionPanel.CurrentRate?.Desired!=1)return;Need(p.SelectedSource.Key.EntityIndex==owner,"rate ACK changed inspected parent ID");Verify(p,0,0);revision=p.Session.SceneRevision;settled=0;p.SetEntityRate(null);stage=6;return;}
  if(stage==6){if(!Ready(p)||p.SelectionPanel.CurrentRate?.Desired!=null)return;Verify(p,.1,10);Capture(p);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","passed"},{"synthetic",true},{"authentic_demo_evidence",false},{"recording_sha256",SessionState.GetString("rerunxr.placement.source.sha256","")},{"recording",SessionState.GetString("rerunxr.placement.source.path","")},{"source_geometry_checks",checks},{"gpu_raw_payload_checks",gpuChecks},{"seeks",Times.Length},{"independent_parent_rate",true},{"transform_only_owner_pointer",true},{"hardware_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_PLACEMENT_REPLAY_PASS");EditorApplication.Exit(0);}
 }catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{{"result","failed"},{"stage",stage},{"error",error.ToString()}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}}
 static void Capture(WorkspacePresenter p){var camera=p.view;var prior=camera.targetTexture;var active=RenderTexture.active;var rt=RenderTexture.GetTemporary(1200,900,24);var image=new Texture2D(1200,900,TextureFormat.RGB24,false);try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,1200,900),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,"retained-placement.png"),image.EncodeToPNG());}finally{camera.targetTexture=prior;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(image);}}
 static void Verify(WorkspacePresenter p,double x,int sample){
  var all=p.Session.Scene.Representations.Where(e=>PathOf(e).StartsWith("/world/",StringComparison.Ordinal)).ToArray();
  foreach(var e in all.Where(e=>new[]{"points","lines","skeleton","mesh","instances","depth","image","depth_panel","voxel_grid"}.Contains(e.kind))){
   var row=e.Parameters["sample_time"]??e.Parameters["sample_t"];if(row!=null&&row.Type!=JTokenType.Null)Need((long)row==0,"new geometry substituted at "+PathOf(e));
   var key=e.view_id+":"+PathOf(e)+":"+e.kind;var ids=string.Join(",",e.blob_ids)+":"+string.Join(",",(e.Parameters["bricks"]as JArray??new JArray()).Select(v=>v["blob_id"].ToString()));if(geometry.TryGetValue(key,out var old))Need(old==ids,"pure W update re-encoded geometry "+key);else geometry[key]=ids;
   var sources=e.Parameters["transform_sources"]as JArray;Need(sources!=null,"missing transform source metadata "+key);var world=sources.Single(v=>(string)v["path"]=="/world");Need((long)world["sample_time"]==sample,"wrong parent source grid "+key);checks++;
  }
  var cloud=all.First(e=>e.kind=="points"&&PathOf(e)=="/world/points");Need(Math.Abs((double)cloud.Parameters["root_from_geometry"][9]-x)<1e-6,"source W differs from independent owner formula");
  var tile=new PointTile(p.Session.Blobs.Get(cloud.blob_ids[0]));Need(Math.Abs(tile.Coordinate(0,0)+.3)<.0001,"old raw point row lost");
  var draw=p.points.PickDraws(cloud.view_id).First(d=>d.Entity.entity_idx==cloud.entity_idx);Need(Math.Abs(draw.RootFromGeometry.m03-x)<1e-6,"production PNTS placement is stale");
  var bytes=p.Session.Blobs.Get(draw.BlobId);var words=new uint[(bytes.Length-BinaryHeader.Size)/4];draw.Buffer.GetData(words,0,draw.BaseOffset/4,words.Length);var raw=new byte[words.Length*4];Buffer.BlockCopy(words,0,raw,0,raw.Length);Need(raw.SequenceEqual(bytes.Skip(BinaryHeader.Size)),"actual GPU PNTS changed during W update");gpuChecks++;
  foreach(var path in new[]{"/world/lines","/world/skeleton","/world/instances"}){var e=all.First(v=>PathOf(v)==path&&v.kind!="points");Need(Math.Abs((double)e.Parameters["root_from_geometry"][9]-x)<1e-6,"stale source-local generated placement "+path);}
  var label=all.Where(e=>PathOf(e)=="/world/points").SelectMany(e=>e.labels).FirstOrDefault(v=>v.text=="original");Need(label!=null&&Math.Abs(label.anchor[0]-(-.3+x))<1e-5,"retained label content/anchor moved to newer geometry row");
  var image=all.First(e=>e.kind=="image"&&PathOf(e)=="/world/camera/image");Need(Math.Abs(((JArray)image.Parameters["image_plane"]).Average(v=>(double)v[0])-x)<1e-5,"image plane retained stale W");
  var overlay=all.SelectMany(e=>(e.Parameters["overlay_layers"]as JArray??new JArray())).FirstOrDefault(v=>(string)(v["path"]??v["entity_path"])=="/world/camera/overlay");Need(overlay!=null,"source overlay missing");Need(Math.Abs((double)overlay["image_from_pixel"][4]-(target==19?1:0))<1e-5,"image-coordinate overlay did not follow its own source clock");
  var depth=all.First(e=>e.kind=="depth");Need(Math.Abs((double)depth.Parameters["root_from_rdf"][9]-x)<1e-6,"depth projection did not follow current W");
  Need(p.Session.Blobs.Bytes<=256L*1024*1024&&p.points.Residency.MeshResidentBytes<=64L*1024*1024,"retained resource bounds");
 }
}
}
#endif
