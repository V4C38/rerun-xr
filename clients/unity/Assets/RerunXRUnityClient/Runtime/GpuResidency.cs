using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>Fixed PNTS slots; copies wire payloads once, without decoding point records.</summary>
    public sealed class GpuResidency : IDisposable
    {
        public SplatResidency Splats{get;private set;}
        public SplatResidency ConfigureSplats(long budget){if(Splats==null)Splats=new SplatResidency();Splats.BudgetBytes=budget;return Splats;}
        public VolumeResidency Volumes {get;private set;}
        public VolumeResidency ConfigureVolumes(ComputeShader upload,long budget,bool allowLargeF16=false){if(Volumes==null)Volumes=new VolumeResidency(upload);Volumes.AllowLargeF16=allowLargeF16;Volumes.BudgetBytes=budget;return Volumes;}
        public const int MaxPoints = 16384, SlotBytes = 48 + MaxPoints * 16;
        public readonly GraphicsBuffer Arena, Slots;
        public readonly struct PointPickMetadata {
            public readonly int Count;public readonly float WorldRadius,ScreenRadius;
            // Bounded immutable source witnesses survive encoded-input retirement.
            public readonly int[] WitnessIndices;public readonly Vector3[] WitnessPositions;
            public PointPickMetadata(PointTile tile){Count=tile.Count;float world=0,screen=0;for(int i=0;i<tile.Count;i++){var radius=tile.RadiusAt(i);if(radius<0)screen=Mathf.Max(screen,-radius);else world=Mathf.Max(world,radius);}WorldRadius=world;ScreenRadius=screen;
                var indices=new List<int>();var positions=new List<Vector3>();
                for(int sample=0;sample<192;sample++){int index=sample<64?sample:(int)((long)(sample-64)*Math.Max(0,tile.Count-1)/127);if(index>=tile.Count||tile.Frame[tile.ColoursOffset+index*4+3]==0||indices.Contains(index))continue;indices.Add(index);positions.Add(new Vector3(tile.Coordinate(index,0),tile.Coordinate(index,1),tile.Coordinate(index,2)));}
                WitnessIndices=indices.ToArray();WitnessPositions=positions.ToArray();
            }}
        readonly Dictionary<ulong,PointPickMetadata> pointPick=new Dictionary<ulong,PointPickMetadata>();
        public bool TryPointPick(ulong id,out PointPickMetadata value)=>pointPick.TryGetValue(id,out value);
        readonly Dictionary<ulong, Bounds> pointBounds=new Dictionary<ulong,Bounds>();
        public IEnumerable<ulong> PointIds => pointPolicy.ResidentIds;
        public IEnumerable<ulong> CpuInputBlobIds => lines.Keys.Concat(meshes.Keys).Concat(depths.Keys);
        readonly List<ulong> activePoints=new List<ulong>();
        public IReadOnlyList<ulong> ActivePointIds=>activePoints;
        public bool TryPointSlot(ulong id,out uint slot){if(pointPolicy.TrySlot(id,out var value)){slot=(uint)value;return true;}slot=0;return false;}
        public bool TryPointBounds(ulong id,out Vector3 min,out Vector3 max){if(pointBounds.TryGetValue(id,out var bounds)){min=bounds.min;max=bounds.max;return true;}min=max=default;return false;}
        readonly PointSlotPolicy pointPolicy;
        readonly Dictionary<int,GraphicsFence> pointReads=new Dictionary<int,GraphicsFence>();
        readonly HashSet<int> protectedPointSlots=new HashSet<int>();
        readonly HashSet<int> queuedPointReads=new HashSet<int>();
        readonly List<int> completedPointReads=new List<int>();
        public int PointCapacity=>capacity;
        public int LivePointSlotCount=>pointPolicy.LiveSlots;
        public int PointResidentCount=>pointPolicy.ResidentCount;
        public int PointPendingGpuSlots{get{int count=pointReads.Count;foreach(var slot in queuedPointReads)if(!pointReads.ContainsKey(slot))count++;return count;}}
        public bool HasQueuedPointDraws=>queuedPointReads.Count!=0||queuedDepthReads.Count!=0;
        public long PointEvictions=>pointPolicy.Evictions;
        public int ConfiguredLivePointSlots{get;private set;}=32;
        public void ConfigureLivePointSlots(int slots){if(slots<1||slots>capacity)throw new ArgumentOutOfRangeException(nameof(slots));ConfiguredLivePointSlots=slots;}
        // RenderPrimitivesIndirect schedules camera work. Protect immediately,
        // then insert its fence only after that camera has actually rendered.
        public void QueuePointDraws(){if(!SystemInfo.supportsGraphicsFence)return;foreach(var id in activePoints)if(pointPolicy.TrySlot(id,out var slot))queuedPointReads.Add(slot);}
        public void CompletePointDraws(bool includeDepthDraws=true)
        {
            if((queuedPointReads.Count==0&&(!includeDepthDraws||queuedDepthReads.Count==0))||!SystemInfo.supportsGraphicsFence)return;
            var fence=Graphics.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation,SynchronisationStageFlags.AllGPUOperations);
            CompletePointDraws(fence,includeDepthDraws);
        }
        public void CompletePointDraws(GraphicsFence fence,bool includeDepthDraws=true)
        {
            foreach(var slot in queuedPointReads)pointReads[slot]=fence;queuedPointReads.Clear();
            // A pick compute fence precedes camera-scheduled depth draws. Only
            // camera/context completion may retire their queued protection.
            if(includeDepthDraws){foreach(var depth in queuedDepthReads){depth.ReadFence=fence;depth.HasReadFence=true;}queuedDepthReads.Clear();CollectRetiredDepths();}
        }
        void CollectPointReads()
        {
            protectedPointSlots.Clear();protectedPointSlots.UnionWith(queuedPointReads);completedPointReads.Clear();
            foreach(var entry in pointReads){if(entry.Value.passed)completedPointReads.Add(entry.Key);else protectedPointSlots.Add(entry.Key);}
            foreach(var slot in completedPointReads)pointReads.Remove(slot);
        }
        public sealed class LineResource
        {
            public GraphicsBuffer Buffer;
            public LineTile Tile;
            public int Uploaded;
            public MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        readonly Dictionary<ulong, LineResource> lines = new Dictionary<ulong, LineResource>();
        readonly LinkedList<ulong> lineLru = new LinkedList<ulong>();
        public sealed class MeshResource
        {
            public GraphicsBuffer Buffer;
            public MeshTile Tile;
            public int Uploaded;
            public MaterialPropertyBlock Properties = new MaterialPropertyBlock();
        }
        readonly Dictionary<ulong, MeshResource> meshes = new Dictionary<ulong, MeshResource>();
        readonly LinkedList<ulong> meshLru = new LinkedList<ulong>();
        long meshBytes;
        public long MeshResidentBytes => meshBytes;
        public int MeshResourceCount => meshes.Count;
        public sealed class DepthResource
        {
            public float MaximumPositiveDepth;
            public GraphicsBuffer Buffer,PositiveBuffer;
            public DepthTile Tile;
            // Immutable mirror of the exact tile-pixel IDs uploaded to PositiveBuffer.
            public readonly uint[] PositivePixels;
            public int PositiveCount=>PositivePixels.Length;
            public int Uploaded,PositiveUploaded;
            public long ResidentBytes=>Tile.Header.PayloadLength+Math.Max(1,PositiveCount)*4L;
            internal GraphicsFence ReadFence;internal bool HasReadFence;internal int PickPins;
            public DepthResource(DepthTile tile){Tile=tile;PositivePixels=tile.PositivePixelIndices();}
            internal void Dispose(){Buffer?.Dispose();PositiveBuffer?.Dispose();}
        }
        readonly Dictionary<ulong, DepthResource> depths = new Dictionary<ulong, DepthResource>();
        readonly LinkedList<ulong> depthLru = new LinkedList<ulong>();
        readonly Dictionary<DepthSampleKey, GraphicsBuffer> depthDraws = new Dictionary<DepthSampleKey, GraphicsBuffer>();
        readonly HashSet<DepthResource> queuedDepthReads=new HashSet<DepthResource>();
        readonly List<DepthResource> retiredDepths=new List<DepthResource>();
        public long DepthResidentBytes=>depthBytes;
        public long DepthPositiveMirrorBytes=>depths.Values.Sum(resource=>resource.PositiveCount*4L)+retiredDepths.Sum(resource=>resource.PositiveCount*4L);
        public void QueueDepthDraw(DepthResource resource){if(!SystemInfo.supportsGraphicsFence)throw new InvalidOperationException("Depth draws require GPU fences");queuedDepthReads.Add(resource);}
        public void PinDepth(DepthResource resource){checked{resource.PickPins++;}}
        public void UnpinDepth(DepthResource resource){if(resource.PickPins<=0)throw new InvalidOperationException("Unbalanced depth pin");resource.PickPins--;CollectRetiredDepths();}
        bool CanRelease(DepthResource resource)=>resource.PickPins==0&&!queuedDepthReads.Contains(resource)&&(!resource.HasReadFence||resource.ReadFence.passed);
        void CollectRetiredDepths(){for(int i=retiredDepths.Count-1;i>=0;i--)if(CanRelease(retiredDepths[i])){var resource=retiredDepths[i];depthBytes-=resource.ResidentBytes;resource.Dispose();retiredDepths.RemoveAt(i);}}
        long depthBytes;
        long lineBytes;
        readonly int capacity;
        public int Count { get; private set; }
        public GpuResidency(int maxBytes)
        {
            capacity = maxBytes / SlotBytes;
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            Arena = new GraphicsBuffer(GraphicsBuffer.Target.Raw, GraphicsBuffer.UsageFlags.LockBufferForWrite, capacity * SlotBytes / 4, 4);
            Slots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 4);
            pointPolicy=new PointSlotPolicy(capacity);ConfiguredLivePointSlots=Math.Min(32,capacity);
        }
        public int LastUploadBytes {get;private set;}
        public bool Apply(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)=>ApplyPoints(references,Array.Empty<ulong>(),cache,uploadBytes);
        public bool ApplyPoints(IEnumerable<ulong> references,IEnumerable<ulong> liveReferences,BlobCache cache,int uploadBytes)
        {
            LastUploadBytes=0;if(uploadBytes<0)throw new ArgumentOutOfRangeException(nameof(uploadBytes));
            var required=new HashSet<ulong>(references);var live=new HashSet<ulong>(liveReferences);
            if(live.Count!=0&&!SystemInfo.supportsGraphicsFence)throw new InvalidOperationException("Live point slot reuse requires GPU fences on this graphics device");
            // Begin atomically validates the complete visible partition. No slot
            // writes occur when an impossible visible accumulation is requested.
            pointPolicy.Begin(required,live,ConfiguredLivePointSlots);CollectPointReads();
            var slots=new List<uint>();activePoints.Clear();
            foreach(var id in required)
            {
                if(!pointPolicy.TrySlot(id,out var slot))
                {
                    var bytes=cache.Get(id);if(bytes==null)continue;
                    var tile=PointTile.ReadImmutable(bytes);
                    if(tile.Header.PayloadLength>SlotBytes)throw new InvalidOperationException("PNTS tile exceeds fixed GPU slot capacity");
                    if(uploadBytes<tile.Header.PayloadLength)continue;
                    if(!pointPolicy.TryReserve(id,protectedPointSlots,out var reservation))continue;
                    if(reservation.EvictedId.HasValue){pointBounds.Remove(reservation.EvictedId.Value);pointPick.Remove(reservation.EvictedId.Value);}
                    bool locked=false;
                    try{
                        var mapped=Arena.LockBufferForWrite<uint>(reservation.Slot*SlotBytes/4,tile.Header.PayloadLength/4);locked=true;
                        NativeArray<byte>.Copy(bytes,BinaryHeader.Size,mapped.Reinterpret<byte>(4),0,tile.Header.PayloadLength);
                        Arena.UnlockBufferAfterWrite<uint>(tile.Header.PayloadLength/4);locked=false;
                        var bounds=new Bounds();bounds.SetMinMax(new Vector3(tile.Min[0],tile.Min[1],tile.Min[2]),new Vector3(tile.Max[0],tile.Max[1],tile.Max[2]));
                        pointBounds[id]=bounds;pointPick[id]=new PointPickMetadata(tile);pointPolicy.Complete(reservation);slot=reservation.Slot;uploadBytes-=tile.Header.PayloadLength;LastUploadBytes+=tile.Header.PayloadLength;
                    }catch{
                        if(locked)Arena.UnlockBufferAfterWrite<uint>(0);
                        pointPolicy.Abort(reservation);throw;
                    }
                }
                slots.Add((uint)slot);activePoints.Add(id);
            }
            if(slots.Count!=0)Slots.SetData(slots.ToArray());Count=slots.Count;
            return Count==required.Count;
        }
        public LineResource Line(ulong id) => lines.TryGetValue(id, out var value) && value.Uploaded == value.Tile.Header.PayloadLength ? value : null;
        public bool ApplyLines(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            LastUploadBytes=0;
            const long limit = 32 * 1024 * 1024;
            var required = new HashSet<ulong>(references);
            foreach (var id in required)
            {
                if (!lines.ContainsKey(id))
                {
                    var bytes = cache.Get(id); if (bytes == null) continue;
                    var tile = new LineTile(bytes); var size = tile.Header.PayloadLength;
                    if (size > limit) throw new InvalidOperationException("LINE blob exceeds GPU geometry budget");
                    while (lineBytes + size > limit)
                    {
                        var victim = lineLru.First;
                        while (victim != null && required.Contains(victim.Value)) victim = victim.Next;
                        if (victim == null) throw new InvalidOperationException("Visible lines exceed GPU budget");
                        var entry = lines[victim.Value]; lineBytes -= entry.Tile.Header.PayloadLength; entry.Buffer.Dispose(); lines.Remove(victim.Value); lineLru.Remove(victim);
                    }
                    var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw, GraphicsBuffer.UsageFlags.LockBufferForWrite, size / 4, 4);
                    var resource = new LineResource { Buffer = buffer, Tile = tile }; resource.Properties.SetBuffer("_Lines", buffer);
                    lines.Add(id, resource); lineBytes += size;
                }
                var pending = lines[id];
                var copy = Math.Min(pending.Tile.Header.PayloadLength - pending.Uploaded, uploadBytes / 4 * 4);
                if (copy > 0)
                {
                    var mapped = pending.Buffer.LockBufferForWrite<uint>(pending.Uploaded / 4, copy / 4);
                    NativeArray<byte>.Copy(pending.Tile.Frame, BinaryHeader.Size + pending.Uploaded, mapped.Reinterpret<byte>(4), 0, copy);
                    pending.Buffer.UnlockBufferAfterWrite<uint>(copy / 4); pending.Uploaded += copy; uploadBytes -= copy;LastUploadBytes+=copy;
                }
                lineLru.Remove(id); lineLru.AddLast(id);
            }
            return required.All(id => Line(id) != null);
        }
        public MeshResource Mesh(ulong id) => meshes.TryGetValue(id, out var value) && value.Uploaded == value.Tile.Header.PayloadLength ? value : null;
        public bool ApplyMeshes(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            LastUploadBytes=0;
            const long limit = 64 * 1024 * 1024;
            var required = new HashSet<ulong>(references);
            foreach (var id in required)
            {
                if (!meshes.ContainsKey(id))
                {
                    var bytes = cache.Get(id); if (bytes == null) continue;
                    var tile = MeshTile.ReadImmutable(bytes); var size = tile.Header.PayloadLength;
                    if (size > limit) throw new InvalidOperationException("MESH blob exceeds GPU geometry budget");
                    while (meshBytes + size > limit)
                    {
                        var victim = meshLru.First;
                        while (victim != null && required.Contains(victim.Value)) victim = victim.Next;
                        if (victim == null) throw new InvalidOperationException("Visible meshes exceed GPU budget; lower max_triangles");
                        var entry = meshes[victim.Value]; meshBytes -= entry.Tile.Header.PayloadLength; entry.Buffer.Dispose(); meshes.Remove(victim.Value); meshLru.Remove(victim);
                    }
                    var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.Index, GraphicsBuffer.UsageFlags.LockBufferForWrite, size / 4, 4);
                    var resource = new MeshResource { Buffer = buffer, Tile = tile }; resource.Properties.SetBuffer("_Mesh", buffer);
                    meshes.Add(id, resource); meshBytes += size;
                }
                var pending = meshes[id];
                var copy = Math.Min(pending.Tile.Header.PayloadLength - pending.Uploaded, uploadBytes / 4 * 4);
                if (copy > 0)
                {
                    var mapped = pending.Buffer.LockBufferForWrite<uint>(pending.Uploaded / 4, copy / 4);
                    NativeArray<byte>.Copy(pending.Tile.Frame, BinaryHeader.Size + pending.Uploaded, mapped.Reinterpret<byte>(4), 0, copy);
                    pending.Buffer.UnlockBufferAfterWrite<uint>(copy / 4); pending.Uploaded += copy; uploadBytes -= copy;LastUploadBytes+=copy;
                }
                meshLru.Remove(id); meshLru.AddLast(id);
            }
            return required.All(id => Mesh(id) != null);
        }
        public DepthResource Depth(ulong id) => depths.TryGetValue(id, out var value) && value.Uploaded == value.Tile.Header.PayloadLength && value.PositiveUploaded==value.PositiveCount ? value : null;
        public bool ApplyDepth(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            LastUploadBytes=0;
            CollectRetiredDepths();
            const long limit = 16 * 1024 * 1024;
            var required = new HashSet<ulong>(references);
            foreach (var id in required)
            {
                if (!depths.ContainsKey(id))
                {
                    var bytes = cache.Get(id); if (bytes == null) continue;
                    var tile = new DepthTile(bytes);var resource=new DepthResource(tile);var size=resource.ResidentBytes;
                    while (depthBytes + size > limit)
                    {
                        var victim = depthLru.First;
                        while (victim != null && (required.Contains(victim.Value)||!CanRelease(depths[victim.Value]))) victim = victim.Next;
                        if (victim == null) throw new InvalidOperationException("Visible or GPU-pinned depth exceeds GPU budget");
                        var entry = depths[victim.Value]; depthBytes -= entry.ResidentBytes; entry.Dispose(); depths.Remove(victim.Value); depthLru.Remove(victim);
                    }
                    float maximum=0;for(int pixel=0;pixel<tile.Pixels;pixel++){float z=(float)tile.Scalar(pixel)/(float)tile.Meter;if(z>0&&!float.IsInfinity(z))maximum=Mathf.Max(maximum,z);}
                    resource.MaximumPositiveDepth=maximum*1.00001f;
                    try{
                        resource.Buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,GraphicsBuffer.UsageFlags.LockBufferForWrite,tile.Header.PayloadLength/4,4);
                        resource.PositiveBuffer=new GraphicsBuffer(GraphicsBuffer.Target.Structured,Math.Max(1,resource.PositiveCount),4);
                    }catch{resource.Dispose();throw;}
                    depths.Add(id,resource);depthBytes+=size;
                }
                var pending = depths[id]; var copy = Math.Min(pending.Tile.Header.PayloadLength - pending.Uploaded, uploadBytes / 4 * 4);
                if (copy > 0)
                {
                    var mapped = pending.Buffer.LockBufferForWrite<uint>(pending.Uploaded / 4, copy / 4);
                    NativeArray<byte>.Copy(pending.Tile.Frame, BinaryHeader.Size + pending.Uploaded, mapped.Reinterpret<byte>(4), 0, copy);
                    pending.Buffer.UnlockBufferAfterWrite<uint>(copy / 4); pending.Uploaded += copy; uploadBytes -= copy;LastUploadBytes+=copy;
                }
                // Publish only after both immutable buffers are complete; index uploads
                // consume the same frame budget as the original scalar bytes.
                var indices=Math.Min(pending.PositiveCount-pending.PositiveUploaded,uploadBytes/4);
                if(indices>0){pending.PositiveBuffer.SetData(pending.PositivePixels,pending.PositiveUploaded,pending.PositiveUploaded,indices);pending.PositiveUploaded+=indices;uploadBytes-=indices*4;LastUploadBytes+=indices*4;}
                depthLru.Remove(id); depthLru.AddLast(id);
            }
            return required.All(id => Depth(id) != null);
        }
        public GraphicsBuffer DepthDraw(PresentationKey entity)=>DepthDraw(new DepthSampleKey(entity,0));
        public GraphicsBuffer DepthDraw(DepthSampleKey entity)
        {
            if (!depthDraws.TryGetValue(entity, out var buffer))
            {
                if(depthDraws.Count>=DepthSamples.Maximum)throw new InvalidOperationException("Depth draw admission exceeds4096samples");
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 1, GraphicsBuffer.IndirectDrawArgs.size);
                depthDraws.Add(entity, buffer);
            }
            return buffer;
        }
        public void KeepDepthDraws(IEnumerable<PresentationKey> entities)
        {
            var keep = new HashSet<PresentationKey>(entities);
            foreach (var key in depthDraws.Keys.Where(k => !keep.Contains(k.Entity)).ToArray()) { depthDraws[key].Dispose(); depthDraws.Remove(key); }
        }
        public int DepthDrawCount=>depthDraws.Count;
        public void KeepDepthSampleDraws(IEnumerable<DepthSampleKey> samples){var keep=new HashSet<DepthSampleKey>(samples);foreach(var key in depthDraws.Keys.Where(key=>!keep.Contains(key)).ToArray()){depthDraws[key].Dispose();depthDraws.Remove(key);}}
        public void ResetSource()
        {
            pointPolicy.Clear(); pointBounds.Clear(); pointPick.Clear(); activePoints.Clear(); Count=0;
            // Keep outstanding point read fences; new slots cannot overwrite a previous GPU draw.
            foreach(var line in lines.Values)line.Buffer.Dispose();lines.Clear();lineLru.Clear();lineBytes=0;
            foreach(var mesh in meshes.Values)mesh.Buffer.Dispose();meshes.Clear();meshLru.Clear();meshBytes=0;
            foreach(var depth in depths.Values)retiredDepths.Add(depth);depths.Clear();depthLru.Clear();CollectRetiredDepths();
            foreach(var draw in depthDraws.Values)draw.Dispose();depthDraws.Clear();
        }
        public void Dispose() { ResetSource();Splats?.Dispose(); Volumes?.Dispose(); Arena.Dispose(); Slots.Dispose(); }
    }
}
