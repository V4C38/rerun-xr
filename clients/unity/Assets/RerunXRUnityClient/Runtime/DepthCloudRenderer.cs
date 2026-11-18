using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    // Reserve a shared point budget before the point LOD pass runs.
    [DefaultExecutionOrder(-50)]
    public sealed class DepthCloudRenderer : MonoBehaviour
    {
        public Material material;
        public PointRenderer points;
        public MotionSystem motion;
        public int RenderLayer;
        public Camera RenderCamera;
        internal WorkspacePresenter InterpolationOwner { get; set; }
        public bool InterpolationEnabled { get; set; }
        Material interpolationMaterial;
        public sealed class Cloud
        {
            public PresentationKey Entity;
            public DepthSampleKey DrawKey;
            public SceneEntity GroupSource;
            public readonly uint[] Arguments=new uint[4];
            public SceneEntity Source;
            public ulong Blob;
            public DepthProjection Projection;
            public Texture ColorTexture;
            public ulong ColorBlob;
            public GpuResidency.DepthResource ValidatedResource;
            internal GpuResidency.DepthResource NextDepth;
            internal float InterpolationFraction;
            internal Bounds InterpolationBounds;
            public MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        public readonly List<Cloud> Visible = new List<Cloud>();
        public long Revision { get; private set; } = -1;
        public int DrawnPixels { get; private set; }
        sealed class Group{public SceneEntity Source;public Cloud[] Samples;}
        readonly Dictionary<PresentationKey,Group> requested=new Dictionary<PresentationKey,Group>(),pending=new Dictionary<PresentationKey,Group>();
        bool playing;
        public bool Playing{get=>playing;set{if(playing==value)return;playing=value;CancelObsoletePlayback();}}
        public IEnumerable<ulong> PendingDepthBlobIds=>pending.Values.SelectMany(group=>group.Samples).Select(cloud=>cloud.Blob).Distinct();
        public IEnumerable<ulong> RetainedDepthBlobIds=>Visible.Select(cloud=>cloud.Blob).Distinct();
        public IEnumerable<ulong> RetainedColorBlobIds=>Visible.Concat(pending.Values.SelectMany(group=>group.Samples)).Select(cloud=>cloud.ColorBlob).Where(id=>id!=0).Distinct();
        public long CompletedPresentationCount{get;private set;}
        public void CancelObsoletePlayback(){pending.Clear();Visible.Clear();colorOwner?.ReleaseBorrowed(this);colorOwner?.SetPriorityReferences(this,Array.Empty<ulong>());}
        public void CancelUnavailable(ulong id)
        {
            foreach(var key in pending.Where(entry=>entry.Value.Samples.Any(cloud=>cloud.Blob==id||cloud.ColorBlob==id)).Select(entry=>entry.Key).ToArray())pending.Remove(key);
        }
        Texture2D unbound;
        ImagePanelRenderer colorOwner;
        void Awake()
        {
            material = Instantiate(material); material.enableInstancing = true;
#if UNITY_EDITOR
            InterpolationEnabled = Environment.GetEnvironmentVariable("RERUN_XR_HAND_DEPTH_INTERPOLATION") == "1";
#endif
            unbound = new Texture2D(1, 1, TextureFormat.RGBA32, false, false) { name = "Unbound depth color", filterMode = FilterMode.Point };
            unbound.SetPixel(0, 0, Color.black); unbound.Apply(false, true);
        }
        public void ResetScene() { colorOwner?.ReleaseBorrowed(this);colorOwner?.SetPriorityReferences(this,Array.Empty<ulong>()); Revision = -1; Visible.Clear(); pending.Clear(); requested.Clear();CompletedPresentationCount=0; points.ReservedDepthPoints = 0; }
        public static Matrix4x4 Matrix(float[] affine)
        {
            var result = Matrix4x4.identity;
            for (var col = 0; col < 4; col++) for (var row = 0; row < 3; row++) result[row,col] = affine[col * 3 + row];
            return result;
        }
        static ulong ReadColorBlob(JToken value)
        {
            if(value==null||value.Type==JTokenType.Null)return 0;
            return StrictJson.Unsigned64(value);
        }
        public static Cloud Create(SceneEntity entity)
        {
            if(entity.blob_ids.Length!=1)throw new InvalidOperationException("Depth entity needs one DPTH blob");
            var p=DepthProjection.Read(entity.Parameters);var cloud=new Cloud{Source=entity,GroupSource=entity,Entity=entity.Key,DrawKey=new DepthSampleKey(entity.Key,0),Blob=entity.blob_ids[0],Projection=p,ColorBlob=ReadColorBlob(entity.Parameters["color_blob_id"])};
            cloud.Properties.SetMatrix("_CameraToRoot",Matrix(p.root_from_rdf));cloud.Properties.SetVector("_Intrinsics",new Vector4(p.intrinsics[0],p.intrinsics[1],p.intrinsics[2],p.intrinsics[3]));
            cloud.Properties.SetVector("_DepthRange",new Vector4(p.depth_range[0],p.depth_range[1],0,0));cloud.Properties.SetFloat("_Fill",p.point_fill_ratio*p.point_radius_scale);cloud.Properties.SetInteger("_Colormap",p.colormap);
            var origin=p.sample_origin!=null&&p.sample_origin.Length==2?p.sample_origin:new[]{0,0};var source=p.source_resolution!=null&&p.source_resolution.Length==2?p.source_resolution:new[]{0,0};
            cloud.Properties.SetVector("_Sample",new Vector4(origin[0],origin[1],Math.Max(1,p.sample_stride),0));cloud.Properties.SetVector("_SourceSize",new Vector4(source[0],source[1],0,0));return cloud;
        }
        static Group CreateGroup(SceneEntity entity)
        {
            var samples=DepthSamples.Read(entity);var clouds=new Cloud[samples.Count];
            for(var i=0;i<clouds.Length;i++){var cloud=Create(samples[i].Entity(entity));cloud.GroupSource=entity;cloud.DrawKey=new DepthSampleKey(entity.Key,i);clouds[i]=cloud;}
            return new Group{Source=entity,Samples=clouds};
        }
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            var next=new Dictionary<PresentationKey,Group>();var count=0;
            foreach(var entity in entities){var group=CreateGroup(entity);count=checked(count+group.Samples.Length);if(count>DepthSamples.Maximum)throw new InvalidOperationException("Visible depth exceeds4096sample draws");next.Add(entity.Key,group);}
            requested.Clear();foreach(var entry in next)requested.Add(entry.Key,entry.Value);
            foreach(var key in pending.Keys.Where(key=>!requested.ContainsKey(key)).ToArray())pending.Remove(key);
            Visible.RemoveAll(cloud=>!requested.ContainsKey(cloud.Entity));
            if(!Playing){pending.Clear();Visible.Clear();}
            foreach(var entry in requested)if(!pending.ContainsKey(entry.Key))pending[entry.Key]=entry.Value;
            colorOwner?.SetPriorityReferences(this,pending.Values.SelectMany(group=>group.Samples).Select(cloud=>cloud.ColorBlob).Where(id=>id!=0));
            points.Residency.KeepDepthSampleDraws(Visible.Select(cloud=>cloud.DrawKey));Revision=revision;
        }
        public void ApplyColor(IReadOnlyDictionary<PresentationKey,SceneEntity> entities,ImagePanelRenderer images)=>ApplyColor(entities.Values,images);
        public void ApplyColor(IEnumerable<SceneEntity> entities,ImagePanelRenderer images)
        {
            colorOwner?.ReleaseBorrowed(this);colorOwner=images;var sourceImages=entities.Where(entity=>entity.kind=="image").ToArray();
            foreach(var entry in pending.ToArray())
            {
                var ready=true;var failed=false;
                foreach(var candidate in entry.Value.Samples){
                    if(candidate.ColorBlob==0&&candidate.Source.Parameters["color_entity_idx"] is JToken link&&link.Type!=JTokenType.Null){var image=sourceImages.FirstOrDefault(entity=>entity.view_id==candidate.Entity.ViewId&&entity.entity_idx==link.Value<uint>());if(image!=null&&image.blob_ids.Length==1)candidate.ColorBlob=image.blob_ids[0];}
                    if(candidate.ColorBlob!=0&&images.Failure(candidate.ColorBlob)!=null){failed=true;break;}
                    var resource=points.Residency.Depth(candidate.Blob);var color=candidate.ColorBlob==0?null:images.Get(candidate.ColorBlob);
                    if(resource==null||(candidate.ColorBlob!=0&&color==null)){ready=false;continue;}
                    candidate.Projection.Validate(resource.Tile);candidate.ValidatedResource=resource;candidate.ColorTexture=color?.Texture;
                }
                if(failed){pending.Remove(entry.Key);continue;}if(!ready)continue;
                var previous=Visible.Where(cloud=>cloud.Entity.Equals(entry.Key)).ToArray();
                if(previous.Length!=entry.Value.Samples.Length||previous.Where((cloud,i)=>cloud.Blob!=entry.Value.Samples[i].Blob||cloud.ColorBlob!=entry.Value.Samples[i].ColorBlob).Any())CompletedPresentationCount++;
                // Publish the entire history group together: no missing intermediate samples,
                // stale paired RGB, or mixed calibration snapshots during incremental upload.
                Visible.RemoveAll(cloud=>cloud.Entity.Equals(entry.Key));Visible.AddRange(entry.Value.Samples);pending.Remove(entry.Key);
            }
            foreach(var entry in requested){if(pending.ContainsKey(entry.Key))continue;var shown=Visible.FirstOrDefault(cloud=>cloud.Entity.Equals(entry.Key));if(shown==null||shown.GroupSource!=entry.Value.Source)pending[entry.Key]=entry.Value;}
            foreach(var cloud in Visible)if(cloud.ColorBlob!=0)cloud.ColorTexture=images.Borrow(this,cloud.ColorBlob)?.Texture;
            images.SetPriorityReferences(this,pending.Values.SelectMany(group=>group.Samples).Select(cloud=>cloud.ColorBlob).Where(id=>id!=0));
            points.Residency.KeepDepthSampleDraws(Visible.Select(cloud=>cloud.DrawKey));
        }
        static float RadiusScale(Matrix4x4 matrix){var x=matrix.MultiplyVector(Vector3.right).magnitude;var y=matrix.MultiplyVector(Vector3.up).magnitude;var z=matrix.MultiplyVector(Vector3.forward).magnitude;return Mathf.Pow(x*y*z,.3333f);}
        static Bounds ProjectionBounds(DepthProjection projection)
        {
            var lo = new Vector3(projection.bounds_min[0], projection.bounds_min[1], projection.bounds_min[2]);
            var hi = new Vector3(projection.bounds_max[0], projection.bounds_max[1], projection.bounds_max[2]);
            return new Bounds((lo + hi) * .5f, hi - lo);
        }

        // Look only at the normal staging slot and at completed GPU resources.
        // Interpolation is never a dependency of candidate admission.
        void Interpolate(Cloud cloud, GpuResidency.DepthResource current, IReadOnlyList<SceneEntity> next,
            long nextCursor, decimal cursor)
        {
            if (cloud.NextDepth != null) cloud.Properties.SetBuffer("_NextDepth", current.Buffer);
            cloud.NextDepth = null;
            cloud.InterpolationFraction = 0;
            if (next == null || cloud.GroupSource.Parameters["depth_samples"] != null) return;
            var tile = current.Tile;
            if (tile.Format != 2 || tile.DataType != 8 || tile.Meter != 1000 || !tile.HasSourceIndices) return;
            var source = cloud.Source.Parameters;
            if (source["sample_time"]?.Type != JTokenType.Integer) return;
            long start = source["sample_time"].Value<long>();
            // Bundled Hand normally advances three source indices, with a shorter final interval.
            if ((decimal)nextCursor - start is <= 0 or > 3 || cursor <= start || cursor >= nextCursor) return;
            var target = next.FirstOrDefault(entity => entity.kind == "depth" && entity.Key.Equals(cloud.Entity));
            if (target == null || target.blob_ids.Length != 1 || target.blob_ids[0] == cloud.Blob) return;
            var parameters = target.Parameters;
            if (parameters["depth_samples"] != null || (long?)parameters["sample_time"] != nextCursor ||
                !JToken.DeepEquals(source["entity_path"], parameters["entity_path"]) ||
                !JToken.DeepEquals(source["intrinsics"], parameters["intrinsics"]) ||
                !JToken.DeepEquals(source["root_from_rdf"], parameters["root_from_rdf"]) ||
                !JToken.DeepEquals(source["source_resolution"], parameters["source_resolution"]) ||
                !JToken.DeepEquals(source["sample_origin"], parameters["sample_origin"]) ||
                !JToken.DeepEquals(source["sample_stride"], parameters["sample_stride"])) return;
            var resident = points.Residency.Depth(target.blob_ids[0]);
            if (resident == null || resident.PositiveCount == 0) return;
            var following = resident.Tile;
            if (following.Format != tile.Format || following.DataType != tile.DataType || following.Meter != tile.Meter ||
                following.Width != tile.Width || following.Height != tile.Height || following.IndicesOffset != tile.IndicesOffset) return;
            var bounds = ProjectionBounds(cloud.Projection);
            var targetBounds = ProjectionBounds(DepthProjection.Read(parameters));
            bounds.Encapsulate(targetBounds.min);
            bounds.Encapsulate(targetBounds.max);
            cloud.InterpolationBounds = bounds;
            cloud.NextDepth = resident;
            cloud.InterpolationFraction = (float)((cursor - start) / ((decimal)nextCursor - start));
            cloud.Properties.SetBuffer("_NextDepth", resident.Buffer);
            cloud.Properties.SetFloat("_DepthInterpolation", cloud.InterpolationFraction);
        }

        public IEnumerable<PickDraw> PickDraws(uint viewId)
        {
            foreach(var cloud in Visible){if(cloud.Entity.ViewId!=viewId||cloud.Arguments[0]==0)continue;var resource=points.Residency.Depth(cloud.Blob);if(resource==null)continue;
                var p=cloud.Projection;var maximumDepth=Mathf.Max(resource.MaximumPositiveDepth,cloud.NextDepth?.MaximumPositiveDepth??0);
                yield return new PickDraw{Entity=cloud.Source,BlobId=cloud.Blob,Kind=PickPrimitiveKind.Depth,Buffer=resource.Buffer,Texture=cloud.ColorTexture,TextureBlobId=cloud.ColorBlob,DepthResource=resource,NextDepthResource=cloud.NextDepth,DepthInterpolationFraction=cloud.InterpolationFraction,Depth=p,Count=resource.PositiveCount,SampleCount=(int)(cloud.Arguments[0]/6),RootFromGeometry=Matrix4x4.identity,Scene=points.SceneMatrixFor(viewId),LocalBounds=cloud.NextDepth!=null?cloud.InterpolationBounds:ProjectionBounds(p),MaxWorldRadius=Mathf.Abs(p.point_fill_ratio*p.point_radius_scale*maximumDepth/p.intrinsics[1])};
            }
        }
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            DrawnPixels = points.ReservedDepthPoints = 0;
            // Each pass owns only its presented view. Keep other rendered views
            // available for picking through their actual offscreen camera.
            foreach(var cloud in Visible)if(points.Allows(cloud.Entity.ViewId))cloud.Arguments[0]=0;
            if (!motion.ContentReady || motion.Visibility == WorkspaceVisibility.Hidden) return;
            var active = Visible.Where(c => points.Allows(c.Entity.ViewId) && points.Residency.Depth(c.Blob)?.PositiveCount > 0).ToArray();
            if (active.Length == 0) return;
            var total = active.Sum(c => points.Residency.Depth(c.Blob).PositiveCount);
            var depthLimit = points.Residency.Count > 0 ? points.maxVisiblePoints / 2 : points.maxVisiblePoints;
            var budget = Math.Min(total, Math.Max(0, depthLimit));
            if (budget < active.Length) throw new InvalidOperationException("Visible point budget cannot preserve depth entities");
            var quotas = active.Select(c => total == active.Length ? 1 : 1 + (int)((long)(points.Residency.Depth(c.Blob).PositiveCount - 1) * (budget - active.Length) / (total - active.Length))).ToArray();
            var spare = budget - quotas.Sum();
            for (var i = 0; spare > 0 && i < active.Length; i++) if (quotas[i] < points.Residency.Depth(active[i].Blob).PositiveCount) { quotas[i]++; spare--; }
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            var session = InterpolationOwner?.Session;
            var next = InterpolationEnabled && InterpolationOwner?.ActiveExampleId == "hocap" &&
                session?.ActiveTimeline?.name == "frame_index" ? session.LocalInterpolationCandidate : null;
            decimal cursor = next == null ? 0 : session.LocalPresentationCursor.GetValueOrDefault();
            for (var i = 0; i < active.Length; i++)
            {
                var cloud = active[i]; var resource = points.Residency.Depth(cloud.Blob); var quota = quotas[i];
                if(cloud.ValidatedResource!=resource){cloud.Projection.Validate(resource.Tile);cloud.ValidatedResource=resource;}
                cloud.Properties.SetMatrix("_Scene",points.SceneMatrixFor(cloud.Entity.ViewId));points.BindCircleClip(cloud.Properties,RenderCamera);
                DepthGpu.Bind(cloud.Properties,resource); cloud.Properties.SetInteger("_Samples", quota);
                Interpolate(cloud, resource, next?.Scene.Representations, next?.Cursor ?? 0, cursor);
                var drawMaterial = material;
                if (cloud.NextDepth != null)
                {
                    if (interpolationMaterial == null)
                    {
                        interpolationMaterial = Instantiate(material);
                        interpolationMaterial.EnableKeyword("RERUN_DEPTH_INTERPOLATION");
                    }
                    interpolationMaterial.SetFloat("_Opacity", motion.Opacity);
                    drawMaterial = interpolationMaterial;
                    points.Residency.QueueDepthDraw(cloud.NextDepth);
                }
                var registered = cloud.ColorTexture != null && cloud.Projection.sample_stride >= 1 && cloud.Projection.source_resolution != null && cloud.Projection.source_resolution.Length == 2 && cloud.Projection.source_resolution[0] > 0;
                cloud.Properties.SetFloat("_Registered", registered ? 1 : 0);
                cloud.Properties.SetTexture("_Color", registered ? cloud.ColorTexture : unbound);
                var args = points.Residency.DepthDraw(cloud.DrawKey);
                var eyeInstances = ((RenderCamera!=null?RenderCamera:points.RenderCamera)).stereoEnabled && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced ? 2u : 1u;
                cloud.Arguments[0]=(uint)quota*6;cloud.Arguments[1]=eyeInstances;args.SetData(cloud.Arguments);
                var parameters = new RenderParams(drawMaterial) { camera=(RenderCamera!=null?RenderCamera:points.RenderCamera),layer=RenderCamera!=null?RenderLayer:points.DrawLayer, matProps = cloud.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                points.Residency.QueueDepthDraw(resource);
                Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles, args);
                DrawnPixels += quota;
            }
            points.ReservedDepthPoints = DrawnPixels;
        }
        void OnDestroy() { colorOwner?.SetPriorityReferences(this,Array.Empty<ulong>());colorOwner?.ReleaseBorrowed(this);Destroy(material); if (interpolationMaterial != null) Destroy(interpolationMaterial); if (unbound != null) Destroy(unbound); }
    }
}
