using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>One bounded raw arena; immutable POSE bytes shared across all views/draws.</summary>
    public sealed class InstancePoseResources : IDisposable
    {
        public sealed class Resource
        {
            internal ulong Id;
            public PoseWire Wire {get;internal set;}
            public int Offset {get;internal set;}
            public int Uploaded {get;internal set;}
            public bool Complete => Uploaded==Wire.Header.PayloadLength;
        }
        struct Range {public int Offset,Bytes;public Range(int offset,int bytes){Offset=offset;Bytes=bytes;}}
        public GraphicsBuffer Arena {get;}
        public int Capacity {get;}
        public long ResidentBytes {get;private set;}
        public int ResourceCount => entries.Count;
        public int LastUploadedBytes {get;private set;}
        public int ActivePoseCount {get;private set;}
        readonly Dictionary<ulong,Resource> entries=new Dictionary<ulong,Resource>();
        public IEnumerable<ulong> CpuInputBlobIds => entries.Keys;
        readonly LinkedList<ulong> lru=new LinkedList<ulong>();
        readonly List<Range> free=new List<Range>();
        readonly double[] affine=new double[12];
        readonly Dictionary<ulong,GraphicsFence> reads=new Dictionary<ulong,GraphicsFence>();
        readonly HashSet<ulong> queued=new HashSet<ulong>(),retired=new HashSet<ulong>();
        public bool HasQueuedReads=>queued.Count!=0;
        bool Protected(ulong id)=>queued.Contains(id)||reads.ContainsKey(id);
        void CollectReads(){foreach(var id in reads.Where(pair=>pair.Value.passed).Select(pair=>pair.Key).ToArray())reads.Remove(id);foreach(var id in retired.Where(id=>!Protected(id)).ToArray())Remove(id);}
        public void QueueRead(Resource resource){if(resource==null)return;if(!SystemInfo.supportsGraphicsFence)throw new InvalidOperationException("Shared pose arena reuse requires GPU fences");queued.Add(resource.Id);}
        public void CompleteReads(){if(queued.Count==0)return;CompleteReads(Graphics.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation,SynchronisationStageFlags.AllGPUOperations));}
        public void CompleteReads(GraphicsFence fence){foreach(var id in queued)reads[id]=fence;queued.Clear();}
        bool disposed;
        public InstancePoseResources(int capacity=2*1024*1024)
        {
            if(capacity<4||capacity>2*1024*1024||(capacity&3)!=0)throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity=capacity;Arena=new GraphicsBuffer(GraphicsBuffer.Target.Raw,GraphicsBuffer.UsageFlags.LockBufferForWrite,capacity/4,4);free.Add(new Range(0,capacity));
        }
        public Resource Get(ulong id)=>entries.TryGetValue(id,out var value)&&value.Complete&&!retired.Contains(id)?value:null;
        public bool Apply(IEnumerable<ulong> ids,BlobCache cache,int uploadBytes)
        {
            if(disposed)throw new ObjectDisposedException(nameof(InstancePoseResources));
            CollectReads();LastUploadedBytes=0;var required=new HashSet<ulong>(ids);
            var available=new Dictionary<ulong,Resource>();long bytes=0;var poses=0;
            // Validate the complete candidate set before evicting or moving existing GPU records.
            foreach(var id in required.OrderBy(value=>value)){
                if(!entries.TryGetValue(id,out var resource)){
                    var frame=cache.Get(id);if(frame==null)continue;
                    var wire=new PoseWire(frame);if(wire.Header.BlobId!=id)throw new InvalidOperationException("POSE cache identity mismatch");
                    resource=new Resource{Id=id,Wire=wire,Offset=-1};
                }
                available.Add(id,resource);bytes+=resource.Wire.Header.PayloadLength;poses+=Math.Max(1,resource.Wire.Count);
            }
            if(bytes>Capacity||poses>PoseWire.MaximumCount)throw new InvalidOperationException("Active poses exceed negotiated residency");
            foreach(var id in required)retired.Remove(id);
            ActivePoseCount=poses;
            foreach(var id in entries.Keys.Where(id=>!required.Contains(id)&&!entries[id].Complete&&!Protected(id)).ToArray())Remove(id);
            foreach(var pair in available){
                var id=pair.Key;var resource=pair.Value;
                if(!entries.ContainsKey(id)){
                    while(ResidentBytes+resource.Wire.Header.PayloadLength>Capacity){var victim=lru.First;while(victim!=null&&(required.Contains(victim.Value)||Protected(victim.Value)))victim=victim.Next;if(victim==null)return false;Remove(victim.Value);}
                    var offset=Allocate(resource.Wire.Header.PayloadLength);
                    if(offset<0){
                        foreach(var unused in entries.Keys.Where(key=>!required.Contains(key)&&!Protected(key)).ToArray())Remove(unused);
                        if(queued.Count!=0||reads.Count!=0)return false;Compact();offset=Allocate(resource.Wire.Header.PayloadLength);
                    }
                    if(offset<0)throw new InvalidOperationException("Unable to pack bounded pose resources");
                    resource.Offset=offset;entries.Add(id,resource);lru.AddLast(id);ResidentBytes+=resource.Wire.Header.PayloadLength;
                }
                lru.Remove(id);lru.AddLast(id);
            }
            foreach(var id in required.OrderBy(value=>value)){
                if(!entries.TryGetValue(id,out var resource))continue;
                var count=Math.Min(resource.Wire.Header.PayloadLength-resource.Uploaded,Math.Max(0,uploadBytes)&~3);
                if(count==0)continue;
                var mapped=Arena.LockBufferForWrite<uint>((resource.Offset+resource.Uploaded)/4,count/4);
                NativeArray<byte>.Copy(resource.Wire.Frame,BinaryHeader.Size+resource.Uploaded,mapped.Reinterpret<byte>(4),0,count);
                Arena.UnlockBufferAfterWrite<uint>(count/4);resource.Uploaded+=count;uploadBytes-=count;LastUploadedBytes+=count;
            }
            return required.All(id=>Get(id)!=null);
        }
        int Allocate(int bytes)
        {
            for(var i=0;i<free.Count;i++){var range=free[i];if(range.Bytes<bytes)continue;var offset=range.Offset;range.Offset+=bytes;range.Bytes-=bytes;if(range.Bytes==0)free.RemoveAt(i);else free[i]=range;return offset;}return-1;
        }
        void Remove(ulong id)
        {
            var value=entries[id];retired.Remove(id);reads.Remove(id);queued.Remove(id);entries.Remove(id);lru.Remove(id);ResidentBytes-=value.Wire.Header.PayloadLength;
            free.Add(new Range(value.Offset,value.Wire.Header.PayloadLength));free.Sort((a,b)=>a.Offset.CompareTo(b.Offset));
            for(var i=free.Count-2;i>=0;i--)if(free[i].Offset+free[i].Bytes==free[i+1].Offset){free[i]=new Range(free[i].Offset,free[i].Bytes+free[i+1].Bytes);free.RemoveAt(i+1);}
        }
        void Compact()
        {
            var offset=0;
            foreach(var pair in entries.OrderBy(pair=>pair.Key)){var resource=pair.Value;if(resource.Offset!=offset){resource.Offset=offset;resource.Uploaded=0;}offset+=resource.Wire.Header.PayloadLength;}
            free.Clear();if(offset<Capacity)free.Add(new Range(offset,Capacity-offset));
        }
        public Matrix4x4 Matrix(Resource resource,int index)
        {
            if(resource.Wire.Count==0)return Matrix4x4.identity;
            resource.Wire.Affine(index,affine);return RoboticsMeshRenderer.Matrix(affine);
        }
        public static void Bind(MaterialPropertyBlock properties,InstancePoseResources resources,Resource resource)
        {
            resources.QueueRead(resource);properties.SetBuffer("_Poses",resources.Arena);properties.SetInteger("_PoseCount",resource?.Wire.Count??0);properties.SetInteger("_PoseAffine",resource!=null&&resource.Wire.IsAffine?1:0);properties.SetInteger("_PoseValuesOffset",resource==null?0:resource.Offset+resource.Wire.ValuesOffset-BinaryHeader.Size);
        }
        public static void Bind(ComputeShader shader,int kernel,InstancePoseResources resources,Resource resource)
        {
            resources.QueueRead(resource);shader.SetBuffer(kernel,"_Poses",resources.Arena);shader.SetInt("_PoseCount",resource?.Wire.Count??0);shader.SetInt("_PoseAffine",resource!=null&&resource.Wire.IsAffine?1:0);shader.SetInt("_PoseValuesOffset",resource==null?0:resource.Offset+resource.Wire.ValuesOffset-BinaryHeader.Size);
        }
        public void Clear(){CollectReads();foreach(var id in entries.Keys.ToArray()){if(Protected(id))retired.Add(id);else Remove(id);}ActivePoseCount=0;LastUploadedBytes=0;}

        public void Dispose(){if(disposed)return;disposed=true;Arena.Dispose();entries.Clear();lru.Clear();free.Clear();ResidentBytes=0;}
    }
}
