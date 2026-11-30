using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Bounded asynchronous picking over completed source presentations.
    /// Two result arenas remain owned until readback completes, even on cancel.</summary>
    [DefaultExecutionOrder(2000)]
    public sealed class PickPass:MonoBehaviour,IDisposable
    {
        const int MaximumDraws=65536,MaximumCandidates=131072;
        [StructLayout(LayoutKind.Sequential,Pack=4)]public struct Candidate {public float Distance;public Vector3 Root;public uint Index,Pose,Valid,Owner;}
        sealed class Request {public ulong Id,Offer;public bool Hover,GeometryQuery;public Action<RecordingGeometryGrabHit> Geometry;public Action<bool> GeometryOutcome;public Matrix4x4 ContentFrame;public long GeometrySceneRevision;public uint View;public string Origin;public Matrix4x4 ViewFromRoot;public Ray Ray;public long Time,Epoch;public Func<bool> Current;public double Deadline;public Vector3 CameraPosition,Forward,Right,Up;public Vector4 Projection;public bool Orthographic;public float PixelSize,Limit;public Vector4 NearFar;public Matrix4x4 WorldToClip;public WorkspaceCircleClipSnapshot Clip;public bool ClipCaptured,Tabletop;}
        sealed class Slot {
            public GraphicsBuffer Candidates,Result,ArgumentCounts;
            public void Initialize(){Candidates=new GraphicsBuffer(GraphicsBuffer.Target.Structured,MaximumCandidates,32);Result=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,32);ArgumentCounts=new GraphicsBuffer(GraphicsBuffer.Target.Structured,PointRenderer.MaximumDrawPairs,4);}
            public readonly List<PickDraw> Draws=new List<PickDraw>();public Request Request;public bool InFlight,Cancelled,Readback,TimeoutReported;public int Next,CandidateCount;
            public void Dispose(){Candidates?.Dispose();Result?.Dispose();ArgumentCounts?.Dispose();}
        }
        public ComputeShader shader;
        public PointRenderer points;public DepthCloudRenderer depths;public RoboticsLineRenderer lines;public InstanceRenderer instances;public RoboticsMeshRenderer meshes;public VoxelBrickRenderer voxels;public ImagePanelRenderer images;
        readonly List<RaycastHit> meshHits=new List<RaycastHit>(32);
        readonly Slot[] slots={new Slot(),new Slot()};MeshPickCache colliders;
        Texture2D white;Request queued;ulong serial;bool disposed,released;int captureKernel,pointKernel,lineKernel,depthKernel,surfaceKernel,reduceKernel;
        public event Action<PickResult> Completed;
        public event Action<PickResult> HoverCompleted;public event Action HoverMissed;
        public event Action<string> Failed;public event Action StateChanged;
        public event Action<ulong> Missed;
        public bool Busy=>queued!=null||slots.Any(slot=>slot.InFlight);
        public long ColliderBytes=>colliders?.ResidentBytes??0;
        public int ColliderBakesPending=>colliders?.PendingBakes??0;public int ColliderBakesStarted=>colliders?.BakesStarted??0;
        public IEnumerable<ulong> RetainedPointIds=>Retained(PickPrimitiveKind.Point);
        public IEnumerable<ulong> RetainedInstanceIds=>Retained(PickPrimitiveKind.Instance);
        public IEnumerable<ulong> RetainedLineIds=>Retained(PickPrimitiveKind.Line);
        public IEnumerable<ulong> RetainedDepthIds=>Retained(PickPrimitiveKind.Depth);
        public IEnumerable<ulong> RetainedBlobIds=>slots.Where(slot=>slot.InFlight).SelectMany(slot=>slot.Draws).Select(draw=>draw.BlobId).Distinct();
        IEnumerable<ulong> Retained(PickPrimitiveKind kind)=>slots.Where(slot=>slot.InFlight).SelectMany(slot=>slot.Draws).Where(draw=>draw.Kind==kind).Select(draw=>draw.BlobId).Distinct();
        public void Initialize(){if(shader==null)throw new InvalidOperationException("Picking compute shader is missing");try{shader=Instantiate(shader);foreach(var slot in slots)slot.Initialize();captureKernel=shader.FindKernel("CaptureCounts");pointKernel=shader.FindKernel("Points");lineKernel=shader.FindKernel("Lines");depthKernel=shader.FindKernel("Depth");surfaceKernel=shader.FindKernel("Surface");reduceKernel=shader.FindKernel("Reduce");white=new Texture2D(1,1,TextureFormat.RGBA32,false,true);white.SetPixel(0,0,Color.white);white.Apply(false,true);colliders=new MeshPickCache();}catch{foreach(var slot in slots)slot.Dispose();if(shader!=null)DestroyImmediate(shader);shader=null;if(white!=null)DestroyImmediate(white);white=null;throw;}}
        public ulong RequestPick(uint viewId,string spaceOrigin,Matrix4x4 viewFromRoot,Ray worldRay,long sampleTime,Func<bool> stillCurrent,ulong requestId=0,long ownerEpoch=0,ulong offeredId=0)
        {
            if(disposed)throw new ObjectDisposedException(nameof(PickPass));if(shader==null||colliders==null)throw new InvalidOperationException("Picking is not initialized");
            if(string.IsNullOrEmpty(spaceOrigin)||!spaceOrigin.StartsWith("/",StringComparison.Ordinal))throw new ArgumentException("Pick view origin must be absolute");
            for(int i=0;i<16;i++)if(!Finite(viewFromRoot[i]))throw new ArgumentException("Pick view origin transform must be finite");
            if(!Finite(worldRay.origin)||!Finite(worldRay.direction)||worldRay.direction.sqrMagnitude<.000001f)throw new ArgumentException("Pick ray must be finite and nonzero");
            Cancel();serial=Math.Max(checked(serial+1),requestId);queued=new Request{Id=serial,Offer=offeredId,View=viewId,Origin=spaceOrigin,ViewFromRoot=viewFromRoot,Ray=new Ray(worldRay.origin,worldRay.direction.normalized),Time=sampleTime,Current=stillCurrent,Epoch=ownerEpoch,Deadline=Time.realtimeSinceStartupAsDouble+2};StateChanged?.Invoke();return serial;
        }
        public ulong RequestHover(uint viewId,string spaceOrigin,Matrix4x4 viewFromRoot,Ray worldRay,long sampleTime,Func<bool> stillCurrent,long ownerEpoch=0)
        {
            if(Busy)return 0; // Clicks have priority; hover never cancels or queues behind a click.
            var id=RequestPick(viewId,spaceOrigin,viewFromRoot,worldRay,sampleTime,stillCurrent,0,ownerEpoch);
            queued.Hover=true;return id;
        }
        /// <summary>Read-only visible geometry query. Selection and hover retain priority and ownership.</summary>
        public ulong RequestGeometryCapture(uint viewId,string origin,Matrix4x4 viewFromRoot,Ray ray,long sampleTime,Func<bool> current,Action<RecordingGeometryGrabHit> completed,long ownerEpoch=0,Action<bool> outcome=null)
        {
            if(Busy)return 0;
            var id=RequestPick(viewId,origin,viewFromRoot,ray,sampleTime,current,ownerEpoch:ownerEpoch);
            queued.GeometryOutcome=outcome;queued.GeometryQuery=true;queued.Geometry=completed??throw new ArgumentNullException(nameof(completed));return id;
        }
        void ReportFailure(Request request,string reason){if(request?.GeometryQuery==true){request.GeometryOutcome?.Invoke(false);request.Geometry?.Invoke(null);}else if(request?.Hover==true)HoverMissed?.Invoke();else Failed?.Invoke(reason);}
        void ReportMiss(Request request){if(request.GeometryQuery){request.GeometryOutcome?.Invoke(GeometryMissCurrent(request));request.Geometry?.Invoke(null);}else if(request.Hover)HoverMissed?.Invoke();else Missed?.Invoke(request.Id);}
        void ReportHit(Request request,PickResult hit){if(request.Hover)HoverCompleted?.Invoke(hit);else Completed?.Invoke(hit);}
        public IEnumerable<ulong> RetainedBlobIdsForEpoch(long epoch)=>slots.Where(slot=>slot.InFlight&&slot.Request.Epoch==epoch).SelectMany(slot=>slot.Draws).Select(draw=>draw.BlobId).Distinct();
        static void CancelGeometry(Request request){if(request?.GeometryQuery!=true)return;var done=request.Geometry;request.Geometry=null;request.GeometryOutcome?.Invoke(false);done?.Invoke(null);}
        public void Cancel(){var waiting=queued;queued=null;CancelGeometry(waiting);foreach(var slot in slots)if(slot.InFlight){slot.Cancelled=true;CancelGeometry(slot.Request);if(!slot.Readback)Drain(slot,null);}}
        public void CancelGeometryCapture(ulong requestId)
        {
            if(requestId==0)return;
            if(queued?.GeometryQuery==true&&queued.Id==requestId){var waiting=queued;queued=null;CancelGeometry(waiting);}
            foreach(var slot in slots)if(slot.InFlight&&slot.Request.GeometryQuery&&slot.Request.Id==requestId){slot.Cancelled=true;CancelGeometry(slot.Request);if(!slot.Readback)Drain(slot,null);}
        }
        public void Clear(){Cancel();colliders?.Clear();}
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        GraphicsBuffer motionDummy;
        void LateUpdate(){if(points!=null&&points.SpatialViews==null)RenderPreparedView(0,points.RenderCamera);}
        /// <summary>Call after a view's renderer passes prepare indirect arguments,
        /// before another view reuses them. SpatialViewPresentation calls this in
        /// every camera pass. Standalone fixtures retain the LateUpdate fallback.</summary>
        public void RenderPreparedView(uint viewId,Camera camera)
        {
            colliders?.Poll();
            if(disposed||camera==null)return;foreach(var pending in slots)if(pending.InFlight&&pending.Readback&&!pending.TimeoutReported&&Time.realtimeSinceStartupAsDouble>pending.Request.Deadline){pending.TimeoutReported=true;pending.Cancelled=true;ReportFailure(pending.Request,"GPU pick readback timed out; resources remain owned until its completion");}
            if(points.motion==null||!points.motion.ContentReady||!points.motion.Interactive||points.motion.Visibility==WorkspaceVisibility.Hidden||points.motion.manipulating){Cancel();return;}
            var slot=slots.FirstOrDefault(value=>value.InFlight&&!value.Readback&&value.Request.View==viewId);
            var request=slot?.Request??queued;if(request==null||request.View!=viewId)return;
            if(Time.realtimeSinceStartupAsDouble>request.Deadline){queued=null;if(slot!=null)Drain(slot,"Pick query timed out; narrow visible source density");else ReportFailure(request,"Pick query timed out");return;}
            if(!Current(request)){queued=null;CancelGeometry(request);if(slot!=null){slot.Cancelled=true;Drain(slot,null);}return;}
            if(slot==null){slot=slots.FirstOrDefault(value=>!value.InFlight);if(slot==null)return;
                queued=null;slot.Request=request;slot.Cancelled=slot.Readback=slot.TimeoutReported=false;slot.Draws.Clear();slot.InFlight=true;slot.Next=slot.CandidateCount=0;
                request.ContentFrame=points.motion.transform.localToWorldMatrix;if(request.GeometryQuery&&points.GetComponent<WorkspacePresenter>()?.Session is RerunXRSession captureSession){request.GeometrySceneRevision=captureSession.PresentationSceneRevision;request.Time=captureSession.Scene.Cursor??captureSession.Timeline.Current.t;}request.Clip=points.CaptureCircleClip(camera);request.ClipCaptured=true;request.Tabletop=points.SpatialViews?.Offscreen!=true;
                request.CameraPosition=camera.transform.position;request.Forward=camera.transform.forward;request.Right=camera.transform.right;request.Up=camera.transform.up;request.Orthographic=camera.orthographic;request.NearFar=new Vector4(camera.nearClipPlane,camera.farClipPlane,0,0);request.WorldToClip=camera.projectionMatrix*camera.worldToCameraMatrix;request.Limit=Vector3.Distance(request.Ray.origin,camera.transform.position);float farRadius=0;for(int corner=0;corner<4;corner++)farRadius=Mathf.Max(farRadius,Vector3.Distance(camera.ViewportToWorldPoint(new Vector3((corner&1)==0?0:1,(corner&2)==0?0:1,camera.farClipPlane)),camera.transform.position));request.Limit+=farRadius;request.PixelSize=2/(Mathf.Abs(camera.projectionMatrix.m11)*camera.scaledPixelHeight);request.Projection=new Vector4(Mathf.Abs(camera.projectionMatrix.m00)*camera.scaledPixelWidth,Mathf.Abs(camera.projectionMatrix.m11)*camera.scaledPixelHeight,camera.scaledPixelWidth,camera.scaledPixelHeight);
                try{foreach(var sourceDraw in Sources(viewId,camera)){var draw=points.Motion.Decorate(sourceDraw);if(!Touches(draw,request.Ray,camera))continue;if(slot.Draws.Count>=MaximumDraws){Finish(slot,"Pick draw metadata exceeds bounded query capacity");return;}if(draw.MotionPositions!=null){draw.MotionBuffer=new GraphicsBuffer(GraphicsBuffer.Target.Structured,draw.MotionPositions.Length,12);draw.MotionBuffer.SetData(draw.MotionPositions);draw.MotionPositions=null;}slot.Draws.Add(draw);if(draw.DepthResource!=null)points.Residency.PinDepth(draw.DepthResource);if(draw.NextDepthResource!=null)points.Residency.PinDepth(draw.NextDepthResource);}
                shader.SetInt("_ArgumentCount",points.IndirectArguments.count);shader.SetBuffer(captureKernel,"_PointArguments",points.IndirectArguments);shader.SetBuffer(captureKernel,"_ArgumentCounts",slot.ArgumentCounts);shader.Dispatch(captureKernel,(points.IndirectArguments.count+255)/256,1,1);
                }catch(Exception error){Drain(slot,error.Message);return;}
            }
            bool submitted=true;
            try{
                shader.SetVector("_RayOrigin",request.Ray.origin);shader.SetVector("_RayDirection",request.Ray.direction);shader.SetFloat("_MaxDistance",request.Limit);shader.SetVector("_CameraNearFar",request.NearFar);shader.SetMatrix("_WorldToClip",request.WorldToClip);
                shader.SetVector("_CameraPosition",request.CameraPosition);shader.SetVector("_CameraForward",request.Forward);shader.SetVector("_CameraRight",request.Right);shader.SetVector("_CameraUp",request.Up);
                shader.SetInt("_Orthographic",request.Orthographic?1:0);shader.SetFloat("_WorldUnitsPerPixel",request.PixelSize);shader.SetVector("_ProjectionPixelScale",request.Projection);
                WorkspaceCircleClipBinding.Bind(shader,request.Clip);
                int count=slot.CandidateCount;var timer=System.Diagnostics.Stopwatch.StartNew();int processed=0;
                for(;slot.Next<slot.Draws.Count;slot.Next++){
                    if(processed>=128||processed>0&&timer.Elapsed.TotalMilliseconds>=1)break;processed++;
                    var draw=slot.Draws[slot.Next];
                    int groups=draw.Kind==PickPrimitiveKind.Mesh||draw.Kind==PickPrimitiveKind.Voxel||draw.Kind==PickPrimitiveKind.Instance?1:((draw.Kind==PickPrimitiveKind.Depth?draw.SampleCount:draw.Count)+255)/256;
                    if(groups==0)continue;if(groups>MaximumCandidates-count)throw new InvalidOperationException("Pick reduction arena exceeds bounded query capacity");
                    int owner=slot.Next;shader.SetInt("_OwnerIndex",owner);shader.SetInt("_PoseIndex",(int)draw.PoseIndex);shader.SetInt("_CandidateOffset",count);
                    shader.SetMatrix("_WorldToRoot",draw.Scene.inverse);shader.SetMatrix("_GeometryToWorld",draw.Scene*draw.RootFromGeometry);
                    shader.SetInt("_AxisArrows",draw.AxisArrows?1:0);var combined=draw.Scene*draw.RootFromGeometry;shader.SetFloat("_RadiusScale",draw.RadiusScale??RadiusScale(combined,draw.Kind==PickPrimitiveKind.Line));
                    if(draw.Texture!=null&&draw.TextureBlobId!=0)images?.Borrow(slot,draw.TextureBlobId);
                    if(draw.Kind==PickPrimitiveKind.Mesh||draw.Kind==PickPrimitiveKind.Voxel||draw.Kind==PickPrimitiveKind.Instance){
                        if(!colliders.TryRaycasts(draw,request.Ray,request.Limit,meshHits))break;
                        for(int hitIndex=meshHits.Count-1;hitIndex>=0;hitIndex--)if(!request.Clip.ContainsWorldPoint(meshHits[hitIndex].point))meshHits.RemoveAt(hitIndex);
                        if(meshHits.Count==0)continue;
                        groups=meshHits.Count;if(groups>MaximumCandidates-count)throw new InvalidOperationException("Textured mesh pick candidates exceed bounded reduction capacity");
                        for(int hitIndex=0;hitIndex<meshHits.Count;hitIndex++){shader.SetInt("_CandidateOffset",count+hitIndex);BindSurface(slot,draw,meshHits[hitIndex]);shader.SetBuffer(surfaceKernel,"_Candidates",slot.Candidates);shader.Dispatch(surfaceKernel,1,1,1);submitted=true;}
                    }else{
                        int kernel=draw.Kind==PickPrimitiveKind.Point?pointKernel:draw.Kind==PickPrimitiveKind.Line?lineKernel:depthKernel;
                        shader.SetInt("_Count",draw.Count);shader.SetInt("_Base",draw.BaseOffset);shader.SetBuffer(kernel,"_Candidates",slot.Candidates);
                        if(draw.Kind==PickPrimitiveKind.Depth)
                        {
                            DepthGpu.Bind(shader,kernel,draw.DepthResource);
                            DepthGpu.BindInterpolation(shader,kernel,draw.DepthResource,draw.NextDepthResource,draw.DepthInterpolationFraction);
                            BindDepth(draw);
                        }
                        else{shader.SetBuffer(kernel,"_Geometry",draw.Buffer);if(draw.Kind==PickPrimitiveKind.Point||draw.Kind==PickPrimitiveKind.Line){if(motionDummy==null){motionDummy=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,12);motionDummy.SetData(new[]{Vector3.zero});}if(draw.MotionBuffer!=null)shader.EnableKeyword("RERUN_MOTION");else shader.DisableKeyword("RERUN_MOTION");shader.SetInt("_MotionCount",draw.MotionBuffer?.count??0);shader.SetBuffer(kernel,"_MotionPositions",draw.MotionBuffer??motionDummy);}if(draw.Kind==PickPrimitiveKind.Point){shader.SetInt("_HasArgumentCount",draw.HasArgumentCount?1:0);shader.SetInt("_ArgumentIndex",draw.ArgumentIndex);shader.SetBuffer(kernel,"_ArgumentCounts",slot.ArgumentCounts);}}
                        shader.Dispatch(kernel,groups,1,1);submitted=true;
                    }
                    count+=groups;
                }
                slot.CandidateCount=count;if(slot.Next<slot.Draws.Count){points.Residency.QueuePointDraws();points.Residency.CompletePointDraws(includeDepthDraws:false);return;}
                if(count==0){Drain(slot,null,()=>{if(!disposed&&Current(request))ReportMiss(request);});return;}
                shader.SetInt("_InputCount",count);shader.SetBuffer(reduceKernel,"_InputCandidates",slot.Candidates);shader.SetBuffer(reduceKernel,"_Result",slot.Result);shader.Dispatch(reduceKernel,1,1,1);
                // Compute commands precede this fence; ring slots can be reused
                // after it passes, without waiting for the CPU readback callback.
                points.Residency.QueuePointDraws();points.Residency.CompletePointDraws(includeDepthDraws:false);
                slot.Readback=true;try{AsyncGPUReadback.Request(slot.Result,result=>{
                    if(result.hasError){Finish(slot,"GPU pick readback failed");return;}
                    var values=result.GetData<Candidate>();if(values.Length!=1){Finish(slot,"GPU pick returned malformed result");return;}
                    var value=values[0];PickResult selected=null;RecordingGeometryGrabHit geometry=null;
                    if(value.Valid!=0&&value.Owner<slot.Draws.Count){var draw=slot.Draws[(int)value.Owner];if(request.GeometryQuery){var world=draw.Scene.MultiplyPoint3x4(value.Root);if(Finite(world)&&Finite(value.Distance)&&value.Distance>=0)geometry=new RecordingGeometryGrabHit(world,request.ContentFrame.inverse.MultiplyPoint3x4(world),request.ContentFrame,value.Distance,draw.Entity.Key,draw.Kind,draw.BlobId,draw.Entity.SelectionTime??request.Time,request.Ray,request.Clip,value.Index,value.Pose){SceneRevision=request.GeometrySceneRevision};}else{var context=ViewContext.Read(draw.Entity.Parameters);var viewFromRoot=draw.Entity.SelectionOffer.HasValue?RoboticsMeshRenderer.Matrix(context.ViewFromRoot):request.ViewFromRoot;var origin=draw.Entity.SelectionOffer.HasValue?context.Origin:request.Origin;var local=viewFromRoot.MultiplyPoint3x4(value.Root);if(Finite(local)&&Finite(value.Distance)&&value.Distance>=0)selected=new PickResult(request.Id,draw.Entity.Key,(string)draw.Entity.Parameters["entity_path"],origin,draw.Kind,value.Index,value.Pose,draw.BlobId,new[]{(double)local.x,local.y,local.z},value.Distance,draw.Entity.SelectionTime??request.Time,draw.Entity.SelectionOffer??request.Offer);}}
                    bool publish=!disposed&&!slot.Cancelled&&Current(request);Finish(slot,null);if(publish){if(request.GeometryQuery){request.GeometryOutcome?.Invoke(value.Valid==0&&GeometryMissCurrent(request));request.Geometry?.Invoke(geometry);}else if(selected!=null)ReportHit(request,selected);else ReportMiss(request);}
                });}catch{slot.Readback=false;throw;}
            }catch(Exception error){if(submitted){Drain(slot,error.Message);}else Finish(slot,error.Message);}
        }
        bool GeometryMissCurrent(Request request)
        {
            if(!request.ClipCaptured)return false;
            var clip=points.motion?.SpatialPresentation?.PresentedClip??default;if(clip.Enabled!=request.Clip.Enabled||clip.Revision!=request.Clip.Revision)return false;
            var frame=points.motion.transform.localToWorldMatrix;for(int i=0;i<16;i++)if(Mathf.Abs(frame[i]-request.ContentFrame[i])>.00001f)return false;
            var session=points.GetComponent<WorkspacePresenter>()?.Session;return session==null||session.PresentationSceneRevision==request.GeometrySceneRevision;
        }
        bool Current(Request request)
        {
            if(request.Current!=null&&!request.Current())return false;
            if(!request.ClipCaptured||!request.Tabletop)return true;
            // Manipulation resolves/rebases the captured material point against the current clip.
            // Selection and hover keep their existing exact-frame rejection rule.
            var current=points.motion?.SpatialPresentation?.PresentedClip??default;
            if(request.GeometryQuery)return current.Enabled==request.Clip.Enabled;
            return current.Enabled==request.Clip.Enabled&&current.Revision==request.Clip.Revision;
        }
        IEnumerable<PickDraw> Sources(uint view,Camera camera){if(instances!=null)foreach(var draw in instances.PickDraws(view,camera))yield return draw;foreach(var draw in points.PickDraws(view))yield return draw;if(depths!=null)foreach(var draw in depths.PickDraws(view))yield return draw;if(lines!=null)foreach(var draw in lines.PickDraws(view))yield return draw;if(meshes!=null)foreach(var draw in meshes.PickDraws(view))yield return draw;if(voxels!=null)foreach(var draw in voxels.PickDraws(view))yield return draw;}
        static float RadiusScale(Matrix4x4 matrix,bool line){var x=matrix.MultiplyVector(Vector3.right).magnitude;if(line)return new Vector3(matrix.m00,matrix.m01,matrix.m02).magnitude;var y=matrix.MultiplyVector(Vector3.up).magnitude;var z=matrix.MultiplyVector(Vector3.forward).magnitude;return Mathf.Pow(x*y*z,.3333f);}
        static bool Touches(PickDraw draw,Ray ray,Camera camera){var bounds=TransformBounds(draw.LocalBounds,draw.Scene*draw.RootFromGeometry);var farDepth=Mathf.Max(0,Vector3.Dot(bounds.center-camera.transform.position,camera.transform.forward)+bounds.extents.magnitude);var pixelSize=2/(Mathf.Abs(camera.projectionMatrix.m11)*camera.scaledPixelHeight)*(camera.orthographic?1:farDepth);var radiusMatrix=draw.Kind==PickPrimitiveKind.Depth?draw.Scene*DepthCloudRenderer.Matrix(draw.Depth.root_from_rdf):draw.Scene*draw.RootFromGeometry;float radius=Mathf.Max(draw.MaxWorldRadius*(draw.RadiusScale??RadiusScale(radiusMatrix,draw.Kind==PickPrimitiveKind.Line)),draw.MaxScreenRadius*pixelSize);bounds.Expand(radius*2+.00001f);return bounds.IntersectRay(ray);}
        static Bounds TransformBounds(Bounds source,Matrix4x4 matrix){var result=new Bounds(matrix.MultiplyPoint3x4(source.center),Vector3.zero);for(int i=0;i<8;i++)result.Encapsulate(matrix.MultiplyPoint3x4(source.center+Vector3.Scale(source.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))));return result;}
        void BindDepth(PickDraw draw){var p=draw.Depth;shader.SetFloat("_RadiusScale",RadiusScale(draw.Scene*DepthCloudRenderer.Matrix(p.root_from_rdf),false));shader.SetInt("_SampleCount",draw.SampleCount);shader.SetVector("_Intrinsics",new Vector4(p.intrinsics[0],p.intrinsics[1],p.intrinsics[2],p.intrinsics[3]));shader.SetMatrix("_CameraToRoot",DepthCloudRenderer.Matrix(p.root_from_rdf));shader.SetFloat("_Fill",p.point_fill_ratio*p.point_radius_scale);shader.SetInt("_Colormap",p.colormap);shader.SetVector("_DepthRange",new Vector4(p.depth_range[0],p.depth_range[1],0,0));var origin=p.sample_origin??new[]{0,0};var size=p.source_resolution??new[]{draw.DepthResource.Tile.Width,draw.DepthResource.Tile.Height};shader.SetVector("_Sample",new Vector4(origin[0],origin[1],Math.Max(1,p.sample_stride),0));shader.SetVector("_SourceSize",new Vector4(size[0],size[1],0,0));shader.SetInt("_HasSurfaceTexture",draw.Texture!=null?1:0);shader.SetTexture(depthKernel,"_SurfaceTexture",draw.Texture!=null?draw.Texture:white);}
        void BindSurface(Slot slot,PickDraw draw,RaycastHit hit){var tile=draw.Mesh;var bary=hit.barycentricCoordinate;float alpha=0;var uv=Vector2.zero;for(int i=0;i<3;i++){int vertex=BitConverter.ToInt32(tile.Frame,BinaryHeader.Size+tile.IndicesOffset+(hit.triangleIndex*3+i)*4);alpha+=tile.Frame[BinaryHeader.Size+tile.ColoursOffset+vertex*4+3]/255f*bary[i];if((tile.OptionalFlags&1)!=0)uv+=new Vector2(BitConverter.ToSingle(tile.Frame,BinaryHeader.Size+tile.TexcoordsOffset+vertex*8),BitConverter.ToSingle(tile.Frame,BinaryHeader.Size+tile.TexcoordsOffset+vertex*8+4))*bary[i];}var root=draw.Scene.inverse.MultiplyPoint3x4(hit.point);shader.SetVector("_SurfaceRoot",root);shader.SetVector("_SurfaceWorld",hit.point);shader.SetVector("_SurfaceUv",uv);shader.SetFloat("_SurfaceDistance",hit.distance);shader.SetFloat("_SurfaceAlpha",alpha*tile.AlbedoFactor[3]/255f*(draw.SurfaceOpacity??1));shader.SetInt("_Count",draw.DeliveredInstance.HasValue?(int)draw.DeliveredInstance.Value:hit.triangleIndex);shader.SetInt("_HasSurfaceTexture",draw.Texture!=null?1:0);shader.SetTexture(surfaceKernel,"_SurfaceTexture",draw.Texture!=null?draw.Texture:white);}
        void Drain(Slot slot,string error,Action done=null){if(slot.Readback)return;slot.Readback=true;points.Residency.QueuePointDraws();points.Residency.CompletePointDraws(includeDepthDraws:false);AsyncGPUReadback.Request(slot.Candidates,32,0,_=>{bool publish=!slot.Cancelled;Finish(slot,error);if(publish)done?.Invoke();});}
        void Finish(Slot slot,string error){var completedRequest=slot.Request;bool report=!disposed&&!slot.Cancelled;images?.ReleaseBorrowed(slot);foreach(var draw in slot.Draws){if(draw.DepthResource!=null)points.Residency.UnpinDepth(draw.DepthResource);if(draw.NextDepthResource!=null)points.Residency.UnpinDepth(draw.NextDepthResource);draw.MotionBuffer?.Dispose();}slot.Draws.Clear();slot.Request=null;slot.InFlight=false;slot.Readback=false;StateChanged?.Invoke();if(error!=null&&report)ReportFailure(completedRequest,error);if(disposed)ReleaseDisposed();}
        void ReleaseDisposed(){if(released||slots.Any(slot=>slot.InFlight))return;released=true;motionDummy?.Dispose();motionDummy=null;foreach(var slot in slots)slot.Dispose();colliders?.Dispose();colliders=null;if(shader!=null)DestroyOwned(shader);shader=null;if(white!=null)DestroyOwned(white);white=null;}
        static void DestroyOwned(UnityEngine.Object value){if(Application.isPlaying)Destroy(value);else DestroyImmediate(value);}
        public void Dispose(){if(disposed)return;disposed=true;Cancel();ReleaseDisposed();}
        void OnDestroy(){Dispose();}
    }
}
