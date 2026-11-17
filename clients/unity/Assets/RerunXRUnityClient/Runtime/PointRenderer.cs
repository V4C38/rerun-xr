using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed class PointRenderer : MonoBehaviour
    {
        public readonly MotionGeometry Motion=new MotionGeometry();

        public const int MaximumDrawPairs=131072;
        public int RenderLayer;
        public ComputeShader lod;
        public Material material;
        public Camera view;
        public SpatialViewPresentation SpatialViews;
        public Camera RenderCamera => SpatialViews?.CurrentCamera ?? view;
        public bool Allows(uint viewId) => SpatialViews == null || SpatialViews.Allows(viewId);
        public int DrawLayer => SpatialViews != null && SpatialViews.Offscreen ? SpatialViewPresentation.OffscreenLayer : RenderLayer;
        public Matrix4x4 SceneMatrixFor(uint viewId) => SpatialViews == null ? transform.localToWorldMatrix*wireToUnity*Matrix4x4.Translate(-recordingCenter) : SpatialViews.SceneMatrixFor(viewId);
        public WorkspaceCircleClipSnapshot CaptureCircleClip(Camera cameraOverride=null)
        {
            // Camera identity does not classify a pass: XR eyes and review cameras
            // share the world cylinder. Only recorded-view offscreen passes bypass it.
            if(SpatialViews?.SubmittingGeometry==true)return SpatialViews.SubmissionClip;
            if(SpatialViews?.Offscreen==true)return WorkspaceCircleClipSnapshot.Disabled;
            return motion?.SpatialPresentation?.PresentedClip??WorkspaceCircleClipSnapshot.Disabled;
        }
        public void BindCircleClip(MaterialPropertyBlock block,Camera cameraOverride=null)=>WorkspaceCircleClipBinding.Bind(block,CaptureCircleClip(cameraOverride));

        public MotionSystem motion;
        public Matrix4x4 wireToUnity = Matrix4x4.identity;
        public Vector3 recordingCenter;
        public int maxVisiblePoints = 1000000;
        [NonSerialized] public int ReservedDepthPoints;
        public float targetPixelsPerPoint = 2;
        public GpuResidency Residency { get; private set; }
        public InstancePoseResources PoseResources {get;private set;}
        public GraphicsBuffer IndirectArguments => args;
        readonly PointHighlightState highlights=new PointHighlightState();
        public Color highlightColor=new Color32(24,106,221,255);
        public void SetSelected(PresentationKey? key)=>highlights.Select(key);
        public void SetHovered(PresentationKey key)=>highlights.Hover(key,Time.realtimeSinceStartupAsDouble);
        public void ClearHover()=>highlights.ClearHover();
        public PresentationKey? HoveredSource=>highlights.HoveredAt(Time.realtimeSinceStartupAsDouble);
        public bool HasPresentation(PresentationKey key)=>CurrentGroups().Any(group=>group.Key.Equals(key)&&group.Ids.Any(id=>Residency.TryPointSlot(id,out _)));
        public int HighlightFor(PresentationKey key)=>highlights.Index(key,Time.realtimeSinceStartupAsDouble);
        public int LastDrawPairs {get;private set;}
        GraphicsBuffer args, wanted, total, groupSlots;
        int reset, count, finalize;
        readonly uint[] slotUpload=new uint[MaximumDrawPairs];
        readonly double[] poseAffine=new double[12],rootPose=new double[12];
        sealed class Group
        {
            public PresentationKey Key;
            public SceneEntity Source;
            public Matrix4x4? ViewBasis;
            public ulong[] Ids;
            public PoseDrawParameters Pose;
            public readonly MaterialPropertyBlock Properties=new MaterialPropertyBlock();
            public int SlotBase,TileCount,DrawBase,DrawCount;
            public InstancePoseResources.Resource Resource;
            public bool Live;
            public bool BoundsValid;
            public Vector3 Min,Max;
        }
        readonly PointPresentationEpochs<Group> epochs=new PointPresentationEpochs<Group>();
        bool retainComplete;
        public IEnumerable<ulong> RequiredPointPoseIds=>epochs.RequiredPoses;
        public IEnumerable<ulong> RetainedPointResources=>epochs.RequiredPoints.Concat(epochs.RequiredPoses).Distinct();
        public int PendingPresentations=>epochs.PendingCount;
        public void SetPresentationContinuity(bool retain){retainComplete=retain;}
        public void ClearPresentationEpochs(){highlights.ClearHover();epochs.Clear();draws.Clear();sourceScene=null;sceneIdentity=null;}
        readonly List<Group> draws=new List<Group>();
        IEnumerable<SceneEntity> sourceScene;object sceneIdentity;
        bool hasScene;
        Group legacy;
        void Awake()
        {
            Camera.onPostRender+=AfterBuiltinCamera;RenderPipelineManager.endCameraRendering+=AfterScriptableCamera;RenderPipelineManager.endContextRendering+=AfterScriptableFrame;
            Residency=new GpuResidency(128*1024*1024);PoseResources=new InstancePoseResources();
            args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,MaximumDrawPairs,GraphicsBuffer.IndirectDrawArgs.size);
            wanted=new GraphicsBuffer(GraphicsBuffer.Target.Structured,MaximumDrawPairs,4);total=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4);
            groupSlots=new GraphicsBuffer(GraphicsBuffer.Target.Structured,MaximumDrawPairs,4);
            lod=Instantiate(lod);material=Instantiate(material);material.enableInstancing=true;
            reset=lod.FindKernel("Reset");count=lod.FindKernel("Count");finalize=lod.FindKernel("Finalize");
            foreach(var kernel in new[]{reset,count,finalize}){
                lod.SetBuffer(kernel,"_Arena",Residency.Arena);lod.SetBuffer(kernel,"_Slots",groupSlots);
                lod.SetBuffer(kernel,"_Wanted",wanted);lod.SetBuffer(kernel,"_Total",total);lod.SetBuffer(kernel,"_Args",args);
            }
            material.SetBuffer("_Arena",Residency.Arena);
        }
        static readonly WaitForEndOfFrame EndOfFrame=new WaitForEndOfFrame();
        Coroutine endFrameRetirement;
        void OnEnable(){endFrameRetirement=StartCoroutine(RetireCancelledCameraDraws());}
        void OnDisable(){if(endFrameRetirement!=null){StopCoroutine(endFrameRetirement);endFrameRetirement=null;}}
        IEnumerator RetireCancelledCameraDraws()
        {
            while(true){yield return EndOfFrame;
                // All camera work for this frame is now submitted (or cancelled
                // because its camera was disabled). A new fence is ordered after
                // every submitted draw; existing in-flight reads remain covered.
                Residency?.CompletePointDraws();PoseResources?.CompleteReads();
            }
        }
        bool followLive;
        readonly HashSet<ulong> livePointIds=new HashSet<ulong>();
        public void SetLiveMode(bool value){if(followLive==value)return;followLive=value;RefreshLivePoints();}
        void RefreshLivePoints(){livePointIds.Clear();if(sourceScene==null)return;foreach(var id in LivePointClassification.Collect(sourceScene,followLive))livePointIds.Add(id);if(followLive)foreach(var group in epochs.Visible)if(group.Value.Live)foreach(var id in group.Points)livePointIds.Add(id);}
        public bool Apply(IEnumerable<ulong> ids,BlobCache cache,int bytes){
            RefreshLivePoints();var ready=Residency.ApplyPoints(ids.Concat(epochs.RequiredPoints).Distinct(),livePointIds,cache,bytes);
            var committed=epochs.Commit(id=>Residency.TryPointSlot(id,out _),id=>PoseResources.Get(id)!=null);return ready&&committed;
        }
        public void SetScene(IEnumerable<SceneEntity> entities)
        {
            if(ReferenceEquals(sceneIdentity,entities))return;
            draws.Clear();
            var source=entities.ToArray();if(highlights.Hovered.HasValue&&!source.Any(entity=>entity.kind=="points"&&entity.Key.Equals(highlights.Hovered.Value)))highlights.ClearHover();var next=new List<PointPresentationEpochs<Group>.Candidate>();
            foreach(var entity in source.Where(entity=>entity.kind=="points")){
                var pose=PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids);var group=new Group{Key=entity.Key,Source=entity,ViewBasis=PresentedBasis(entity),Ids=entity.blob_ids,Pose=pose,Live=LivePointClassification.Collect(new[]{entity},followLive).Any()};
                next.Add(new PointPresentationEpochs<Group>.Candidate(group.Key,group,group.Ids,pose.PoseBlobId.HasValue?new[]{pose.PoseBlobId.Value}:Array.Empty<ulong>()));
            }
            epochs.Set(next,retainComplete,Residency.PointCapacity);sourceScene=source;sceneIdentity=entities;hasScene=true;RefreshLivePoints();
        }
        IEnumerable<Group> CurrentGroups()
        {
            if(hasScene)return epochs.Visible.Select(epoch=>epoch.Value);
            if(legacy==null)legacy=new Group{Pose=PoseDrawParameters.Read(new Newtonsoft.Json.Linq.JObject(),Array.Empty<ulong>())};
            legacy.Ids=Residency.ActivePointIds.ToArray();legacy.BoundsValid=false;return new[]{legacy};
        }
        static Matrix4x4? PresentedBasis(SceneEntity entity)
        {
            var values=entity.Parameters["view_from_root"] as Newtonsoft.Json.Linq.JArray;
            if(values==null)return null;
            var affine=values.Select(value=>(double)value).ToArray();
            return WorkspacePresenter.Axes((string)entity.Parameters["view_coordinates"])*RoboticsMeshRenderer.Matrix(affine);
        }
        Matrix4x4 GroupScene(Group group)=>SpatialViews!=null&&group.ViewBasis.HasValue?SpatialViews.SceneMatrixFor(group.Key.ViewId,group.ViewBasis.Value):SceneMatrixFor(group.Key.ViewId);
        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            foreach(var group in draws){if(group.Key.ViewId!=viewId||group.Source==null)continue;
                for(var pose=0;pose<Math.Max(1,group.Resource?.Wire.Count??0);pose++){
                    if(group.Resource!=null&&group.Resource.Wire.Count>0)group.Resource.Wire.Affine(pose,poseAffine);else Array.Copy(PoseDrawParameters.Identity,poseAffine,12);
                    PoseDrawParameters.Compose(group.Pose.RootFromGeometry,poseAffine,rootPose);
                    var localTile=0;foreach(var id in group.Ids){if(!Residency.TryPointSlot(id,out var slot)||!Residency.TryPointPick(id,out var metadata))continue;
                        if(Residency.TryPointBounds(id,out var lo,out var hi))yield return new PickDraw{Entity=group.Source,BlobId=id,Kind=PickPrimitiveKind.Point,Buffer=Residency.Arena,Arguments=args,HasArgumentCount=true,ArgumentIndex=group.DrawBase+pose*group.TileCount+localTile,Count=metadata.Count,BaseOffset=(int)slot*GpuResidency.SlotBytes,RootFromGeometry=Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry))*RoboticsMeshRenderer.Matrix(poseAffine),Scene=GroupScene(group),LocalBounds=new Bounds((lo+hi)*.5f,hi-lo),PoseIndex=(uint)pose,MaxWorldRadius=metadata.WorldRadius,MaxScreenRadius=metadata.ScreenRadius};localTile++;
                    }
                }
            }
        }
        bool Bounds(Group group,out Vector3 min,out Vector3 max)
        {
            var resource=group.Pose.PoseBlobId.HasValue?PoseResources.Get(group.Pose.PoseBlobId.Value):null;
            if(group.Pose.PoseBlobId.HasValue&&resource==null){min=max=default;return false;}
            if(resource!=null)group.Pose.Validate(resource.Wire);
            if(group.Source!=null&&group.Ids.Length==1){var animated=Motion.Get(group.Source,group.Ids[0]);if(animated!=null){var box=animated.Bounds;var matrix=Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry));min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;for(int c=0;c<8;c++){var p=matrix.MultiplyPoint3x4(box.center+Vector3.Scale(box.extents,new Vector3((c&1)==0?-1:1,(c&2)==0?-1:1,(c&4)==0?-1:1)));min=Vector3.Min(min,p);max=Vector3.Max(max,p);}return true;}}
            if(group.BoundsValid&&Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry))==RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry)){min=group.Min;max=group.Max;return true;}
            min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;var any=false;var complete=true;
            for(var p=0;p<Math.Max(1,resource?.Wire.Count??0);p++){
                if(resource!=null&&resource.Wire.Count>0)resource.Wire.Affine(p,poseAffine);else Array.Copy(PoseDrawParameters.Identity,poseAffine,12);
                PoseDrawParameters.Compose(group.Pose.RootFromGeometry,poseAffine,rootPose);
                foreach(var id in group.Ids){
                    if(!Residency.TryPointBounds(id,out var lo,out var hi)){complete=false;continue;}
                    for(var corner=0;corner<8;corner++){
                        double x=(corner&1)==0?lo.x:hi.x,y=(corner&2)==0?lo.y:hi.y,z=(corner&4)==0?lo.z:hi.z;
                        var point=new Vector3();for(var a=0;a<3;a++){
                            var value=rootPose[a]*x+rootPose[3+a]*y+rootPose[6+a]*z+rootPose[9+a];
                            if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new InvalidDataException("Composed point bounds exceed render precision");point[a]=(float)value;
                        }
                        var originalPlacement=RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry);var placement=Motion.Placement(group.Source,originalPlacement);if(placement!=originalPlacement)point=placement.MultiplyPoint3x4(originalPlacement.inverse.MultiplyPoint3x4(point));min=Vector3.Min(min,point);max=Vector3.Max(max,point);any=true;
                    }
                }
            }
            if(any&&complete&&Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry))==RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry)){group.BoundsValid=true;group.Min=min;group.Max=max;}return any;
        }
        public bool TryRootBounds(out Vector3 min,out Vector3 max)=>RootBounds(null,out min,out max);
        public bool TryRootBounds(PresentationKey key,out Vector3 min,out Vector3 max)=>RootBounds(key,out min,out max);
        public bool TryRootBounds(uint entityIndex,out Vector3 min,out Vector3 max)
        {
            min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;var any=false;
            foreach(var group in CurrentGroups())if(group.Key.EntityIndex==entityIndex&&Bounds(group,out var lo,out var hi)){min=Vector3.Min(min,lo);max=Vector3.Max(max,hi);any=true;}return any;
        }
        bool RootBounds(PresentationKey? key,out Vector3 min,out Vector3 max)
        {
            min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;var any=false;
            foreach(var group in CurrentGroups())if((!key.HasValue||group.Key.Equals(key.Value))&&Bounds(group,out var lo,out var hi)){min=Vector3.Min(min,lo);max=Vector3.Max(max,hi);any=true;}return any;
        }
        readonly List<XRDisplaySubsystem> qualityDisplays=new List<XRDisplaySubsystem>();
        readonly FrameTiming[] qualityTimings=new FrameTiming[1];
        RenderBudgetPolicy qualityPolicy;
        double nextQualitySample;
        ulong lastQualityFrame;
        double qualityIntervalSum;int qualityIntervalFrames;float qualityResolutionCeiling=.9f;
        public double FrameIntervalMilliseconds {get;private set;}
        public float RenderResolutionScale=>GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline?pipeline.renderScale:1;
        public double CpuWorkMilliseconds {get;private set;}
        public double GpuWorkMilliseconds {get;private set;}
        public float DisplayRefreshHz {get;private set;}
        public bool HasHeadsetTiming=>qualityPolicy?.HasTiming==true;
        public bool QualityReduced=>qualityPolicy!=null;
        public void ResetQuality(){qualityPolicy?.Reset();if(qualityPolicy!=null)maxVisiblePoints=qualityPolicy.Points;nextQualitySample=0;lastQualityFrame=0;qualityIntervalSum=0;qualityIntervalFrames=0;FrameIntervalMilliseconds=0;}
        void UpdateHeadsetQuality()
        {
            if(!XRSettings.isDeviceActive)return;
            if(qualityPolicy==null){if(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset initialPipeline)qualityResolutionCeiling=Mathf.Min(.9f,initialPipeline.renderScale);qualityPolicy=new RenderBudgetPolicy(maxVisiblePoints);maxVisiblePoints=qualityPolicy.Points;targetPixelsPerPoint=Math.Max(targetPixelsPerPoint,3);}
            qualityIntervalSum+=Time.unscaledDeltaTime*1000;qualityIntervalFrames++;
            FrameTimingManager.CaptureFrameTimings();
            double now=Time.unscaledTimeAsDouble;if(now<nextQualitySample)return;nextQualitySample=now+.5;
            SubsystemManager.GetSubsystems(qualityDisplays);float gpu=0,refresh=0;
            foreach(var display in qualityDisplays)if(display.running){display.TryGetAppGPUTimeLastFrame(out gpu);display.TryGetDisplayRefreshRate(out refresh);if((int)SystemInfo.foveatedRenderingCaps!=0&&display.foveatedRenderingLevel<.33f)display.foveatedRenderingLevel=.33f;break;}
            double cpuMs=0,gpuMs=gpu*1000;
            if(FrameTimingManager.GetLatestTimings(1,qualityTimings)>0){var frame=qualityTimings[0];
                if(frame.frameStartTimestamp!=0&&frame.frameStartTimestamp!=lastQualityFrame){
                    lastQualityFrame=frame.frameStartTimestamp;
                    cpuMs=Math.Max(frame.cpuMainThreadFrameTime-frame.cpuMainThreadPresentWaitTime,frame.cpuRenderThreadFrameTime);
                    if(gpuMs<=0)gpuMs=frame.gpuFrameTime;
                }}
            CpuWorkMilliseconds=cpuMs;GpuWorkMilliseconds=gpuMs;DisplayRefreshHz=refresh;
            FrameIntervalMilliseconds=qualityIntervalFrames>0?qualityIntervalSum/qualityIntervalFrames:0;
            qualityPolicy.Observe(now,cpuMs,gpuMs,refresh,Application.isFocused&&motion.ContentReady&&motion.requested&&motion.Visibility==WorkspaceVisibility.Shown,FrameIntervalMilliseconds);
            qualityIntervalSum=0;qualityIntervalFrames=0;
            if(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)pipeline.renderScale=Mathf.Min(qualityResolutionCeiling,qualityPolicy.ResolutionScale);
            maxVisiblePoints=qualityPolicy.Points;
        }
        void LateUpdate() { UpdateHeadsetQuality();if(SpatialViews==null&&!PresentationTime.Capturing)RenderPass(); }
        public void RenderPass()
        {
            if(!motion.requested||!motion.ContentReady||!motion.Interactive||motion.manipulating)highlights.ClearHover();
            var view=RenderCamera;
            LastDrawPairs=0;
            if(view==null||Residency.Count==0||motion.Visibility==WorkspaceVisibility.Hidden)return;
            var presentation=transform.localToWorldMatrix*wireToUnity*Matrix4x4.Translate(-recordingCenter);
            var left=view.projectionMatrix*view.worldToCameraMatrix;var right=left;
            if(view.stereoEnabled){left=view.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left)*view.GetStereoViewMatrix(Camera.StereoscopicEye.Left);right=view.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right)*view.GetStereoViewMatrix(Camera.StereoscopicEye.Right);}
            var eyeInstances=view.stereoEnabled&&XRSettings.stereoRenderingMode==XRSettings.StereoRenderingMode.SinglePassInstanced?2:1;
            draws.Clear();var slotCount=0;var drawCount=0;
            foreach(var group in CurrentGroups()){
                group.Resource=group.Pose.PoseBlobId.HasValue?PoseResources.Get(group.Pose.PoseBlobId.Value):null;
                if(!Allows(group.Key.ViewId)||group.Pose.PoseBlobId.HasValue&&group.Resource==null)continue;
                if(!Bounds(group,out _,out _))continue;
                group.SlotBase=slotCount;group.TileCount=0;
                foreach(var id in group.Ids)if(Residency.TryPointSlot(id,out var slot)){
                    if(slotCount>=MaximumDrawPairs)throw new InvalidOperationException("Point tile presentation count exceeds negotiated GPU draw limit");
                    slotUpload[slotCount++]=slot;group.TileCount++;
                }
                var pairs=(long)group.TileCount*Math.Max(1,group.Resource?.Wire.Count??0);
                if(pairs>MaximumDrawPairs-drawCount)throw new InvalidOperationException("Point pose draw pairs exceed negotiated GPU draw limit");
                group.DrawBase=drawCount;group.DrawCount=(int)pairs;drawCount+=group.DrawCount;if(group.DrawCount>0)draws.Add(group);
            }
            if(drawCount==0)return;
            groupSlots.SetData(slotUpload,0,0,slotCount);LastDrawPairs=drawCount;
            lod.SetMatrix("_LeftVP",left);lod.SetMatrix("_RightVP",right);lod.SetVector("_Camera",view.transform.position);lod.SetFloat("_Pixels",view.pixelHeight);
            lod.SetFloat("_TargetPixels",targetPixelsPerPoint);lod.SetInt("_MaxVisible",Math.Max(0,maxVisiblePoints-ReservedDepthPoints));lod.SetInt("_EyeInstances",eyeInstances);
            lod.Dispatch(reset,1,1,1);
            foreach(var group in draws){BindLod(group,GroupScene(group),count);lod.Dispatch(count,(group.DrawCount+63)/64,1,1);}
            // Bind the explicit linear value as a vector: SetColor converts sRGB again.
            var highlightTime=Time.realtimeSinceStartupAsDouble;var rimColor=highlightColor.linear;
            foreach(var group in draws){
                BindLod(group,GroupScene(group),finalize);lod.Dispatch(finalize,(group.DrawCount+63)/64,1,1);
                var properties=group.Properties;var drawMaterial=Motion.Bind(properties,group.Source,group.Ids.Length==1?group.Ids[0]:0,material);BindCircleClip(properties);properties.SetMatrix("_Scene",GroupScene(group)*Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry)));properties.SetFloat("_Opacity",motion.Opacity);properties.SetFloat("_Highlight",highlights.Index(group.Key,highlightTime));properties.SetVector("_HighlightColor",(Vector4)rimColor);properties.SetInteger("_EyeInstances",eyeInstances);InstancePoseResources.Bind(properties,PoseResources,group.Resource);
                var parameters=new RenderParams(drawMaterial){matProps=properties,camera=view,layer=DrawLayer,worldBounds=new Bounds(motion.targetPosition,Vector3.one*10000),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};
                Graphics.RenderPrimitivesIndirect(parameters,MeshTopology.Triangles,args,group.DrawCount,group.DrawBase);
            }
            Residency.QueuePointDraws();
        }
        void AfterBuiltinCamera(Camera camera){if(camera==view){Residency?.CompletePointDraws();PoseResources?.CompleteReads();}}
        void AfterScriptableCamera(ScriptableRenderContext context,Camera camera){if(camera==view)RetireScriptablePointDraws(context);}
        void AfterScriptableFrame(ScriptableRenderContext context,List<Camera> cameras){RetireScriptablePointDraws(context);}
        void RetireScriptablePointDraws(ScriptableRenderContext context)
        {
            if(Residency==null||(!Residency.HasQueuedPointDraws&&!PoseResources.HasQueuedReads)||!SystemInfo.supportsGraphicsFence)return;
            var commands=CommandBufferPool.Get("RerunXR point arena read completion");
            try{
                var fence=commands.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation,SynchronisationStageFlags.AllGPUOperations);
                context.ExecuteCommandBuffer(commands);
                // URP invokes camera/context end after submitting its camera work.
                // ExecuteCommandBuffer only schedules this new fence: submit it before
                // publishing it or clearing queued protection. A failed Submit leaves
                // the queued reads protected for the next retirement attempt.
                context.Submit();
                Residency.CompletePointDraws(fence);PoseResources.CompleteReads(fence);
            }finally{CommandBufferPool.Release(commands);}
        }
        void BindLod(Group group,Matrix4x4 presentation,int kernel)
        {
            lod.SetMatrix("_Scene",presentation*Motion.Placement(group.Source,RoboticsMeshRenderer.Matrix(group.Pose.RootFromGeometry)));lod.SetInt("_Count",group.DrawCount);lod.SetInt("_TileCount",group.TileCount);lod.SetInt("_SlotBase",group.SlotBase);lod.SetInt("_BaseIndex",group.DrawBase);InstancePoseResources.Bind(lod,kernel,PoseResources,group.Resource);
        }
        void OnDestroy(){Motion.Dispose();Camera.onPostRender-=AfterBuiltinCamera;RenderPipelineManager.endCameraRendering-=AfterScriptableCamera;RenderPipelineManager.endContextRendering-=AfterScriptableFrame;Residency?.Dispose();PoseResources?.Dispose();args?.Dispose();wanted?.Dispose();total?.Dispose();groupSlots?.Dispose();Destroy(lod);Destroy(material);}
    }
}
