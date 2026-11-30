#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Single-owner GPU volume cache. Call Retain with requested AND
    /// presented epochs before admission; only completed resources are exposed.
    /// GPU bytes include partial textures and the shared bounded upload buffer.</summary>
    public sealed class VolumeResidency : IDisposable
    {
        public sealed class Resource
        {
            public readonly VolumeTile Tile;
            public readonly RenderTexture Texture;
            public readonly long Bytes;
            public readonly Vector3[] ContentWitnesses;
            public readonly float[] ContentWitnessValues;
            public bool Complete { get; internal set; }
            internal int Uploaded;
            internal ulong LastUsed;
            internal int QueryLeases;internal bool RetireWhenReleased;
            internal readonly int UploadKernel;
            internal Resource(VolumeTile tile, RenderTexture texture, long bytes,int uploadKernel)
            { Tile=tile; Texture=texture; Bytes=bytes; UploadKernel=uploadKernel;
                var witnesses=new List<Vector3>();var values=new List<float>();
                for(int z=0;z<16;z++)for(int y=0;y<16;y++)for(int x=0;x<16;x++){
                    int ix=(int)((long)(2*x+1)*tile.Width/32),iy=(int)((long)(2*y+1)*tile.Height/32),iz=(int)((long)(2*z+1)*tile.Depth/32);float value=tile.Scalar((iz*tile.Height+iy)*tile.Width+ix);
                    if(float.IsFinite(value)){witnesses.Add(new Vector3((ix+.5f)/tile.Width,(iy+.5f)/tile.Height,(iz+.5f)/tile.Depth));values.Add(value);}
                }ContentWitnesses=witnesses.ToArray();ContentWitnessValues=values.ToArray();
            }
        }
        readonly Dictionary<ulong,Resource> resources=new();
        readonly HashSet<ulong> retained=new();
        readonly ComputeShader upload;
        readonly int halfKernel,floatKernel;
        uint[] words;
        readonly GraphicsBuffer staging;
        readonly List<Resource> pendingWork=new();
        readonly List<ulong> removeWork=new();
        const int MaximumChunkBytes=4*1024*1024;
        int next;
        ulong clock;
        bool disposed;
        long budgetBytes=128L*1024*1024;
        public bool AllowLargeF16 {get;set;}
        public long BudgetBytes {get=>budgetBytes;set{if(value<MaximumChunkBytes+4||value>(AllowLargeF16?256L:128L)*1024*1024)throw new ArgumentOutOfRangeException(nameof(value));long protectedBytes=0;foreach(var pair in resources)if(retained.Contains(pair.Key)||pair.Value.QueryLeases>0)protectedBytes+=pair.Value.Bytes;if(protectedBytes+StagingBytes>value)throw new InvalidOperationException("Required volume epochs exceed new GPU budget");budgetBytes=value;Trim(0);}}
        public long ResidentBytes { get; private set; }
        public long StagingBytes=>disposed?0:MaximumChunkBytes;
        public int ResourceCount=>resources.Count;
        public int UploadBytesLastFrame { get; private set; }
        public long TotalUploadBytes { get; private set; }
        public int CompletedUploads { get; private set; }
        public int PendingCount { get { var count=0;foreach(var r in resources.Values)if(!r.Complete)count++;return count; } }
        public VolumeResidency(ComputeShader shader)
        {
            if(!BitConverter.IsLittleEndian||(GetStorageBytesPerVoxel(VolumeTile.F16)==0&&GetStorageBytesPerVoxel(VolumeTile.R16)==0))throw new NotSupportedException("Volume compute/3D texture storage is unavailable");
            upload=UnityEngine.Object.Instantiate(shader);
            halfKernel=upload.FindKernel("UploadHalf");floatKernel=upload.FindKernel("UploadFloat");
            words=new uint[MaximumChunkBytes/4];
            staging=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4);
        }
        static GraphicsFormat StorageFormat(int encoding)
        {
            if(!SystemInfo.supportsComputeShaders||!SystemInfo.supports3DTextures||!SystemInfo.supports3DRenderTextures||(encoding!=VolumeTile.F16&&encoding!=VolumeTile.R16))return GraphicsFormat.None;
            var usage=GraphicsFormatUsage.LoadStore|GraphicsFormatUsage.Sample|GraphicsFormatUsage.Linear|GraphicsFormatUsage.Render;
            // A normalized16 UAV requires half arithmetic on some backends,
            // which loses low bits before its UNorm store. Keep legacy16-bit
            // values exact as normalized float32 instead of double-quantizing.
            var preferred=encoding==VolumeTile.F16?GraphicsFormat.R16_SFloat:GraphicsFormat.R32_SFloat;
            if(SystemInfo.IsFormatSupported(preferred,usage))return preferred;
            return SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat,usage)?GraphicsFormat.R32_SFloat:GraphicsFormat.None;
        }
        public static int GetStorageBytesPerVoxel(int encoding)
        { var format=StorageFormat(encoding);return format==GraphicsFormat.None?0:format==GraphicsFormat.R32_SFloat?4:2; }
        public void Retain(IEnumerable<ulong> ids)
        {
            if(disposed)return;
            retained.Clear();foreach(var id in ids){retained.Add(id);if(resources.TryGetValue(id,out var resource))resource.RetireWhenReleased=false;}
            removeWork.Clear();foreach(var pair in resources)if(!retained.Contains(pair.Key)&&!pair.Value.Complete)removeWork.Add(pair.Key);
            foreach(var id in removeWork)Remove(id);removeWork.Clear();Trim(0);
        }
        public Resource? Get(ulong id)
        { if(!resources.TryGetValue(id,out var resource)||!resource.Complete||resource.RetireWhenReleased)return null;resource.LastUsed=++clock;return resource; }
        void Trim(long incoming)
        {
            while(ResidentBytes+StagingBytes+incoming>BudgetBytes)
            {
                ulong oldest=0;Resource? candidate=null;
                foreach(var pair in resources)
                    if(!retained.Contains(pair.Key)&&pair.Value.QueryLeases==0&&pair.Value.Complete&&(candidate==null||pair.Value.LastUsed<candidate.LastUsed))
                    { oldest=pair.Key;candidate=pair.Value; }
                if(candidate==null)return;Remove(oldest);
            }
        }
        public bool Contains(ulong id)=>resources.ContainsKey(id);
        public bool Admit(VolumeTile tile,out string? reason)
        {
            reason=null;if(disposed)throw new ObjectDisposedException(nameof(VolumeResidency));
            if(resources.ContainsKey(tile.Header.BlobId))return true;
            if(tile.Voxels>VolumeTile.MaximumVoxels&&(!AllowLargeF16||tile.Format!=VolumeTile.F16)){reason="Large F16 volume requires an explicit local package profile";return false;}
            if(!retained.Contains(tile.Header.BlobId)){reason="Volume epoch is no longer required";return false;}
            if(tile.Width>SystemInfo.maxTexture3DSize||tile.Height>SystemInfo.maxTexture3DSize||tile.Depth>SystemInfo.maxTexture3DSize)
            { reason="Volume exceeds device 3D texture axis limit";return false; }
            // Raw and legacy values are stored as float for interpolation. R16
            // random-write is optional; its explicit R32 fallback costs twice.
            var format=StorageFormat(tile.Format);
            if(format==GraphicsFormat.None)
            { reason="Device has no supported trilinear scalar 3D random-write format";return false; }
            var bytes=(long)tile.Voxels*(format==GraphicsFormat.R32_SFloat?4:2);
            Trim(bytes);
            if(bytes>BudgetBytes-StagingBytes-ResidentBytes)
            { reason="Volume GPU budget cannot retain current and pending epochs";return false; }
            var descriptor=new RenderTextureDescriptor(tile.Width,tile.Height)
            { dimension=TextureDimension.Tex3D,volumeDepth=tile.Depth,graphicsFormat=format,
              depthBufferBits=0,msaaSamples=1,enableRandomWrite=true,useMipMap=false,autoGenerateMips=false };
            var texture=new RenderTexture(descriptor){name=$"VOLM {tile.Header.BlobId}",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            if(!texture.Create()){UnityEngine.Object.Destroy(texture);reason="Volume GPU allocation failed";return false;}
            if(texture.graphicsFormat!=format){texture.Release();UnityEngine.Object.Destroy(texture);reason="Volume GPU silently changed the negotiated scalar storage format";return false;}
            resources.Add(tile.Header.BlobId,new Resource(tile,texture,bytes,format==GraphicsFormat.R16_SFloat?halfKernel:floatKernel));ResidentBytes+=bytes;return true;
        }
        /// <summary>Byte and wall-clock bounded, with stop checks between actual
        /// bounded API transfers. A single transfer never exceeds 4MiB. Caller
        /// passes remaining shared 6MiB normal / 2MiB manipulation allowance.</summary>
        public int Pump(int maximumBytes,double maximumMilliseconds)
        {
            UploadBytesLastFrame=0;if(maximumBytes<4||maximumMilliseconds<=0||disposed)return 0;
            var pending=pendingWork;pending.Clear();foreach(var r in resources.Values)if(!r.Complete)pending.Add(r);
            if(pending.Count==0)return 0;
            var watch=Stopwatch.StartNew();var visited=0;
            while(visited<pending.Count&&watch.Elapsed.TotalMilliseconds<maximumMilliseconds)
            {
                var resource=pending[(next+visited)%pending.Count];visited++;
                var bytes=Math.Min(MaximumChunkBytes,maximumBytes-UploadBytesLastFrame)&~3;
                if(bytes<4)break;
                var count=Math.Min(resource.Tile.Voxels-resource.Uploaded,bytes/2);
                // Non-final chunks contain complete pairs, so every next source
                // region starts at a 4-byte boundary. Last padding is zero.
                if(count<resource.Tile.Voxels-resource.Uploaded)count&=~1;
                var wordCount=(count+1)/2;Array.Clear(words,0,wordCount);
                Buffer.BlockCopy(resource.Tile.Frame,VolumeTile.ValuesOffset+resource.Uploaded*2,words,0,count*2);
                staging.SetData(words,0,0,wordCount);
                var kernel=resource.UploadKernel;
                upload.SetBuffer(kernel,"_Packed",staging);upload.SetTexture(kernel,"_Output",resource.Texture);
                upload.SetInt("_FirstVoxel",resource.Uploaded);upload.SetInt("_Count",count);
                upload.SetInt("_Width",resource.Tile.Width);upload.SetInt("_Height",resource.Tile.Height);upload.SetInt("_Format",resource.Tile.Format);
                upload.Dispatch(kernel,(count+63)/64,1,1);
                resource.Uploaded+=count;var transferred=wordCount*4;
                UploadBytesLastFrame+=transferred;TotalUploadBytes+=transferred;
                if(resource.Uploaded==resource.Tile.Voxels)
                { resource.Complete=true;CompletedUploads++;resource.LastUsed=++clock;resource.Tile.ReleaseEncodedInput(); }
            }
            next=(next+Math.Max(1,visited))%pending.Count;pending.Clear();return UploadBytesLastFrame;
        }
        public void Cancel(ulong id){Remove(id);retained.Remove(id);}
        sealed class QueryLease : IDisposable {
            VolumeResidency owner;readonly ulong id;readonly Resource resource;
            public QueryLease(VolumeResidency owner,ulong id,Resource resource){this.owner=owner;this.id=id;this.resource=resource;}
            public void Dispose(){if(owner==null)return;var value=owner;owner=null;if(--resource.QueryLeases==0&&resource.RetireWhenReleased)value.Remove(id);}
        }
        public IDisposable AcquireQueryLease(ulong id){var resource=Get(id);if(resource==null)throw new InvalidOperationException("Volume query requires completed residency");resource.QueryLeases++;return new QueryLease(this,id,resource);}
        void Remove(ulong id)
        {
            if(!resources.TryGetValue(id,out var r))return;
            if(r.QueryLeases>0){r.RetireWhenReleased=true;return;}
            resources.Remove(id);ResidentBytes-=r.Bytes;r.Texture.Release();DestroyOwned(r.Texture);r.Tile.ReleaseEncodedInput();
        }
        static void DestroyOwned(UnityEngine.Object resource)
        {
            if(Application.isPlaying)UnityEngine.Object.Destroy(resource);else UnityEngine.Object.DestroyImmediate(resource);
        }
        public void Clear()
        {
            var ids=new List<ulong>(resources.Keys);foreach(var id in ids)Remove(id);retained.Clear();pendingWork.Clear();removeWork.Clear();next=0;clock=0;
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;Clear();
            retained.Clear();pendingWork.Clear();removeWork.Clear();staging.Dispose();words=Array.Empty<uint>();DestroyOwned(upload);
        }
    }
}
