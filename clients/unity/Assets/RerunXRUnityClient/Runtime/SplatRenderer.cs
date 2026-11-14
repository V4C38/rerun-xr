#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>True GPU radix sorting over ALL tiles and affine copies of each
    /// presentation. Only immutable source geometry is shared between views;
    /// view order and draw snapshots remain independent and bounded.</summary>
    public sealed class SplatRenderer:MonoBehaviour
    {
        public Material material=null!;public ComputeShader sorter=null!;public PointRenderer points=null!;public MotionSystem motion=null!;
        public int RenderLayer;public Camera? RenderCamera;
        public SplatResidency Residency{get;private set;}=null!;
        public sealed class Cloud
        {
            public SceneEntity Entity=null!;public SplatParameters Parameters=null!;public ulong[] Blobs=Array.Empty<ulong>();public string ResourceKey="",SortKey="";public ulong AffineEpoch;public Bounds FitBounds;
        }
        readonly Dictionary<PresentationKey,Cloud> requested=new(),pending=new();public readonly List<Cloud> Visible=new();
        readonly Dictionary<PresentationKey,MaterialPropertyBlock> properties=new();readonly Stack<MaterialPropertyBlock> pool=new();readonly HashSet<ulong> failed=new();readonly HashSet<string> activeSorts=new();
        readonly List<Cloud> drawWork=new();Matrix4x4 sortScene;Vector3 sortCamera;Comparison<Cloud> distanceComparison=null!;
        int keysKernel,histogramKernel,prefixKernel,scatterKernel;bool playing,initialized;
        public bool Playing{get=>playing;set{if(playing==value)return;playing=value;if(!value)CancelObsoletePlayback();}}
        public bool Loading=>pending.Count>0;public long Revision{get;private set;}=-1;public long CompletedPresentations{get;private set;}
        public int DrawnSplats{get;private set;}public int DrawnClouds{get;private set;}public long GpuSortPasses{get;private set;}
        // Completed GPU epochs need no encoded CPU pin; a staged epoch owns its bounded input arrays until upload completes.
        public IEnumerable<ulong> RequiredBlobIds=>pending.Values.Where(c=>Residency==null||!Residency.Contains(c.ResourceKey)).SelectMany(c=>c.Blobs).Distinct();
        public event Action<string>? Diagnostic;
        public void Initialize(SplatResidency residency)
        {
            if(initialized)throw new InvalidOperationException("Splat renderer already initialized");Material? ownMaterial=null;ComputeShader? ownSorter=null;
            try{ownMaterial=Instantiate(material);ownSorter=Instantiate(sorter);var keys=ownSorter.FindKernel("Keys");var histogram=ownSorter.FindKernel("Histogram");var prefix=ownSorter.FindKernel("Prefix");var scatter=ownSorter.FindKernel("Scatter");Residency=residency;material=ownMaterial;sorter=ownSorter;keysKernel=keys;histogramKernel=histogram;prefixKernel=prefix;scatterKernel=scatter;distanceComparison=CompareCloud;initialized=true;}
            catch{if(ownMaterial!=null){if(Application.isPlaying)Destroy(ownMaterial);else DestroyImmediate(ownMaterial);}if(ownSorter!=null){if(Application.isPlaying)Destroy(ownSorter);else DestroyImmediate(ownSorter);}throw;}
        }
        static ulong Epoch(float[][] poses){ulong hash=14695981039346656037UL;foreach(var pose in poses)foreach(var value in pose){hash^=unchecked((uint)BitConverter.SingleToInt32Bits(value));hash=unchecked(hash*1099511628211UL);}return hash==0?1:hash;}
        public void InvalidateScene()=>Revision=-1;
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            if(Revision==revision)return;Revision=revision;requested.Clear();long rendered=0;
            foreach(var entity in entities.Where(e=>e.kind=="splats")){var p=SplatParameters.Read(entity.Parameters);rendered+=p.rendered_splats;if(rendered>1000000)throw new InvalidOperationException("Aggregate rendered splat cap exceeded");if(entity.blob_ids.Length<1||entity.blob_ids.Length>SplatResidency.MaximumTileCount)throw new InvalidOperationException("Invalid splat tile directory");var key=SplatResidency.Key(entity.blob_ids);requested.Add(entity.Key,new Cloud{Entity=entity,Parameters=p,Blobs=entity.blob_ids,ResourceKey=key,SortKey=entity.Key+"|"+key+"|"+p.world_from_splats.Length,AffineEpoch=Epoch(p.world_from_splats),FitBounds=ReadBounds(entity)});}
            Visible.RemoveAll(c=>!requested.ContainsKey(c.Entity.Key));foreach(var key in pending.Keys.Where(k=>!requested.ContainsKey(k)).ToArray())pending.Remove(key);
            foreach(var pair in requested){var target=pair.Value;var shown=Visible.Find(c=>c.Entity.Key.Equals(pair.Key));if(shown!=null&&shown.ResourceKey==target.ResourceKey&&shown.AffineEpoch==target.AffineEpoch){shown.Entity=target.Entity;shown.Parameters=target.Parameters;pending.Remove(pair.Key);continue;}if(target.Blobs.Any(failed.Contains))continue;if(!playing){Visible.RemoveAll(c=>c.Entity.Key.Equals(pair.Key));Residency.CancelPendingAffines(target.SortKey);pending[pair.Key]=target;}else if(!pending.ContainsKey(pair.Key))pending[pair.Key]=target;}
            UpdateRetained();
        }
        void UpdateRetained()
        {
            if(Residency==null)return;
            failed.IntersectWith(requested.Values.Concat(pending.Values).Concat(Visible).SelectMany(c=>c.Blobs));
            Residency.Retain(Visible.Select(c=>c.ResourceKey).Concat(pending.Values.Select(c=>c.ResourceKey)));var live=new HashSet<string>(Visible.Select(c=>c.SortKey).Concat(pending.Values.Select(c=>c.SortKey)));foreach(var key in activeSorts.Where(k=>!live.Contains(k)).ToArray()){Residency.ReleaseSort(key);activeSorts.Remove(key);}foreach(var key in properties.Keys.Where(k=>!requested.ContainsKey(k)).ToArray()){var b=properties[key];properties.Remove(key);b.Clear();if(pool.Count<32)pool.Push(b);}
        }
        public void CancelObsoletePlayback(){failed.Clear();foreach(var c in pending.Values)Residency.CancelPendingAffines(c.SortKey);pending.Clear();Visible.RemoveAll(c=>!requested.TryGetValue(c.Entity.Key,out var r)||r.ResourceKey!=c.ResourceKey||r.AffineEpoch!=c.AffineEpoch);foreach(var pair in requested)if(!Visible.Any(c=>c.Entity.Key.Equals(pair.Key)))pending[pair.Key]=pair.Value;UpdateRetained();}
        public void CancelUnavailable(ulong id){var affected=pending.Where(p=>p.Value.Blobs.Contains(id)&&(Residency==null||!Residency.Contains(p.Value.ResourceKey))).Select(p=>p.Key).ToArray();if(affected.Length==0)return;failed.Add(id);foreach(var key in affected)pending.Remove(key);Diagnostic?.Invoke("Splat source epoch unavailable; last completed cloud retained");UpdateRetained();}
        public int Apply(Func<ulong,byte[]?> lookup,int maximumBytes,double milliseconds)
        {
            UpdateRetained();foreach(var cloud in pending.Values){var resource=Residency.Stage(cloud.Blobs,lookup);if(resource==null)continue;cloud.Parameters.Validate(resource.Tiles);var sort=Residency.AcquireSort(cloud.SortKey,cloud.Parameters.rendered_splats,cloud.Parameters.world_from_splats.Length);if(sort==null)continue;activeSorts.Add(cloud.SortKey);if(sort.AffineEpoch!=cloud.AffineEpoch&&sort.PendingAffines==null){var affines=cloud.Parameters.world_from_splats.Select(m=>{var matrix=VolumeRenderer.Matrix(m);return new SplatResidency.Affine{WorldFromObject=matrix,ObjectFromWorld=matrix.inverse};}).ToArray();Residency.StageAffines(cloud.SortKey,affines,cloud.AffineEpoch);}}
            var timer=System.Diagnostics.Stopwatch.StartNew();var bytes=Residency.Upload(maximumBytes,milliseconds);bytes+=Residency.UploadAffines(Math.Max(0,maximumBytes-bytes),Math.Max(0,milliseconds-timer.Elapsed.TotalMilliseconds));
            foreach(var pair in pending.ToArray()){var cloud=pair.Value;var resource=Residency.Get(cloud.ResourceKey);if(resource==null)continue;var sort=Residency.AcquireSort(cloud.SortKey,cloud.Parameters.rendered_splats,cloud.Parameters.world_from_splats.Length);if(sort==null||sort.AffineEpoch!=cloud.AffineEpoch)continue;Visible.RemoveAll(c=>c.Entity.Key.Equals(pair.Key));Visible.Add(cloud);pending.Remove(pair.Key);CompletedPresentations++;}
            foreach(var pair in requested)if(!pending.ContainsKey(pair.Key)&&!pair.Value.Blobs.Any(failed.Contains)&&!Visible.Any(c=>c.Entity.Key.Equals(pair.Key)&&c.ResourceKey==pair.Value.ResourceKey&&c.AffineEpoch==pair.Value.AffineEpoch))pending[pair.Key]=pair.Value;UpdateRetained();return bytes;
        }
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            DrawnSplats=DrawnClouds=0;if(Residency==null||!motion.ContentReady||motion.Visibility==WorkspaceVisibility.Hidden)return;var camera=RenderCamera!=null?RenderCamera:points.RenderCamera;if(camera==null)return;
            // Draw independent clouds in far-to-near object order, like the
            // pinned viewer. Per-cloud sort spans every tile and pose copy.
            drawWork.Clear();foreach(var cloud in Visible)if(points.Allows(cloud.Entity.view_id))drawWork.Add(cloud);var scene=drawWork.Count>0?points.SceneMatrixFor(drawWork[0].Entity.view_id):Matrix4x4.identity;sortScene=scene;sortCamera=camera.transform.position;drawWork.Sort(distanceComparison);
            foreach(var cloud in drawWork){var resource=Residency.Get(cloud.ResourceKey);if(resource==null)continue;var sort=Residency.AcquireSort(cloud.SortKey,cloud.Parameters.rendered_splats,cloud.Parameters.world_from_splats.Length);if(sort==null||sort.AffineEpoch!=cloud.AffineEpoch)continue;var sorted=Sort(sorter,keysKernel,histogramKernel,prefixKernel,scatterKernel,resource,sort,scene,camera.worldToCameraMatrix);GpuSortPasses+=32;
                if(!properties.TryGetValue(cloud.Entity.Key,out var block)){block=pool.Count>0?pool.Pop():new MaterialPropertyBlock();properties.Add(cloud.Entity.Key,block);}Bind(block,resource,sort,sorted,scene,motion.Opacity);points.BindCircleClip(block,RenderCamera);var bounds=DrawBounds(cloud,resource,scene);var distance=Vector3.Distance(bounds.center,camera.transform.position)+bounds.extents.magnitude;var pixelWorld=2f/(Mathf.Max(1,camera.pixelHeight)*Mathf.Max(.000001f,Mathf.Abs(camera.projectionMatrix.m11)))*(camera.orthographic?1:distance);bounds.Expand(pixelWorld*4);var render=new RenderParams(material){camera=camera,layer=RenderCamera!=null?RenderLayer:points.DrawLayer,worldBounds=bounds,matProps=block,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};Graphics.RenderPrimitives(render,MeshTopology.Triangles,checked(cloud.Parameters.rendered_splats*6));DrawnClouds++;DrawnSplats+=cloud.Parameters.rendered_splats;
            }
        }
        static float Distance(Cloud cloud,Matrix4x4 scene,Vector3 camera)=>Bounds(cloud,scene).SqrDistance(camera);
        int CompareCloud(Cloud a,Cloud b)=>Distance(b,sortScene,sortCamera).CompareTo(Distance(a,sortScene,sortCamera));
        static Bounds ReadBounds(SceneEntity entity){var lo=entity.Parameters["bounds_min"]?.ToObject<float[]>();var hi=entity.Parameters["bounds_max"]?.ToObject<float[]>();if(lo==null||hi==null)return new Bounds(Vector3.zero,Vector3.one*100000);return new Bounds(new Vector3((lo[0]+hi[0])*.5f,(lo[1]+hi[1])*.5f,(lo[2]+hi[2])*.5f),new Vector3(hi[0]-lo[0],hi[1]-lo[1],hi[2]-lo[2]));}
        static Bounds Bounds(Cloud c,Matrix4x4 scene){var lo=c.FitBounds.min;var hi=c.FitBounds.max;var result=new Bounds(scene.MultiplyPoint3x4(lo),Vector3.zero);for(var i=1;i<8;i++)result.Encapsulate(scene.MultiplyPoint3x4(new Vector3((i&1)!=0?hi.x:lo.x,(i&2)!=0?hi.y:lo.y,(i&4)!=0?hi.z:lo.z)));return result;}
        static Bounds DrawBounds(Cloud cloud,SplatResidency.Resource resource,Matrix4x4 scene){var first=true;var result=new Bounds();var lo=resource.SourceBounds.min;var hi=resource.SourceBounds.max;foreach(var pose in cloud.Parameters.world_from_splats){var matrix=scene*VolumeRenderer.Matrix(pose);for(var i=0;i<8;i++){var p=matrix.MultiplyPoint3x4(new Vector3((i&1)!=0?hi.x:lo.x,(i&2)!=0?hi.y:lo.y,(i&4)!=0?hi.z:lo.z));if(first){result=new Bounds(p,Vector3.zero);first=false;}else result.Encapsulate(p);}}return result;}
        public static GraphicsBuffer Sort(ComputeShader compute,int keys,int histogram,int prefix,int scatter,SplatResidency.Resource resource,SplatResidency.SortResource sort,Matrix4x4 scene,Matrix4x4 view)
        {
            compute.SetInt("_Count",sort.Count);compute.SetInt("_Groups",sort.Groups);compute.SetInt("_SplatSourceCount",resource.Count);compute.SetInt("_SplatTileCount",resource.Tiles.Length);compute.SetMatrix("_SceneFromSource",scene);compute.SetMatrix("_ViewFromWorld",view);compute.SetBuffer(keys,"_SplatRaw",resource.Raw);compute.SetBuffer(keys,"_SplatTiles",resource.Directory);compute.SetBuffer(keys,"_SplatAffines",sort.Affines);compute.SetBuffer(keys,"_Output",sort.A);compute.Dispatch(keys,sort.Groups,1,1);var input=sort.A;var output=sort.B;
            for(var bit=0;bit<32;bit++){compute.SetInt("_Bit",bit);compute.SetBuffer(histogram,"_Input",input);compute.SetBuffer(histogram,"_ZeroCounts",sort.Counts);compute.Dispatch(histogram,sort.Groups,1,1);compute.SetBuffer(prefix,"_ZeroCounts",sort.Counts);compute.SetBuffer(prefix,"_ZeroOffsets",sort.Offsets);compute.SetBuffer(prefix,"_TotalZeros",sort.Total);compute.Dispatch(prefix,1,1,1);compute.SetBuffer(scatter,"_Input",input);compute.SetBuffer(scatter,"_Output",output);compute.SetBuffer(scatter,"_ZeroOffsets",sort.Offsets);compute.SetBuffer(scatter,"_TotalZeros",sort.Total);compute.Dispatch(scatter,sort.Groups,1,1);var swap=input;input=output;output=swap;}return input;
        }
        public static void Bind(MaterialPropertyBlock block,SplatResidency.Resource resource,SplatResidency.SortResource sort,GraphicsBuffer sorted,Matrix4x4 scene,float opacity){block.SetBuffer("_SplatRaw",resource.Raw);block.SetBuffer("_SplatTiles",resource.Directory);block.SetBuffer("_SplatAffines",sort.Affines);block.SetBuffer("_SplatSorted",sorted);block.SetInteger("_SplatSourceCount",resource.Count);block.SetInteger("_SplatTileCount",resource.Tiles.Length);block.SetInteger("_SplatCount",sort.Count);block.SetMatrix("_SceneFromSource",scene);block.SetMatrix("_SourceFromScene",scene.inverse);block.SetFloat("_Opacity",opacity);}
        public bool TryPresented(PresentationKey key,out Cloud? cloud){cloud=Visible.Find(c=>c.Entity.Key.Equals(key));return cloud!=null;}
        public void ResetScene(){drawWork.Clear();requested.Clear();pending.Clear();Visible.Clear();failed.Clear();Revision=-1;CompletedPresentations=0;foreach(var key in activeSorts)Residency.ReleaseSort(key);activeSorts.Clear();if(Residency!=null)Residency.Retain(Array.Empty<string>());foreach(var p in properties.Values){p.Clear();if(pool.Count<32)pool.Push(p);}properties.Clear();}
        void OnDestroy(){if(Residency!=null)ResetScene();pool.Clear();if(initialized&&material!=null){if(Application.isPlaying)Destroy(material);else DestroyImmediate(material);}if(initialized&&sorter!=null){if(Application.isPlaying)Destroy(sorter);else DestroyImmediate(sorter);}}
    }
}
