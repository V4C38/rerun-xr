#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Real recording runner. It refuses an unlabeled or absent original
    /// recording proof; analytic kernel fixtures are a separate supplement.</summary>
    [InitializeOnLoad] public static class PickReplayVerification
    {
        const string Active="rerunxr.pick.active",Deadline="rerunxr.pick.deadline";
        static bool playbackPickPending,isolationNeedsAck,ratePointerPressed;static long isolationRevision;static int stage,stable,picks;static bool isolatedViews,initialCursorRequested;static long initialCursor;static double nextDiagnostic;static long revision;static Task request;static uint source;static ulong query;static string kind;static PickResult result,rawPick;static ulong? queryOffer,hitCurrentOffer;static string failure;static JObject proof;static PickDraw candidate;static readonly List<JObject> hits=new List<JObject>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("Builds path missing"),"picking");
        static string Mode=>Environment.GetEnvironmentVariable("RERUN_XR_PICK_KIND")??"points";
        static PickReplayVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Directory.CreateDirectory(Output);proof=JObject.Parse(File.ReadAllText(Path.Combine(Output,"recording-proof.json")));Require((string)proof["result"]=="passed"&&(bool?)proof["authentic"]==true&&proof["recording_sha256"]?.ToString().Length==64,"Missing authenticated recording SHA/provenance; synthetic data cannot satisfy this runner");
            WalkingSkeletonBuild.Configure();SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString());File.WriteAllText(Path.Combine(Output,"verification-"+Mode+".json"),"{\"result\":\"running\"}");EditorApplication.isPlaying=true;
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try{
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"timeout stage "+stage);if(!EditorApplication.isPlaying)return;if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                if(proof==null)proof=JObject.Parse(File.ReadAllText(Path.Combine(Output,"recording-proof.json")));
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Session==null||!p.Ready||p.picking==null)return;
                if(EditorApplication.timeSinceStartup>=nextDiagnostic){nextDiagnostic=EditorApplication.timeSinceStartup+10;File.WriteAllText(Path.Combine(Output,"progress-"+Mode+".json"),new JObject{{"stage",stage},{"ready",p.Ready},{"loading",p.Loading},{"status",p.Status},{"scene_cursor",p.Session.Scene.Cursor},{"requested_cursor",initialCursor},{"pick_busy",p.picking.Busy},{"draws",Draws(p).Count()}}.ToString());}
                if(!initialCursorRequested){var first=(proof["cases"]as JArray)?.OfType<JObject>().FirstOrDefault()??throw new InvalidOperationException("Authenticated proof has no actual source cursor");initialCursor=(long)first["t"];initialCursorRequested=true;request=p.Session.SendAsync(new{type="time_request",timeline=(string)proof["timeline"],t=initialCursor,mode="paused"},CancellationToken.None);return;}
                if(stage==0&&(p.Session.Scene.Cursor!=initialCursor||p.Loading))return;
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError);if(failure!=null)throw new InvalidOperationException(failure);
                if(stage==0){if(!isolatedViews&&p.WorkspacePanels.VisibleViews.Length>0){isolationRevision=p.Session.SceneRevision;foreach(var view in (p.Session.Blueprint["views"]as JArray).OfType<JObject>())if((string)view["class"]!="Spatial3D"&&(string)view["class"]!="EntityTree"){isolationNeedsAck|=p.WorkspacePanels.VisibleViews.Contains((uint)view["view_id"]);p.WorkspacePanels.SetViewVisible((uint)view["view_id"],false);}isolatedViews=true;}if(p.Loading||p.motion.Opacity<.99f||++stable<8)return;Require(p.Session.Hello["extensions"].Values<string>().Contains("selection"),"server did not negotiate source selection");candidate=Draws(p).FirstOrDefault(d=>Usable(d,p));Require(candidate.BlobId!=0,"No valid actual "+Mode+" source draw");source=candidate.Entity.entity_idx;kind=candidate.Entity.kind;var pointer=p.GetComponent<TimelinePointerInput>();if(pointer!=null)pointer.enabled=false;foreach(var id in p.Session.Scene.Representations.Select(e=>e.entity_idx).Distinct())p.WorkspacePanels.SetSourceVisible(id,id==source);p.PickResolved+=value=>{if(value.RequestId==query)result=value;};p.picking.Failed+=value=>failure=value;p.picking.Completed+=value=>{if(value.RequestId==query){rawPick=value;hitCurrentOffer=p.Session.Scene.SelectionOffer;}};p.picking.Missed+=id=>{if(id==query)failure="Actual source ray missed delivered visible geometry";};p.Session.SelectionControlRejected+=(code,id,reason)=>{if(id==query)failure=code+": "+reason;};stable=0;stage=1;return;}
                if(stage==1){if(isolationNeedsAck&&p.Session.SceneRevision<=isolationRevision)return;if(p.Loading||++stable<8)return;candidate=Draws(p).FirstOrDefault(d=>d.Entity.entity_idx==source&&Usable(d,p));Require(candidate.BlobId!=0,"actual source disappeared during isolation");if(Mode=="points"){
                    var ray=SourceRay(candidate,p);p.UpdatePointHover(ray);
                    if(!p.HoveredPointSource.HasValue||!p.HoveredPointSource.Value.Equals(candidate.Entity.Key))return;
                    Require(p.SelectedEntity==null&&p.SelectedSource==null,"Actual point hover emitted source selection");
                    Require(p.points.HighlightFor(candidate.Entity.Key)==1,"Actual original point source has no hover rim state");
                }
                result=null;queryOffer=p.Session.Scene.SelectionOffer;query=p.RequestPickForView(candidate.Entity.view_id,SourceRay(candidate,p));Require(query!=0,"actual source pick was not accepted");stage=2;return;}
                if(stage==2){if(result==null)return;if(Mode=="points"){Require(p.points.HighlightFor(result.Key)==2,"Validated original source selection did not reach point pass");foreach(var peer in p.Session.Scene.Representations.Where(e=>e.kind=="points"&&e.entity_idx==result.Key.EntityIndex))Require(p.points.HighlightFor(peer.Key)==2,"Linked source selection did not reach another point view");}Require(result.Key.EntityIndex==source&&result.Key.ViewId==candidate.Entity.view_id,"GPU selection resolved an unrelated source/view");VerifyHit(p,result);Require(p.SelectedSource!=null&&p.SelectedSource.RequestId==query,"resolved hit was published before authoritative source validation");Require(p.SelectedSource.Components.Count>0,"inspector omitted real source component values");Require(p.SelectionPanel.RowPoolCount==7,"component inspector is not bounded");hits.Add(new JObject{{"blob_id",result.BlobId},{"primitive_index",result.PrimitiveIndex},{"pose_index",result.PoseIndex},{"space_origin",result.SpaceOrigin},{"pos",new JArray(result.Position)},{"sample_time",result.SampleTime},{"offer_id",result.OfferId}});picks++;revision=p.Session.SceneRevision;p.SetEntityRate(1);stage=3;return;}
                if(stage==3){if(p.Session.SceneRevision<=revision||p.Loading)return;if(!ratePointerPressed){if(p.SelectionPanel.CurrentRate?.Desired!=1)return;Require(p.SelectionPanel.CurrentRate.Effective==1,"entity rate UI did not wait for authoritative transactional cap");if(!ClickInspector(p,SelectionPanelRenderer.PlusRect))return;ratePointerPressed=true;revision=p.Session.SceneRevision;return;}if(p.SelectionPanel.CurrentRate?.Desired!=2)return;Require(p.SelectionPanel.CurrentRate.Effective==Math.Min(2u,p.SelectionPanel.CurrentRate.ClassCap),"pointer rate increase did not respect acknowledged class cap");if(!ClickInspector(p,SelectionPanelRenderer.InheritRect))return;revision=p.Session.SceneRevision;stage=4;return;}
                if(stage==4){if(p.Session.SceneRevision<=revision||p.Loading||p.SelectionPanel.CurrentRate?.Desired!=null)return;p.WorkspacePanels.SetSourceVisible(source,false);stable=0;stage=5;return;}
                if(stage==5){if(p.Loading||++stable<5)return;Require(!Draws(p).Any(d=>d.Entity.entity_idx==source),"hidden source still has pickable draws");Require(p.Session.Blobs.Get(result.BlobId)!=null,"hiding evicted shared immutable picked bytes");p.WorkspacePanels.SetSourceVisible(source,true);stable=0;stage=6;return;}
                if(stage==6){if(p.Loading||++stable<8)return;candidate=Draws(p).FirstOrDefault(d=>d.Entity.entity_idx==source&&Usable(d,p));Require(candidate.BlobId!=0,"reopened source did not restore pickable geometry");result=null;query=p.RequestPickForView(candidate.Entity.view_id,SourceRay(candidate,p));p.CancelPickInput();stable=0;stage=7;return;}
                if(stage==7){if(p.picking.Busy||++stable<8)return;Require(result==null,"cancelled request published a late selection/write-back event");Require(!p.picking.RetainedBlobIds.Any(),"completed/cancelled queries leaked blob loans");revision=p.Session.SceneRevision;p.TogglePlayback();stage=8;return;}
                if(stage==8){if(p.Session.Timeline.Current.mode!="playing"||p.Session.SceneRevision<=revision)return;playbackPickPending=true;p.depths.RenderPass();p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();p.voxels.RenderPass();PreparedPlaybackPick(p.view);return;}
                if(stage==9){if(result==null)return;Require(p.Session.Timeline.Current.mode=="playing","source picking auto-paused playback");Require(p.SelectedSource.OfferId==result.OfferId&&result.OfferId!=0&&p.SelectedSource.Time==result.SampleTime,"continued playback substituted latest source epoch");Require(result.SampleTime<=p.Session.Timeline.Current.t,"pick inspected future data");VerifyHit(p,result);picks++;hits.Add(new JObject{{"continued_playback",true},{"offer_id",result.OfferId},{"sample_time",result.SampleTime},{"authoritative_cursor",p.Session.Timeline.Current.t},{"blob_id",result.BlobId}});p.TogglePlayback();stable=0;stage=10;return;}
                if(stage==10){if(p.Session.Timeline.Current.mode!="paused"||++stable<8)return;Capture(p);Finish(p);}
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification-"+Mode+".json"),new JObject{{"result","failed"},{"stage",stage},{"error",error.ToString()},{"picked_offer",rawPick?.OfferId},{"picked_time",rawPick?.SampleTime},{"candidate_offer",candidate.Entity?.SelectionOffer},{"candidate_time",candidate.Entity?.SelectionTime},{"query_offer",queryOffer},{"current_offer_when_hit",hitCurrentOffer}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
        // Derive the analytic ray from the geometry actually prepared for this
        // camera frame. EditorApplication.update can precede a new depth upload;
        // a ray aimed at its old first pixel need not hit the next real frame.
        static void PreparedPlaybackPick(Camera camera)
        {
            if(!playbackPickPending||!SessionState.GetBool(Active,false))return;
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
            if(p==null||camera!=p.view)return;
            try{
                candidate=Draws(p).FirstOrDefault(d=>d.Entity.entity_idx==source&&Usable(d,p));if(candidate.BlobId==0)return;
                playbackPickPending=false;result=null;queryOffer=p.Session.Scene.SelectionOffer;
                query=p.RequestPickForView(candidate.Entity.view_id,SourceRay(candidate,p));
                Require(query!=0,"continued playback pick was not admitted");
                revision=p.Session.SceneRevision;stage=9;
                p.picking.RenderPreparedView(candidate.Entity.view_id,camera);
            }catch(Exception error){failure=error.ToString();}
        }
        static bool ClickInspector(WorkspacePresenter p,Rect rect)
        {
            var panel=p.SelectionPanel;var point=panel.transform.TransformPoint(new Vector3(rect.center.x,rect.center.y,0));var ray=new Ray(point-panel.transform.forward*.1f,panel.transform.forward);
            if(!panel.RaycastDistance(ray,out _))return false;
            var input=p.GetComponent<TimelinePointerInput>();Require(input!=null,"Shared inspector pointer input missing");
            input.SubmitRay(ray,true);Require(panel.Captured,"Shared pointer did not capture inspector rate controls");input.SubmitRay(ray,false);return true;
        }
        static IEnumerable<PickDraw> Draws(WorkspacePresenter p){var view=p.points.SpatialViews?.HeroView??0;return Mode switch{"points"=>p.points.PickDraws(view),"depth"=>p.depths.PickDraws(view),"lines"=>p.lines.PickDraws(view),"mesh"=>p.meshes.PickDraws(view),"voxel"=>p.voxels.PickDraws(view),_=>throw new InvalidOperationException("Unknown authentic pick mode")};}
        static bool Usable(PickDraw draw,WorkspacePresenter p){try{var prefix=Environment.GetEnvironmentVariable("RERUN_XR_PICK_PATH_PREFIX");var path=((string)draw.Entity.Parameters["entity_path"]??"").Replace("\\","");if(!string.IsNullOrEmpty(prefix)&&!path.StartsWith(prefix,StringComparison.Ordinal))return false;if(Mode=="lines"&&string.IsNullOrEmpty(prefix)&&draw.Entity.Parameters["archetypes"]?.ToString().Contains("LineStrips3D")!=true)return false;var local=Center(draw,p);var world=(draw.Scene*draw.RootFromGeometry).MultiplyPoint3x4(local);var screen=p.view.WorldToViewportPoint(world);return float.IsFinite(world.x)&&screen.z>p.view.nearClipPlane&&screen.z<p.view.farClipPlane&&screen.x>.02f&&screen.x<.98f&&screen.y>.02f&&screen.y<.98f;}catch{return false;}}
        static Vector3 Center(PickDraw draw,WorkspacePresenter p)
        {
            if(draw.Kind==PickPrimitiveKind.Point){var tile=new PointTile(p.Session.Blobs.Get(draw.BlobId));return new Vector3(tile.Coordinate(0,0),tile.Coordinate(0,1),tile.Coordinate(0,2));}
            if(draw.Kind==PickPrimitiveKind.Depth){var tile=draw.DepthResource.Tile;for(int sample=0;sample<draw.SampleCount;sample++){int i=(int)((long)sample*tile.Pixels/draw.SampleCount);var scalar=(float)tile.Scalar(i)/(float)tile.Meter;if(scalar>0&&float.IsFinite(scalar)){var projection=draw.Depth;var src=tile.SourceIndex(i);var width=projection.source_resolution?[0]??tile.Width;var stride=Math.Max(1,projection.sample_stride);var origin=projection.sample_origin??new[]{0,0};var x=tile.HasSourceIndices?((src%(uint)width)-origin[0])/(float)stride:i%tile.Width;var y=tile.HasSourceIndices?((src/(uint)width)-origin[1])/(float)stride:i/tile.Width;return DepthCloudRenderer.Matrix(projection.root_from_rdf).MultiplyPoint3x4(new Vector3((x-projection.intrinsics[2])*scalar/projection.intrinsics[0],(y-projection.intrinsics[3])*scalar/projection.intrinsics[1],scalar));}}throw new InvalidOperationException("No positive depth sample");}
            if(draw.Kind==PickPrimitiveKind.Line){var frame=p.Session.Blobs.Get(draw.BlobId);var tile=new LineTile(frame);var at=BinaryHeader.Size+20+tile.Strips*4;var a=new Vector3(BitConverter.ToSingle(frame,at),BitConverter.ToSingle(frame,at+4),BitConverter.ToSingle(frame,at+8));return (a+new Vector3(BitConverter.ToSingle(frame,at+12),BitConverter.ToSingle(frame,at+16),BitConverter.ToSingle(frame,at+20)))*.5f;}
            var mesh=draw.Mesh;var sum=Vector3.zero;for(int i=0;i<3;i++){var index=BitConverter.ToInt32(mesh.Frame,BinaryHeader.Size+mesh.IndicesOffset+i*4);int at=BinaryHeader.Size+8+index*12;sum+=new Vector3(BitConverter.ToSingle(mesh.Frame,at),BitConverter.ToSingle(mesh.Frame,at+4),BitConverter.ToSingle(mesh.Frame,at+8));}return sum/3;
        }
        static Ray SourceRay(PickDraw draw,WorkspacePresenter p){var world=(draw.Scene*draw.RootFromGeometry).MultiplyPoint3x4(Center(draw,p));return new Ray(p.view.transform.position,(world-p.view.transform.position).normalized);}
        static void VerifyHit(WorkspacePresenter p,PickResult hit)
        {
            var bytes=p.Session.Blobs.Get(hit.BlobId);Require(bytes!=null,"picked source bytes are absent");Require(p.SelectedSource!=null&&p.SelectedSource.SpaceOrigin==hit.SpaceOrigin&&p.SelectedSource.OfferId==hit.OfferId,"pick used current entity coordinates instead of validated original view space_origin");Require(hit.Position.All(double.IsFinite),"nonfinite view-origin hit");
            var components=p.SelectedSource.Components;foreach(var row in components){Require(row["instance_index"]==null||row["instance_index"].Type==JTokenType.Null||(long)row["source_instances"]==1,"delivered primitive index was misrepresented as original Arrow source instance");}
            var count=hit.Kind switch{PickPrimitiveKind.Point=>new PointTile(bytes).Count,PickPrimitiveKind.Depth=>new DepthTile(bytes).Pixels,PickPrimitiveKind.Line=>new LineTile(bytes).Segments,_=>new MeshTile(bytes).Indices/3};Require(hit.PrimitiveIndex<count,"picked index exceeds actual immutable delivered resource");
        }
        static void Capture(WorkspacePresenter p){var camera=p.view;var prior=camera.targetTexture;var rt=RenderTexture.GetTemporary(1200,900,24);var image=new Texture2D(1200,900,TextureFormat.RGB24,false);var active=RenderTexture.active;try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,1200,900),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,"selection-"+Mode+".png"),image.EncodeToPNG());}finally{RenderTexture.active=active;camera.targetTexture=prior;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(image);}}
        static void Finish(WorkspacePresenter p){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"verification-"+Mode+".json"),new JObject{{"result","passed"},{"authentic",true},{"recording_sha256",proof["recording_sha256"]},{"mode",Mode},{"source_entity",source},{"hits",new JArray(hits)},{"picks",picks},{"entity_rate_ack",true},{"point_hover_no_select",Mode=="points"},{"linked_point_rim_state",Mode=="points"},{"rate_pointer_roundtrip",ratePointerPressed},{"continued_playback_pick",true},{"hidden_source_not_pickable",true},{"cancelled_hit_not_published",true},{"hardware_verified",false}}.ToString());Debug.Log("AUTHENTIC_PICK_UNITY_PASS "+Mode);EditorApplication.Exit(0);}
        static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException("Authentic picking: "+reason);}
    }
}
#endif
