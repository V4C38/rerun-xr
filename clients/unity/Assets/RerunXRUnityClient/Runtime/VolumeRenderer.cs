#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Presentation snapshots borrow immutable completed textures from
    /// shared residency. A pending epoch is pinned before its bytes arrive so
    /// continuously advancing 4D scenes cannot starve upload completion.</summary>
    public sealed class VolumeRenderer : MonoBehaviour
    {
        public Material material=null!;
        Material? ownedMaterial,fastMaterial;VolumeTransferLookup? transferLookup;
        public PointRenderer points=null!;
        public MotionSystem motion=null!;
        public VolumeResidency Residency { get; private set; }=null!;
        public int RenderLayer;
        public Camera? RenderCamera;
        public bool Manipulating;
        public Func<PresentationKey,float>? VisibleHeightFractionProvider;
        public Func<PresentationKey,VolumeSliceClip[]>? SourceSliceClipsProvider;
        public bool AdaptiveQuality=true;
        public static readonly List<VolumeRenderer> Active=new();
        public readonly List<LowDraw> LowResolutionDraws=new();
        public sealed class LowDraw {public Mesh Mesh=null!;public Material Material=null!;public MaterialPropertyBlock Properties=null!;public Camera? Camera;public int Layer;public Matrix4x4 WorldFromVolume=Matrix4x4.identity;public WorkspaceCircleClipSnapshot Clip;}
        public float ResolutionScale {get;private set;}=1;
        void OnEnable(){if(!Active.Contains(this))Active.Add(this);}

        public int MaximumSteps=>adaptiveSteps;public float LastGpuSeconds {get;private set;}public float GpuBudgetSeconds {get;private set;}
        int lowDrawFrame=-1,qualityFrame=-1;
        readonly Dictionary<(PresentationKey,Camera),MaterialPropertyBlock> lowProperties=new();
        public const int MaximumQualitySteps=128,MinimumQualitySteps=32,InitialHeadsetSteps=64;
        public const float MinimumResolutionScale=.5f,InitialHeadsetResolutionScale=.5f,RecoverySeconds=1;
        bool headsetDefaultApplied;int adaptiveSteps=MaximumQualitySteps;float headroomSince;readonly List<UnityEngine.XR.XRDisplaySubsystem> timingDisplays=new();
        void UpdateQuality()
        {
            if(qualityFrame==Time.frameCount)return;qualityFrame=Time.frameCount;if(Visible.Count==0)return;
            if(!headsetDefaultApplied&&UnityEngine.XR.XRSettings.isDeviceActive){adaptiveSteps=InitialHeadsetSteps;ResolutionScale=InitialHeadsetResolutionScale;headsetDefaultApplied=true;}
            if(!AdaptiveQuality){adaptiveSteps=MaximumQualitySteps;ResolutionScale=1;return;}
            UnityEngine.SubsystemManager.GetSubsystems(timingDisplays);float gpu=0,rate=72;
            foreach(var display in timingDisplays)if(display.running){display.TryGetAppGPUTimeLastFrame(out gpu);if(!display.TryGetDisplayRefreshRate(out rate)||rate<=0)rate=72;break;}
            float budget=.8f/Mathf.Max(1,rate);LastGpuSeconds=gpu;GpuBudgetSeconds=budget;
            bool active=motion!=null&&motion.requested&&motion.ContentReady&&motion.Visibility==WorkspaceVisibility.Shown;
            // Missing GPU timing must permit recovery as well as degradation. Use the
            // same observed frame duration for both directions, with hysteresis.
            float frame=Mathf.Max(Time.unscaledDeltaTime,points!=null?(float)points.FrameIntervalMilliseconds*.001f:0);
            float observed=float.IsFinite(gpu)&&gpu>0?gpu:FrameTimingEstimate(frame,1/Mathf.Max(1,rate),budget);
            AdjustQuality(observed,budget,active,Manipulating||motion!=null&&motion.manipulating,Time.unscaledTime);
        }
        internal static float FrameTimingEstimate(float frame,float target,float budget)=>!float.IsFinite(frame)||frame<=0?float.NaN:frame>target*1.15f?budget*1.2f:frame<=target*1.05f?budget*.6f:budget*.9f;
        internal void AdjustQuality(float observed,float budget,bool active,bool manipulating,float now)
        {
            if(!active){headroomSince=now;return;}
            if(manipulating||float.IsFinite(observed)&&observed>budget){
                if(adaptiveSteps==MinimumQualitySteps&&!manipulating)ResolutionScale=Mathf.Max(MinimumResolutionScale,ResolutionScale-.125f);
                adaptiveSteps=Mathf.Max(MinimumQualitySteps,adaptiveSteps-8);headroomSince=now;
            }else if(float.IsFinite(observed)&&observed>0&&observed<budget*.8f&&now-headroomSince>=RecoverySeconds){
                if(ResolutionScale<1){float next=Mathf.Min(1,ResolutionScale+.125f);if(observed*next*next/(ResolutionScale*ResolutionScale)<budget)ResolutionScale=next;}
                else adaptiveSteps=Mathf.Min(MaximumQualitySteps,adaptiveSteps+16);
                headroomSince=now;
            }
        }
        public event Action<string>? Diagnostic;
        public IEnumerable<string> Diagnostics=>reported.Values.Distinct();
        public sealed class Volume
        {
            public SceneEntity Entity=null!;
            public VolumeParameters Parameters=null!;
            public ulong Blob;
        }
        readonly Dictionary<PresentationKey,Volume> requested=new(),pending=new();
        readonly HashSet<ulong> failed=new();
        readonly Dictionary<ulong,string> reported=new();
        readonly Dictionary<PresentationKey,MaterialPropertyBlock> properties=new();
        readonly Stack<MaterialPropertyBlock> propertyPool=new();
        public int DrawnVolumes {get;private set;}
        public readonly List<Volume> Visible=new();
        Mesh? cube;
        bool playing;
        public bool Playing
        {
            get=>playing;
            set { if(playing==value)return;playing=value;if(!value)CancelObsoletePlayback(); }
        }
        public long Revision { get; private set; }=-1;
        public bool Loading=>pending.Count>0;
        public long CompletedPresentations { get; private set; }
        public IEnumerable<ulong> RequiredBlobIds=>Visible.Select(v=>v.Blob).Concat(pending.Values.Select(v=>v.Blob)).Distinct();
        public void Initialize(VolumeResidency residency)
        {
            Residency=residency;cube=CreateCube();ownedMaterial=Instantiate(material);ownedMaterial.enableInstancing=true;material=ownedMaterial;
        }
        public void InvalidateScene()=>Revision=-1;
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            if(revision==Revision)return;Revision=revision;requested.Clear();
            foreach(var entity in entities.Where(e=>e.kind=="volume"&&e.blob_ids.Length==1))
                requested.Add(entity.Key,new Volume{Entity=entity,Blob=entity.blob_ids[0],Parameters=VolumeParameters.Read(entity.Parameters)});
            failed.IntersectWith(requested.Values.Select(v=>v.Blob).Concat(pending.Values.Select(v=>v.Blob)));
            var activeIds=new HashSet<ulong>(requested.Values.Select(v=>v.Blob).Concat(pending.Values.Select(v=>v.Blob)));
            foreach(var id in reported.Keys.Where(id=>!activeIds.Contains(id)).ToArray())reported.Remove(id);
            Visible.RemoveAll(v=>!requested.ContainsKey(v.Entity.Key));
            foreach(var key in pending.Keys.Where(key=>!requested.ContainsKey(key)).ToArray())pending.Remove(key);
            foreach(var pair in requested)
            {
                if(failed.Contains(pair.Value.Blob))continue;
                var shown=Visible.Find(v=>v.Entity.Key.Equals(pair.Key));
                if(shown!=null&&shown.Blob==pair.Value.Blob)
                {
                    // Held density still follows current latest-at transforms.
                    shown.Entity=pair.Value.Entity;shown.Parameters=pair.Value.Parameters;
                    pending.Remove(pair.Key);
                    continue;
                }
                if(!playing) { Visible.RemoveAll(v=>v.Entity.Key.Equals(pair.Key));pending[pair.Key]=pair.Value; }
                else if(!pending.TryGetValue(pair.Key,out var candidate)||candidate.Blob==pair.Value.Blob)pending[pair.Key]=pair.Value;
            }
            foreach(var key in properties.Keys.Where(k=>!requested.ContainsKey(k)).ToArray())ReleaseProperties(key);
            Residency.Retain(RequiredBlobIds);
        }
        void ReleaseProperties(PresentationKey key)
        {
            foreach(var low in lowProperties.Keys.Where(k=>k.Item1.Equals(key)).ToArray()){var obsolete=lowProperties[low];lowProperties.Remove(low);obsolete.Clear();if(propertyPool.Count<32)propertyPool.Push(obsolete);}
            if(!properties.TryGetValue(key,out var block))return;properties.Remove(key);block.Clear();if(propertyPool.Count<32)propertyPool.Push(block);
        }
        MaterialPropertyBlock Properties(PresentationKey key)
        {
            if(!properties.TryGetValue(key,out var block)){block=propertyPool.Count>0?propertyPool.Pop():new MaterialPropertyBlock();properties.Add(key,block);}return block;
        }
        public void CancelObsoletePlayback()
        {
            failed.Clear();pending.Clear();Visible.RemoveAll(v=>!requested.TryGetValue(v.Entity.Key,out var target)||target.Blob!=v.Blob);
            foreach(var pair in requested)if(!failed.Contains(pair.Value.Blob)&&!Visible.Any(v=>v.Entity.Key.Equals(pair.Key)))pending[pair.Key]=pair.Value;
            if(Residency!=null)Residency.Retain(RequiredBlobIds);
        }
        public void CancelUnavailable(ulong id)
        {
            if(Residency!=null&&Residency.Get(id)!=null)return;
            var keys=pending.Where(p=>p.Value.Blob==id).Select(p=>p.Key).ToArray();
            if(keys.Length==0)return;
            failed.Add(id);foreach(var key in keys)pending.Remove(key);
            var message=$"Volume blob {id} is unavailable; last completed presentation retained where available";reported[id]=message;Diagnostic?.Invoke(message);
            if(Residency!=null){if(!Visible.Any(v=>v.Blob==id))Residency.Cancel(id);Residency.Retain(RequiredBlobIds);}
        }
        /// <summary>Call after SetScene; budget is remaining aggregate bytes,
        /// never an independent per-volume allowance.</summary>
        public int Apply(Func<ulong,byte[]?> bytes,int maximumBytes,double milliseconds)
        {
            Residency.Retain(RequiredBlobIds);
            foreach(var volume in pending.Values)
            {
                if(Residency.Contains(volume.Blob))continue;
                var frame=bytes(volume.Blob);if(frame==null)continue;
                var tile=new VolumeTile(frame);volume.Parameters.Validate(tile);
                if(!Residency.Admit(tile,out var reason))
                { if(!reported.TryGetValue(volume.Blob,out var prior)||prior!=reason){reported[volume.Blob]=reason!;Diagnostic?.Invoke(reason!);} }
                else reported.Remove(volume.Blob);
            }
            var uploaded=Residency.Pump(maximumBytes,milliseconds);
            foreach(var pair in pending.ToArray())
            {
                var resource=Residency.Get(pair.Value.Blob);if(resource==null)continue;
                pair.Value.Parameters.Validate(resource.Tile);
                Visible.RemoveAll(v=>v.Entity.Key.Equals(pair.Key));Visible.Add(pair.Value);pending.Remove(pair.Key);CompletedPresentations++;
            }
            // Do not begin another epoch in this same call. Next scene/apply
            // chooses newest source once the prior pinned epoch has completed.
            foreach(var pair in requested)
                if(!failed.Contains(pair.Value.Blob)&&!pending.ContainsKey(pair.Key)&&!Visible.Any(v=>v.Entity.Key.Equals(pair.Key)&&v.Blob==pair.Value.Blob))pending[pair.Key]=pair.Value;
            Residency.Retain(RequiredBlobIds);return uploaded;
        }
        void LateUpdate(){if(points==null||points.SpatialViews==null){if(!PresentationTime.Capturing)RenderPass();}}
        public void RenderPass()
        {
            if(!isActiveAndEnabled){LowResolutionDraws.Clear();return;}
            DrawnVolumes=0;UpdateQuality();if(!AdaptiveVolumeFeature.Available)ResolutionScale=1;
            var camera=RenderCamera!=null?RenderCamera:points.RenderCamera;
            if(lowDrawFrame!=Time.frameCount){lowDrawFrame=Time.frameCount;LowResolutionDraws.Clear();}else LowResolutionDraws.RemoveAll(draw=>draw.Camera==camera);
            var canDraw=cube!=null&&motion.ContentReady&&motion.Visibility!=WorkspaceVisibility.Hidden&&Visible.Any(v=>points.Allows(v.Entity.view_id)&&Residency.Get(v.Blob)!=null);
            VolumeDepthRequirement.Set(this,camera,canDraw);
            if(!canDraw)return;
            foreach(var volume in Visible)
            {
                if(!points.Allows(volume.Entity.view_id))continue;var resource=Residency.Get(volume.Blob);if(resource==null)continue;
                var matrix=points.SceneMatrixFor(volume.Entity.view_id)*Matrix(volume.Parameters.world_from_volume);
                var drawMaterial=material;
                if(UnityEngine.XR.XRSettings.isDeviceActive&&resource.Tile.Colormap<10){
                    transferLookup??=new VolumeTransferLookup();
                    if(fastMaterial==null){fastMaterial=new Material(material){enableInstancing=true};fastMaterial.EnableKeyword("VOLUME_FAST_TRANSFER");}
                    drawMaterial=fastMaterial;
                }
                var properties=Properties(volume.Entity.Key);Bind(properties,resource,matrix,motion.Opacity,AdaptiveQuality&&(Manipulating||motion.manipulating));BindHeightClip(properties,matrix,VisibleHeightFractionProvider?.Invoke(volume.Entity.Key)??1);BindSourceSliceClips(properties,SourceSliceClipsProvider?.Invoke(volume.Entity.Key));points.BindCircleClip(properties,RenderCamera);
                properties.SetInteger("_MaximumSteps",adaptiveSteps);properties.SetFloat("_VolumeRenderResolution",ResolutionScale);if(AdaptiveVolumeFeature.Available){var key=(volume.Entity.Key,camera);if(!lowProperties.TryGetValue(key,out var low)){low=propertyPool.Count>0?propertyPool.Pop():new MaterialPropertyBlock();lowProperties.Add(key,low);}Bind(low,resource,matrix,motion.Opacity,false);BindHeightClip(low,matrix,VisibleHeightFractionProvider?.Invoke(volume.Entity.Key)??1);BindSourceSliceClips(low,SourceSliceClipsProvider?.Invoke(volume.Entity.Key));points.BindCircleClip(low,RenderCamera);low.SetInteger("_MaximumSteps",adaptiveSteps);low.SetFloat("_VolumeRenderResolution",ResolutionScale);LowResolutionDraws.Add(new LowDraw{Mesh=cube!,Material=drawMaterial,Properties=low,Camera=camera,Layer=RenderCamera!=null?RenderLayer:points.DrawLayer,WorldFromVolume=matrix,Clip=points.CaptureCircleClip(RenderCamera)});}
                if(transferLookup!=null){properties.SetTexture("_VolumeTransfer",transferLookup.Texture);if(lowProperties.TryGetValue((volume.Entity.Key,camera),out var transferLow))transferLow.SetTexture("_VolumeTransfer",transferLookup.Texture);}
                var bounds=new Bounds(matrix.MultiplyPoint3x4(Vector3.zero),Vector3.zero);
                for(var corner=1;corner<8;corner++)bounds.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(corner&1,(corner>>1)&1,(corner>>2)&1)));
                var render=new RenderParams(drawMaterial){camera=camera,layer=RenderCamera!=null?RenderLayer:points.DrawLayer,worldBounds=bounds,matProps=properties,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};
                if(!AdaptiveVolumeFeature.Available)Graphics.RenderMesh(render,cube,0,Matrix4x4.identity);DrawnVolumes++;
            }
        }
        public static void Bind(MaterialPropertyBlock properties,VolumeResidency.Resource resource,Matrix4x4 matrix,float opacity,bool manipulating)
        {
            properties.SetFloat("_VisibleHeightFraction",1);properties.SetVector("_VolumeHeightPlane",new Vector4(0,1,0,0));
            BindSourceSliceClips(properties,null);
            properties.SetFloat("_VolumeRenderResolution",1);var tile=resource.Tile;
            properties.SetMatrix("_WorldFromVolume",matrix);properties.SetMatrix("_VolumeFromWorld",matrix.inverse);
            properties.SetTexture("_Density",resource.Texture);properties.SetVector("_Dimensions",new Vector4(tile.Width,tile.Height,tile.Depth,0));
            properties.SetVector("_Range",tile.Format==VolumeTile.R16?new Vector4(0,1,0,0):new Vector4(tile.ValueRange[0],tile.ValueRange[1],0,0));
            properties.SetFloat("_Gamma",tile.Gamma);properties.SetFloat("_OpticalDensity",tile.OpticalDensity);properties.SetFloat("_Opacity",opacity);
            properties.SetInteger("_Colormap",tile.Colormap);properties.SetInteger("_MaximumSteps",manipulating?32:128);
        }
        public static void BindSourceSliceClips(MaterialPropertyBlock properties,VolumeSliceClip[]? clips)
        {
            int count=clips?.Length??0;if(count>3)throw new InvalidOperationException("At most three source-axis volume cuts are supported");
            for(int index=0;index<3;index++){
                var plane=index<count?clips![index]:default;
                if(index<count&&(!float.IsFinite(plane.X)||!float.IsFinite(plane.Y)||!float.IsFinite(plane.Z)||!float.IsFinite(plane.W)||plane.X*plane.X+plane.Y*plane.Y+plane.Z*plane.Z<=0))throw new InvalidOperationException("Volume source cut must be a finite nonzero half-space");
                properties.SetVector(index==0?"_VolumeSourceCut0":index==1?"_VolumeSourceCut1":"_VolumeSourceCut2",new Vector4(plane.X,plane.Y,plane.Z,plane.W));
            }
            properties.SetInteger("_VolumeSourceCutMask",(1<<count)-1);
        }
        public static Vector4 HeightPlane(Matrix4x4 matrix)
        {
            float extent=Mathf.Abs(matrix.m10)+Mathf.Abs(matrix.m11)+Mathf.Abs(matrix.m12);
            if(!(extent>0)||float.IsInfinity(extent))throw new InvalidOperationException("Volume height must be nonzero");
            float bottom=matrix.m13+Mathf.Min(0,matrix.m10)+Mathf.Min(0,matrix.m11)+Mathf.Min(0,matrix.m12);
            return new Vector4(matrix.m10/extent,matrix.m11/extent,matrix.m12/extent,(matrix.m13-bottom)/extent);
        }
        public static void BindHeightClip(MaterialPropertyBlock properties,Matrix4x4 matrix,float fraction)
        {
            properties.SetFloat("_VisibleHeightFraction",Mathf.Clamp01(fraction));
            properties.SetVector("_VolumeHeightPlane",HeightPlane(matrix));
        }
        public static Matrix4x4 Matrix(float[] values)
        {
            var result=new Matrix4x4();for(var c=0;c<4;c++)for(var r=0;r<4;r++)result[r,c]=values[c*4+r];return result;
        }
        static Mesh CreateCube()
        {
            var mesh=new Mesh{name="Volume unit proxy"};
            mesh.vertices=Enumerable.Range(0,8).Select(i=>new Vector3(i&1,(i>>1)&1,(i>>2)&1)).ToArray();
            mesh.triangles=new[]{0,2,1,1,2,3,4,5,6,5,7,6,0,1,4,1,5,4,2,6,3,3,6,7,0,4,2,2,4,6,1,3,5,3,7,5};mesh.RecalculateBounds();return mesh;
        }
        public void ResetScene()
        {
            LowResolutionDraws.Clear();headsetDefaultApplied=false;adaptiveSteps=128;ResolutionScale=1;qualityFrame=-1;requested.Clear();pending.Clear();failed.Clear();reported.Clear();Visible.Clear();Revision=-1;CompletedPresentations=0;DrawnVolumes=0;
            foreach(var key in properties.Keys.ToArray())ReleaseProperties(key);
            if(Residency!=null)Residency.Retain(Array.Empty<ulong>());
        }
        static void DestroyOwned(UnityEngine.Object resource){if(Application.isPlaying)Destroy(resource);else DestroyImmediate(resource);}
        void OnDisable(){LowResolutionDraws.Clear();Active.Remove(this);VolumeDepthRequirement.Release(this);}
        void OnDestroy(){VolumeDepthRequirement.Release(this);ResetScene();propertyPool.Clear();if(cube!=null)DestroyOwned(cube);if(ownedMaterial!=null)DestroyOwned(ownedMaterial);if(fastMaterial!=null)DestroyOwned(fastMaterial);transferLookup?.Dispose();}
    }
}
