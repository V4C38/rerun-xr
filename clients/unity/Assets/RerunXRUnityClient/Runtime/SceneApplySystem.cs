using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using RerunXR.Client.Replay;

namespace RerunXR.Presentation
{
    /// <summary>Local two-phase resource apply. Upload the candidate while retaining the complete
    /// front epoch, then let the presenter change every visible representation in one owner update.</summary>
    public sealed class SceneApplySystem
    {
        readonly WorkspacePresenter owner;
        readonly PointRenderer points;
        readonly InstanceRenderer instances;
        readonly ImagePanelRenderer images;
        PreparedLocalFrame prepared;
        bool preparedReady;
        public bool IsStaging(PreparedLocalFrame candidate)=>ReferenceEquals(prepared,candidate);
        BlobCache preparedCache;
        Dictionary<string,List<ulong>> preparedTypes;
        public void Reset(RerunXRSession session){prepared=null;preparedReady=false;preparedCache=null;preparedTypes=null;session.ReleasePresentationResources("local-stage");}
        static readonly HashSet<string> supported = new HashSet<string> {
            "points", "lines", "skeleton", "mesh", "instances", "labels", "image", "image_overlay_panel",
            "depth", "depth_panel", "volume", "tensor_panel", "series", "text_document", "text_log", "bars", "table", "unsupported"
        };
        public SceneApplySystem(WorkspacePresenter owner)
        { this.owner=owner;points=owner.points;instances=owner.instances;images=owner.images; }

        public void RetainCpuInputs(RerunXRSession session)
        {
            session.RetainPresentationResources("local-cpu-inputs", points.Residency.CpuInputBlobIds
                .Concat(points.PoseResources.CpuInputBlobIds).Concat(instances.CpuInputBlobIds));
        }

        public bool Stage(RerunXRSession session, PreparedLocalFrame candidate, int uploadBytes)
        {
            if (uploadBytes < 0) throw new ArgumentOutOfRangeException(nameof(uploadBytes));
            if(ReferenceEquals(prepared,candidate)&&preparedReady)return true;
            if(prepared!=candidate){
                Reset(session);
                var unavailable=candidate.Scene.Representations.FirstOrDefault(e=>!supported.Contains(e.kind));
                if(unavailable!=null)throw new NotSupportedException("Local presentation provider is pending for "+unavailable.kind);
                var ids=session.Scene.Representations.Concat(candidate.Scene.Representations).SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().ToArray();
                var cache=new BlobCache(session.BlobBudgetBytes);cache.SetRequired(ids);
                var byType=new Dictionary<string,List<ulong>>();
                foreach(var id in ids){
                    var bytes=candidate.Blobs.Get(id)??session.Blobs.Get(id)??throw new InvalidOperationException("A coherent epoch lost a required resource");
                    cache.Add(id,bytes);string kind=BinaryHeader.Read(bytes).FourCC;
                    if(!byType.TryGetValue(kind,out var list))byType.Add(kind,list=new List<ulong>());list.Add(id);
                }
                // Loans account cached references even if a source command supersedes this candidate.
                session.RetainPresentationResources("local-stage",ids);prepared=candidate;preparedCache=cache;preparedTypes=byType;
            }
            IEnumerable<ulong> Of(string kind)=>preparedTypes.TryGetValue(kind,out var values)?values:Enumerable.Empty<ulong>();
            int Allow(int requested)=>Math.Min(uploadBytes,requested);
            void Charge(int used){uploadBytes=Math.Max(0,uploadBytes-used);}
            bool ready = true;
            ready &= points.PoseResources.Apply(Of("POSE"), preparedCache, Allow(256 * 1024));
            Charge(points.PoseResources.LastUploadedBytes);
            // Keep front point groups untouched; their slot lookups remain valid in the union.
            ready &= points.Residency.ApplyPoints(Of("PNTS"), Array.Empty<ulong>(), preparedCache, Allow(1024 * 1024));
            Charge(points.Residency.LastUploadBytes);
            ready &= instances.Apply(Of("INST"), preparedCache, Allow(256 * 1024));
            Charge(instances.LastUploadBytes);
            ready &= points.Residency.ApplyLines(Of("LINE"), preparedCache, Allow(256 * 1024));
            Charge(points.Residency.LastUploadBytes);
            ready &= points.Residency.ApplyMeshes(Of("MESH"), preparedCache, Allow(256 * 1024));
            Charge(points.Residency.LastUploadBytes);
            ready &= points.Residency.ApplyDepth(Of("DPTH"), preparedCache, Allow(256 * 1024));
            Charge(points.Residency.LastUploadBytes);
            var volumeIds=Of("VOLM").ToArray();
            if(volumeIds.Length>0)
            {
                var residency=owner.EnsureLocalVolumeResidency(session,candidate.Scene.VolumeGpuBytes);
                residency.Retain(volumeIds);
                foreach(var id in volumeIds)
                {
                    if(residency.Contains(id))continue;
                    var tile=new VolumeTile(preparedCache.Get(id));
                    foreach(var entity in candidate.Scene.Representations.Concat(session.Scene.Representations).Where(e=>e.kind=="volume"&&e.blob_ids.Contains(id)))VolumeParameters.Read(entity.Parameters).Validate(tile);
                    if(!residency.Admit(tile,out var reason))throw new InvalidOperationException(reason??"Local volume admission failed");
                }
                Charge(residency.Pump(Allow(4*1024*1024),owner.motion.manipulating?.5:1.5));
                ready&=volumeIds.All(id=>residency.Get(id)!=null);
            }
            var scalarIds=Of("IMG ").Where(id=>preparedCache.Get(id)[BinaryHeader.Size+4]==ScalarImageTile.Format).ToArray();
            if(scalarIds.Length>0)
            {
                var residency=owner.StageTensorResources;residency.Retain(scalarIds);
                foreach(var id in scalarIds)
                {
                    if(residency.Get(id)!=null)continue;
                    var tile=new ScalarImageTile(preparedCache.Get(id));
                    foreach(var entity in candidate.Scene.Representations.Concat(session.Scene.Representations).Where(e=>e.kind=="tensor_panel"&&e.blob_ids.Contains(id)))new TensorParameters(entity.Parameters).Validate(tile);
                    if(!residency.Admit(tile))throw new InvalidOperationException("Local tensor admission exceeds the bounded GPU cache");
                }
                Charge(residency.Pump(Allow(1024*1024),owner.motion.manipulating?.5:1.5));
                ready&=scalarIds.All(id=>residency.Get(id)!=null);
            }
            // Scalar IMG is a separate typed provider; sending it to RGBA decoding corrupts its values.
            ready &= images.Apply(Of("IMG ").Except(scalarIds), preparedCache, uploadBytes);
            RetainCpuInputs(session);
            preparedReady=ready;return ready;
        }
    }
}
