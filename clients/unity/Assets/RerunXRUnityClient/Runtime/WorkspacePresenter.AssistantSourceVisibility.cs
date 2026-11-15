using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        sealed class AssistantPointCount {public bool Pending,Ready;public int Count,Frame;}
        readonly Dictionary<(PresentationKey,ulong,uint),AssistantPointCount> assistantPointCounts=new();
        object assistantEvidenceSession;long assistantEvidenceGeneration=-1;
        sealed class AssistantSourceProof {public int Frame;public object Session;public long Generation,ClipRevision,SceneRevision;public Matrix4x4 Basis,Camera;public Bounds Bounds;public JObject Evidence;}
        readonly Dictionary<uint,AssistantSourceProof> assistantSourceProofs=new();
        AssistantCameraReceipt assistantSourceCameraReceipt;
        bool AssistantSourceCameraCompleted {
            get {
                if(view==null)return false;
                if(assistantSourceCameraReceipt==null){assistantSourceCameraReceipt=gameObject.AddComponent<AssistantCameraReceipt>();assistantSourceCameraReceipt.Initialize(view,()=>Ready&&AssistantSourceVisibilityMayPresent);}
                return assistantSourceCameraReceipt.Presented;
            }
        }
        internal bool AssistantCanSetSourceVisibility(uint entity)
            =>Ready&&Session!=null&&WorkspacePanels!=null&&Onboarding?.Restricted!=true&&
              ActionableEntityDescriptor.Build(PresentationEntities(),Session.Recording).Any(row=>row.Key.EntityIndex==entity);
        internal bool AssistantSourceVisibilityMayPresent=>AssistantContentVisible&&motion.Interactive&&!motion.MenuSuspended&&motion.MenuVisibility>=.999f&&motion.Opacity>=.99f;
        internal bool AssistantHasPresentedSpatialContent=>Session!=null&&AssistantSourceVisibilityMayPresent&&AssistantSourceCameraCompleted&&Session.Scene.Representations.Select(row=>row.entity_idx).Distinct().Any(entity=>WorkspacePanels.SourceVisible(entity)&&TryAssistantGeometryWitness(entity,out _,out _,out _));
        internal bool AssistantHasPresentedContent=>Session!=null&&Session.Scene.Representations.Select(row=>row.entity_idx).Distinct().Any(entity=>TryAssistantPresentedSource(entity,out _,out _));
        internal bool AssistantSourceVisibilityPresented(uint entity,bool visible)
        {
            if(!AssistantCanSetSourceVisibility(entity)||WorkspacePanels.SourceVisible(entity)!=visible)return false;
            if(visible)return TryAssistantPresentedSource(entity,out _,out _);
            // Retirement must remove the real drawing/graphics, not merely change a logical filter.
            return !WorkspacePanels.RetainSourcePresentation(entity)&&!AssistantSourceHasDrawMembership(entity)&&!TryAssistantPanelSource(entity,out _,out _);
        }
        internal async Task<bool> AssistantWaitForSourcePresentation(uint entity,bool visible,Func<bool> current,CancellationToken cancellation)
        {
            int frame=Time.frameCount;var timer=System.Diagnostics.Stopwatch.StartNew();
            while(timer.Elapsed.TotalSeconds<4){cancellation.ThrowIfCancellationRequested();if(!current()||!isActiveAndEnabled)return false;if(Time.frameCount>frame&&AssistantSourceVisibilityPresented(entity,visible))return true;await Task.Yield();}return false;
        }
        internal JObject AssistantDescribeSource(uint entity)
        {
            var descriptors=ActionableEntityDescriptor.Build(PresentationEntities(),Session?.Recording);var descriptor=descriptors.FirstOrDefault(row=>row.Key.EntityIndex==entity);
            var kinds=Session?.Scene.Representations.Where(row=>ActionableEntityDescriptor.Contributes(row,entity)).Select(row=>row.kind).Distinct().ToArray()??Array.Empty<string>();
            bool shown=TryAssistantPresentedSource(entity,out _,out var proof);
            return new JObject{["entity_idx"]=entity,["actionable"]=descriptor!=null,["current_representation_kinds"]=new JArray(kinds),["available_at_current_cursor"]=kinds.Length>0,["source_filter_visible"]=WorkspacePanels?.SourceVisible(entity)==true,["source_content_presented"]=shown,["presentation_evidence"]=proof};
        }
        internal bool TryAssistantPresentedSource(uint entity,out Bounds world,out JObject evidence)
        {
            world=default;evidence=null;
            if(!Ready||Session==null||!AssistantSourceVisibilityMayPresent||!AssistantSourceCameraCompleted||WorkspacePanels?.SourceVisible(entity)!=true)return false;
            var basis=points.SceneMatrixFor(points.SpatialViews?.HeroView??0);var camera=view.projectionMatrix*view.worldToCameraMatrix;long clipRevision=SpatialPresentation?.PresentedClip.Revision??0;
            if(assistantSourceProofs.TryGetValue(entity,out var cached)&&cached.Frame==Time.frameCount&&ReferenceEquals(cached.Session,Session)&&cached.Generation==Session.SourceGeneration&&cached.SceneRevision==Session.PresentationSceneRevision&&cached.ClipRevision==clipRevision&&cached.Basis==basis&&cached.Camera==camera){world=cached.Bounds;evidence=(JObject)cached.Evidence.DeepClone();return true;}
            void Remember(Bounds bounds,JObject proof){if(assistantSourceProofs.Count>=256)assistantSourceProofs.Remove(assistantSourceProofs.Keys.First());assistantSourceProofs[entity]=new AssistantSourceProof{Frame=Time.frameCount,Session=Session,Generation=Session.SourceGeneration,SceneRevision=Session.PresentationSceneRevision,ClipRevision=clipRevision,Basis=basis,Camera=camera,Bounds=bounds,Evidence=(JObject)proof.DeepClone()};}
            if(TryAssistantPanelSource(entity,out world,out var panelKind)){
                evidence=new JObject{["proof"]="active_source_graphic",["renderer_kind"]=panelKind,["source_entity_idx"]=entity,["source_content_presented"]=true};Remember(world,evidence);return true;
            }
            if(TryAssistantGeometryWitness(entity,out var witness,out var kind,out var sourceView)){
                world=new Bounds(witness,Vector3.one*.06f);
                evidence=new JObject{["proof"]="completed_renderer_primitive_witness",["renderer_kind"]=kind,["source_entity_idx"]=entity,["view_id"]=sourceView,["world_witness"]=new JArray(witness.x,witness.y,witness.z),["inside_world_cylinder"]=true,["source_content_presented"]=true};Remember(world,evidence);return true;
            }
            return false;
        }
        bool AssistantWitnessInView(Vector3 point)
        {
            if(view==null||!float.IsFinite(point.x)||!float.IsFinite(point.y)||!float.IsFinite(point.z))return false;
            var p=view.WorldToViewportPoint(point);
            return p.z>=view.nearClipPlane&&p.z<=view.farClipPlane&&p.x>=0&&p.x<=1&&p.y>=0&&p.y<=1&&(SpatialPresentation?.PresentedClip.ContainsWorldPoint(point)??true);
        }
        bool AssistantPanelBounds(Vector3[] corners,out Bounds world)
        {
            world=default;if(corners==null||corners.Length<4)return false;world=new Bounds(corners[0],Vector3.zero);foreach(var corner in corners)world.Encapsulate(corner);
            // World UI panels have their own masks and do not inherit the 3D cylinder.
            return AssistantBoundsInView(world);
        }
        internal bool TryAssistantPanelSource(uint entity,out Bounds world,out string kind)
        {
            world=default;kind=null;if(Session==null)return false;
            foreach(var plot in PlotPanels)if(plot.SourceHasPresentedTrace(entity)&&AssistantPanelBounds(AssistantGraphicCorners(plot.GetComponent<RectTransform>()),out world)){kind="series_trace";return true;}
            if(RecordedCanvases!=null&&RecordedCanvases.TryPresentedSourceBounds(entity,out var canvasBounds)&&AssistantBoundsInView(canvasBounds)){world=canvasBounds;kind="recorded_canvas_source";return true;}
            foreach(var source in Session.Scene.Representations.Where(row=>row.entity_idx==entity)){
                if(images!=null&&images.TryPresented(source.Key,out var id,out var resource,out _)&&images.PanelVisible(source.Key)&&images.PanelLayers(source.Key)?.SourceHasPresentedContent(entity,new[]{id})==true&&AssistantPanelBounds(images.PanelWorldCorners(source.Key),out world)){kind="image_raster";return true;}
                // A depth quad alone cannot prove a valid source pixel; use its completed 3D depth witness instead.
                if(videos!=null&&videos.PanelVisible(source.Key)&&videos.TryPresentedComposition(source.Key,out _,out var graphic)&&AssistantGraphicPresented(graphic)&&AssistantPanelBounds(AssistantGraphicCorners(graphic.rectTransform),out world)){kind="video_raster";return true;}
            }
            return false;
        }
        static Vector3[] AssistantGraphicCorners(RectTransform rect){if(rect==null)return Array.Empty<Vector3>();var corners=new Vector3[4];rect.GetWorldCorners(corners);return corners;}
        internal static bool AssistantGraphicPresented(Graphic graphic)
        {
            if(graphic==null||!graphic.isActiveAndEnabled||graphic.canvas?.isActiveAndEnabled!=true||graphic.canvasRenderer.cull||graphic.canvasRenderer.GetInheritedAlpha()<.99f||graphic.color.a<=0)return false;
            var mesh=graphic.canvasRenderer.GetMesh();return mesh!=null&&mesh.vertexCount>0;
        }
        IEnumerable<PickDraw> AssistantDraws(uint viewId)
        {
            if(points!=null)foreach(var draw in points.PickDraws(viewId))yield return draw;
            if(lines!=null)foreach(var draw in lines.PickDraws(viewId))yield return draw;
            if(meshes!=null)foreach(var draw in meshes.PickDraws(viewId))yield return draw;
            if(instances!=null)foreach(var draw in instances.PickDraws(viewId,view))yield return draw;
            if(depths!=null)foreach(var draw in depths.PickDraws(viewId))yield return draw;
            if(voxels!=null)foreach(var draw in voxels.PickDraws(viewId))yield return draw;
        }
        bool AssistantSourceHasDrawMembership(uint entity)
        {
            foreach(var viewId in Session.Scene.Representations.Where(row=>row.entity_idx==entity).Select(row=>row.view_id).Distinct())
                if(AssistantDraws(viewId).Any(draw=>draw.Entity.entity_idx==entity&&draw.Count>0))return true;
            return volumes?.Visible.Any(volume=>volume.Entity.entity_idx==entity&&volumes.Residency.Get(volume.Blob)!=null)==true;
        }
        int AssistantPointSampleCount(PickDraw draw)
        {
            if(!draw.HasArgumentCount)return draw.Count;
            if(!ReferenceEquals(assistantEvidenceSession,Session)||assistantEvidenceGeneration!=Session.SourceGeneration){assistantEvidenceSession=Session;assistantEvidenceGeneration=Session.SourceGeneration;assistantPointCounts.Clear();}
            var key=(draw.Entity.Key,draw.BlobId,draw.PoseIndex);
            if(!assistantPointCounts.TryGetValue(key,out var state)){
                if(assistantPointCounts.Count>=256){var old=assistantPointCounts.FirstOrDefault(pair=>!pair.Value.Pending);if(old.Value!=null)assistantPointCounts.Remove(old.Key);else return 0;}
                state=new AssistantPointCount();assistantPointCounts[key]=state;
            }
            if(!state.Pending&&assistantPointCounts.Values.Count(value=>value.Pending)<8&&Time.frameCount-state.Frame>1&&draw.Arguments!=null&&draw.Arguments.IsValid()&&SystemInfo.supportsAsyncGPUReadback){
                state.Pending=true;state.Frame=Time.frameCount;
                try{AsyncGPUReadback.Request(draw.Arguments,16,draw.ArgumentIndex*16,request=>{state.Pending=false;if(!request.hasError){var values=request.GetData<uint>();state.Count=values.Length>0?(int)(values[0]/6):0;state.Ready=true;}});}catch{state.Pending=false;state.Ready=false;}
            }
            return state.Ready&&Time.frameCount-state.Frame<=4?Math.Min(draw.Count,state.Count):0;
        }
        bool TryAssistantGeometryWitness(uint entity,out Vector3 witness,out string kind,out uint sourceView)
        {
            witness=default;kind=null;sourceView=0;
            foreach(var viewId in Session.Scene.Representations.Where(row=>row.entity_idx==entity&&points.Allows(row.view_id)&&WorkspacePanels.VisibleViews.Contains(row.view_id)).Select(row=>row.view_id).Distinct()){
                foreach(var draw in AssistantDraws(viewId).Where(draw=>draw.Entity.entity_idx==entity&&draw.Count>0).Take(1024)){
                    if(TryAssistantDrawWitness(draw,out witness)){kind=draw.Kind.ToString();sourceView=viewId;return true;}
                }
                if(volumes!=null&&volumes.DrawnVolumes>0)foreach(var volume in volumes.Visible.Where(volume=>volume.Entity.entity_idx==entity&&volume.Entity.view_id==viewId)){
                    var resource=volumes.Residency.Get(volume.Blob);if(resource==null)continue;
                    var matrix=points.SceneMatrixFor(viewId)*VolumeRenderer.Matrix(volume.Parameters.world_from_volume);var height=VolumeRenderer.HeightPlane(matrix);float fraction=volumes.VisibleHeightFractionProvider?.Invoke(volume.Entity.Key)??1;var cuts=volumes.SourceSliceClipsProvider?.Invoke(volume.Entity.Key);
                    var tile=resource.Tile;float minimum=tile.Format==VolumeTile.R16?0:tile.ValueRange[0],maximum=tile.Format==VolumeTile.R16?1:tile.ValueRange[1];
                    if(tile.OpticalDensity<=0||maximum<=minimum||tile.Colormap>=10)continue;
                    for(int sample=0;sample<resource.ContentWitnesses.Length;sample++){var local=resource.ContentWitnesses[sample];float value=resource.ContentWitnessValues[sample];if(!(value>minimum&&value<=maximum)||Mathf.Pow((value-minimum)/(maximum-minimum),tile.Gamma)<=0)continue;if(Vector4.Dot(height,new Vector4(local.x,local.y,local.z,1))>fraction)continue;if(cuts!=null&&cuts.Any(cut=>cut.X*local.x+cut.Y*local.y+cut.Z*local.z+cut.W>0))continue;var p=matrix.MultiplyPoint3x4(local);if(AssistantWitnessInView(p)){witness=p;kind="Volume";sourceView=viewId;return true;}}
                }
            }
            return false;
        }
        bool TryAssistantDrawWitness(PickDraw draw,out Vector3 witness)
        {
            witness=default;var matrix=draw.Scene*draw.RootFromGeometry;
            if(draw.Kind==PickPrimitiveKind.Point){
                if(!points.Residency.TryPointPick(draw.BlobId,out var metadata))return false;
                int minimum=int.MaxValue;var candidate=Vector3.zero;
                for(int i=0;i<metadata.WitnessIndices.Length;i++){var p=matrix.MultiplyPoint3x4(metadata.WitnessPositions[i]);if(metadata.WitnessIndices[i]<minimum&&AssistantWitnessInView(p)){minimum=metadata.WitnessIndices[i];candidate=p;}}
                if(minimum==int.MaxValue)return false;
                int count=AssistantPointSampleCount(draw);if(minimum<count){witness=candidate;return true;}return false;
            }
            if(draw.Kind==PickPrimitiveKind.Line){
                var tile=points.Residency.Line(draw.BlobId)?.Tile;if(tile==null)return false;
                int offset=BinaryHeader.Size+20+tile.Strips*4;int tested=0;
                Vector3 Position(int index)=>matrix.MultiplyPoint3x4(new Vector3(BitConverter.ToSingle(tile.Frame,offset+index*12),BitConverter.ToSingle(tile.Frame,offset+index*12+4),BitConverter.ToSingle(tile.Frame,offset+index*12+8)));
                for(int strip=0;strip<tile.Strips&&tested<4096;strip++){
                    int start=(int)BitConverter.ToUInt32(tile.Frame,BinaryHeader.Size+16+strip*4),end=(int)BitConverter.ToUInt32(tile.Frame,BinaryHeader.Size+20+strip*4);
                    if(tile.Frame[offset+tile.Points*12+strip*4+3]==0)continue;
                    for(int index=start;index+1<end&&tested++<4096;index++)if(tile.RadiusAt(strip,index)!=0&&AssistantSegmentWitness(Position(index),Position(index+1),out witness))return true;
                }return false;
            }
            if(draw.Kind==PickPrimitiveKind.Depth){
                var resource=draw.DepthResource;if(resource==null||draw.SampleCount<=0)return false;int samples=Math.Min(draw.SampleCount,2048);
                for(int sample=0;sample<samples;sample++){int q=(int)((long)sample*draw.SampleCount/samples);int positive=(int)((long)q*resource.PositiveCount/draw.SampleCount);int pixel=(int)resource.PositivePixels[Math.Min(resource.PositiveCount-1,positive)];float z=(float)resource.Tile.Scalar(pixel)/(float)resource.Tile.Meter;if(z<draw.Depth.depth_range[0]||z>draw.Depth.depth_range[1])continue;var root=draw.Depth.Backproject(resource.Tile,pixel);var p=draw.Scene.MultiplyPoint3x4(new Vector3(root[0],root[1],root[2]));if(AssistantWitnessInView(p)){witness=p;return true;}}return false;
            }
            if(draw.Mesh!=null&&(draw.Texture==null||draw.TextureOpaque)&&(draw.SurfaceOpacity??1)>0){
                var tile=draw.Mesh;int samples=Math.Min(tile.Vertices,2048);
                for(int sample=0;sample<samples;sample++){int index=(int)((long)sample*tile.Vertices/samples);if(tile.Frame[BinaryHeader.Size+tile.ColoursOffset+index*4+3]==0||tile.AlbedoFactor[3]==0)continue;int at=BinaryHeader.Size+8+index*12;var p=matrix.MultiplyPoint3x4(new Vector3(BitConverter.ToSingle(tile.Frame,at),BitConverter.ToSingle(tile.Frame,at+4),BitConverter.ToSingle(tile.Frame,at+8)));if(AssistantWitnessInView(p)){witness=p;return true;}}
            }return false;
        }
        bool AssistantSegmentWitness(Vector3 a,Vector3 b,out Vector3 witness)
        {
            witness=default;float low=0,high=1;var delta=b-a;
            GeometryUtility.CalculateFrustumPlanes(view,assistantFrustum);
            foreach(var plane in assistantFrustum){float start=plane.GetDistanceToPoint(a),slope=Vector3.Dot(plane.normal,delta);if(Mathf.Abs(slope)<1e-8f){if(start<0)return false;}else{float crossing=-start/slope;if(slope>0)low=Mathf.Max(low,crossing);else high=Mathf.Min(high,crossing);if(low>high)return false;}}
            var clip=SpatialPresentation?.PresentedClip??WorkspaceCircleClipSnapshot.Disabled;
            if(clip.Enabled){var p=a-clip.Center;float aa=delta.x*delta.x+delta.z*delta.z,bb=2*(p.x*delta.x+p.z*delta.z),cc=p.x*p.x+p.z*p.z-clip.Radius*clip.Radius;if(aa<1e-12f){if(cc>0)return false;}else{float discriminant=bb*bb-4*aa*cc;if(discriminant<0)return false;float root=Mathf.Sqrt(discriminant);low=Mathf.Max(low,(-bb-root)/(2*aa));high=Mathf.Min(high,(-bb+root)/(2*aa));if(low>high)return false;}}
            witness=a+delta*((low+high)*.5f);return AssistantWitnessInView(witness);
        }
    }
}
