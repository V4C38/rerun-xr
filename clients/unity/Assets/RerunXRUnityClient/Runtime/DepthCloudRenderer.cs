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
        public sealed class Cloud
        {
            public PresentationKey Entity;
            public SceneEntity Source;
            public ulong Blob;
            public DepthProjection Projection;
            public Texture ColorTexture;
            public ulong ColorBlob;
            public GpuResidency.DepthResource ValidatedResource;
            public MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        public readonly List<Cloud> Visible = new List<Cloud>();
        public long Revision { get; private set; } = -1;
        public int DrawnPixels { get; private set; }
        readonly Dictionary<PresentationKey,Cloud> requested=new Dictionary<PresentationKey,Cloud>(),pending=new Dictionary<PresentationKey,Cloud>();
        bool playing;
        public bool Playing{get=>playing;set{if(playing==value)return;playing=value;CancelObsoletePlayback();}}
        public IEnumerable<ulong> PendingDepthBlobIds=>pending.Values.Select(cloud=>cloud.Blob).Distinct();
        public IEnumerable<ulong> RetainedDepthBlobIds=>Visible.Select(cloud=>cloud.Blob).Distinct();
        public IEnumerable<ulong> RetainedColorBlobIds=>Visible.Concat(pending.Values).Select(cloud=>cloud.ColorBlob).Where(id=>id!=0).Distinct();
        public long CompletedPresentationCount{get;private set;}
        public void CancelObsoletePlayback(){pending.Clear();Visible.Clear();colorOwner?.ReleaseBorrowed(this);colorOwner?.SetPriorityReferences(this,Array.Empty<ulong>());}
        public void CancelUnavailable(ulong id)
        {
            foreach(var key in pending.Where(entry=>entry.Value.Blob==id||entry.Value.ColorBlob==id).Select(entry=>entry.Key).ToArray())pending.Remove(key);
        }
        Texture2D unbound;
        ImagePanelRenderer colorOwner;
        void Awake()
        {
            material = Instantiate(material); material.enableInstancing = true;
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
            var p=DepthProjection.Read(entity.Parameters);var cloud=new Cloud{Source=entity,Entity=entity.Key,Blob=entity.blob_ids[0],Projection=p,ColorBlob=ReadColorBlob(entity.Parameters["color_blob_id"])};
            cloud.Properties.SetMatrix("_CameraToRoot",Matrix(p.root_from_rdf));cloud.Properties.SetVector("_Intrinsics",new Vector4(p.intrinsics[0],p.intrinsics[1],p.intrinsics[2],p.intrinsics[3]));
            cloud.Properties.SetVector("_DepthRange",new Vector4(p.depth_range[0],p.depth_range[1],0,0));cloud.Properties.SetFloat("_Fill",p.point_fill_ratio*p.point_radius_scale);cloud.Properties.SetInteger("_Colormap",p.colormap);
            var origin=p.sample_origin!=null&&p.sample_origin.Length==2?p.sample_origin:new[]{0,0};var source=p.source_resolution!=null&&p.source_resolution.Length==2?p.source_resolution:new[]{0,0};
            cloud.Properties.SetVector("_Sample",new Vector4(origin[0],origin[1],Math.Max(1,p.sample_stride),0));cloud.Properties.SetVector("_SourceSize",new Vector4(source[0],source[1],0,0));return cloud;
        }
        public void SetScene(IEnumerable<SceneEntity> entities,long revision)
        {
            requested.Clear();foreach(var entity in entities)requested[entity.Key]=Create(entity);
            foreach(var key in pending.Keys.Where(key=>!requested.ContainsKey(key)).ToArray())pending.Remove(key);
            Visible.RemoveAll(cloud=>!requested.ContainsKey(cloud.Entity));
            if(!Playing){pending.Clear();Visible.Clear();}
            foreach(var entry in requested)if(!pending.ContainsKey(entry.Key))pending[entry.Key]=entry.Value;
            colorOwner?.SetPriorityReferences(this,pending.Values.Select(cloud=>cloud.ColorBlob).Where(id=>id!=0));
            points.Residency.KeepDepthDraws(requested.Keys);Revision=revision;
        }
        public void ApplyColor(IReadOnlyDictionary<PresentationKey,SceneEntity> entities,ImagePanelRenderer images)=>ApplyColor(entities.Values,images);
        public void ApplyColor(IEnumerable<SceneEntity> entities,ImagePanelRenderer images)
        {
            colorOwner?.ReleaseBorrowed(this);colorOwner=images;
            var sourceImages=entities.Where(entity=>entity.kind=="image").ToArray();
            foreach(var entry in pending.ToArray())
            {
                var candidate=entry.Value;
                // Legacy fixture metadata has no independent paired blob; resolve its current source.
                if(candidate.ColorBlob==0 && candidate.Source.Parameters["color_entity_idx"] is JToken link && link.Type!=JTokenType.Null)
                {
                    var image=sourceImages.FirstOrDefault(entity=>entity.view_id==candidate.Entity.ViewId&&entity.entity_idx==link.Value<uint>());
                    if(image!=null&&image.blob_ids.Length==1)candidate.ColorBlob=image.blob_ids[0];
                }
                if(candidate.ColorBlob!=0 && images.Failure(candidate.ColorBlob)!=null){pending.Remove(entry.Key);continue;}
                var resource=points.Residency.Depth(candidate.Blob);var color=candidate.ColorBlob==0?null:images.Get(candidate.ColorBlob);
                if(resource==null || (candidate.ColorBlob!=0&&color==null))continue;
                candidate.Projection.Validate(resource.Tile);candidate.ValidatedResource=resource;candidate.ColorTexture=color?.Texture;
                var previous=Visible.Find(cloud=>cloud.Entity.Equals(candidate.Entity));
                if(previous==null||previous.Blob!=candidate.Blob||previous.ColorBlob!=candidate.ColorBlob)CompletedPresentationCount++;
                Visible.RemoveAll(cloud=>cloud.Entity.Equals(candidate.Entity));Visible.Add(candidate);pending.Remove(entry.Key);
            }
            // Immediately stage the newest snapshot after a completed candidate. This guarantees
            // forward progress even when incoming snapshots outpace the texture uploader.
            foreach(var entry in requested)
            {
                if(pending.ContainsKey(entry.Key))continue;
                var shown=Visible.Find(cloud=>cloud.Entity.Equals(entry.Key));
                if(shown==null||shown.Source!=entry.Value.Source)pending[entry.Key]=entry.Value;
            }
            foreach(var cloud in Visible)if(cloud.ColorBlob!=0)cloud.ColorTexture=images.Borrow(this,cloud.ColorBlob)?.Texture;
            images.SetPriorityReferences(this,pending.Values.Select(cloud=>cloud.ColorBlob).Where(id=>id!=0));
        }
        void LateUpdate()
        {
            DrawnPixels = points.ReservedDepthPoints = 0;
            if (!motion.ContentReady || motion.Visibility == WorkspaceVisibility.Hidden) return;
            var active = Visible.Where(c => points.Residency.Depth(c.Blob) != null).ToArray();
            if (active.Length == 0) return;
            var total = active.Sum(c => points.Residency.Depth(c.Blob).Tile.Pixels);
            var depthLimit = points.Residency.Count > 0 ? points.maxVisiblePoints / 2 : points.maxVisiblePoints;
            var budget = Math.Min(total, Math.Max(0, depthLimit));
            if (budget < active.Length) throw new InvalidOperationException("Visible point budget cannot preserve depth entities");
            var quotas = active.Select(c => total == active.Length ? 1 : 1 + (int)((long)(points.Residency.Depth(c.Blob).Tile.Pixels - 1) * (budget - active.Length) / (total - active.Length))).ToArray();
            var spare = budget - quotas.Sum();
            for (var i = 0; spare > 0 && i < active.Length; i++) if (quotas[i] < points.Residency.Depth(active[i].Blob).Tile.Pixels) { quotas[i]++; spare--; }
            material.SetMatrix("_Scene", transform.localToWorldMatrix * points.wireToUnity * Matrix4x4.Translate(-points.recordingCenter));
            material.SetFloat("_Opacity", motion.Opacity);
            for (var i = 0; i < active.Length; i++)
            {
                var cloud = active[i]; var resource = points.Residency.Depth(cloud.Blob); var quota = quotas[i];
                if(cloud.ValidatedResource!=resource){cloud.Projection.Validate(resource.Tile);cloud.ValidatedResource=resource;}
                DepthGpu.Bind(cloud.Properties,resource); cloud.Properties.SetInteger("_Samples", quota);
                var registered = cloud.ColorTexture != null && cloud.Projection.sample_stride >= 1 && cloud.Projection.source_resolution != null && cloud.Projection.source_resolution.Length == 2 && cloud.Projection.source_resolution[0] > 0;
                cloud.Properties.SetFloat("_Registered", registered ? 1 : 0);
                cloud.Properties.SetTexture("_Color", registered ? cloud.ColorTexture : unbound);
                var args = points.Residency.DepthDraw(cloud.Entity);
                var eyeInstances = points.view.stereoEnabled && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced ? 2u : 1u;
                args.SetData(new uint[] { (uint)quota * 6, eyeInstances, 0, 0 });
                var parameters = new RenderParams(material) { layer=RenderLayer, matProps = cloud.Properties, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles, args);
                DrawnPixels += quota;
            }
            points.ReservedDepthPoints = DrawnPixels;
        }
        void OnDestroy() { colorOwner?.SetPriorityReferences(this,Array.Empty<ulong>());colorOwner?.ReleaseBorrowed(this);Destroy(material); if (unbound != null) Destroy(unbound); }
    }
}
