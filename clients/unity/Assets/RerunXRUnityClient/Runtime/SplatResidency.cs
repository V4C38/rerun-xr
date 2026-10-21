#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One resource owner for immutable concatenated SPLT payloads and
    /// per-presentation sort buffers. Shared geometry is uploaded once across
    /// views; every rendered pose/view copy charges sort residency separately.</summary>
    public sealed class SplatResidency:IDisposable
    {
        public const int MaximumSourceCount=1000000,MaximumTileCount=16,MaximumUploadChunk=1024*1024;
        [StructLayout(LayoutKind.Sequential)]public struct TileDirectory
        {
            public uint RecordsOffset,First,Count,Coefficients;
            public Vector4 Minimum,Quantization;
            public uint ShOffset,Degree,Reserved0,Reserved1;
        }
        public sealed class Resource:IDisposable
        {
            public string Key="";public ulong[] BlobIds=Array.Empty<ulong>();public SplatTile[] Tiles=Array.Empty<SplatTile>();
            public GraphicsBuffer Raw=null!,Directory=null!;internal TileDirectory[]? PendingDirectory;
            public Bounds SourceBounds;
            public int Count,UploadedBytes,PayloadBytes;public bool Complete;public long Bytes;internal ulong Used;
            public void Dispose(){Raw?.Dispose();Directory?.Dispose();foreach(var tile in Tiles)tile.ReleaseEncodedInput();Tiles=Array.Empty<SplatTile>();}
        }
        public sealed class SortResource:IDisposable
        {
            public GraphicsBuffer A=null!,B=null!,Counts=null!,Offsets=null!,Total=null!,Affines=null!,StagingAffines=null!;
            internal Affine[]? PendingAffines;internal int UploadedAffines;public ulong AffineEpoch{get;internal set;}internal ulong PendingEpoch;
            public int Count,PoseCount,Groups;public long Bytes;
            public void Dispose(){PendingAffines=null;A?.Dispose();B?.Dispose();Counts?.Dispose();Offsets?.Dispose();Total?.Dispose();Affines?.Dispose();StagingAffines?.Dispose();}
        }
        [StructLayout(LayoutKind.Sequential)]public struct Affine{public Matrix4x4 WorldFromObject,ObjectFromWorld;}
        readonly Dictionary<string,Resource> resources=new();readonly HashSet<string> retained=new();readonly Dictionary<string,SortResource> sorts=new();
        readonly List<string> remove=new();readonly List<Resource> work=new();uint[] staging=new uint[MaximumUploadChunk/4];int next,nextAffine;readonly List<SortResource> affineWork=new();ulong clock;bool disposed;
        long budgetBytes=256L*1024*1024;
        public long BudgetBytes{get=>budgetBytes;set{if(value<8*1024*1024||value>256L*1024*1024)throw new ArgumentOutOfRangeException(nameof(value));long required=SortBytes;foreach(var pair in resources)if(retained.Contains(pair.Key))required+=pair.Value.Bytes;if(required>value)throw new InvalidOperationException("Required splat geometry/sort exceeds budget");budgetBytes=value;Trim(0);}}
        public long ResidentBytes{get;private set;}public long SortBytes{get;private set;}public long AllocatedBytes=>ResidentBytes+SortBytes;
        public int UploadBytesLastFrame{get;private set;}public int CompletedUploads{get;private set;}public long TotalUploadBytes{get;private set;}public int ResourceCount=>resources.Count;public int SortCount=>sorts.Count;
        public static string Key(IEnumerable<ulong> ids)=>string.Join(":",ids.Select(id=>id.ToString("x16")));
        public void Retain(IEnumerable<string> keys){retained.Clear();foreach(var key in keys)retained.Add(key);remove.Clear();foreach(var pair in resources)if(!pair.Value.Complete&&!retained.Contains(pair.Key))remove.Add(pair.Key);foreach(var key in remove)Remove(key);}
        public bool Contains(string key)=>resources.ContainsKey(key);
        public long PendingInputBytes=>resources.Values.Where(r=>!r.Complete).Sum(r=>r.Tiles.Sum(t=>(long)t.Frame.Length));
        public Resource? Get(string key){if(!resources.TryGetValue(key,out var resource)||!resource.Complete)return null;resource.Used=++clock;return resource;}
        public Resource? Stage(ulong[] ids,Func<ulong,byte[]?> lookup)
        {
            if(disposed)throw new ObjectDisposedException(nameof(SplatResidency));if(ids.Length<1||ids.Length>MaximumTileCount)throw new InvalidOperationException("Splat tile count exceeds bounded directory");var key=Key(ids);if(resources.TryGetValue(key,out var existing))return existing;
            var tiles=new SplatTile[ids.Length];long bytes=ids.Length*64;var count=0;
            // Do not allocate GPU resources until the complete source epoch is
            // available. Renderer pins this immutable candidate before arrival.
            for(var i=0;i<ids.Length;i++){var frame=lookup(ids[i]);if(frame==null)return null;tiles[i]=new SplatTile(frame);if(tiles[i].Header.BlobId!=ids[i])throw new InvalidOperationException("Splat identity mismatch");bytes+=tiles[i].Header.PayloadLength;count=checked(count+tiles[i].Count);}
            if(count>MaximumSourceCount)throw new InvalidOperationException("Splat source count exceeds negotiated maximum");if(!Trim(bytes))return null;
            var payloadBytes=checked((int)(bytes-ids.Length*64));GraphicsBuffer? raw=null,directory=null;
            try
            {
                raw=new GraphicsBuffer(GraphicsBuffer.Target.Raw,payloadBytes/4,4);directory=new GraphicsBuffer(GraphicsBuffer.Target.Structured,ids.Length,64);var entries=new TileDirectory[ids.Length];uint offset=0,first=0;
                for(var i=0;i<tiles.Length;i++){var t=tiles[i];entries[i]=new TileDirectory{RecordsOffset=offset+(uint)t.RecordsOffset,First=first,Count=(uint)t.Count,Coefficients=(uint)t.Coefficients,Minimum=new Vector4(t.Minimum[0],t.Minimum[1],t.Minimum[2],0),Quantization=new Vector4(t.Quantization[0],t.Quantization[1],t.Quantization[2],0),ShOffset=offset+(uint)t.ShOffset,Degree=(uint)t.Degree};offset+=(uint)t.Header.PayloadLength;first+=(uint)t.Count;}
                var sourceBounds=new Bounds();var firstBounds=true;foreach(var tile in tiles){var radius=tile.MaximumScale*3.5f;var lo=new Vector3(tile.Minimum[0]-radius,tile.Minimum[1]-radius,tile.Minimum[2]-radius);var hi=new Vector3(tile.Maximum[0]+radius,tile.Maximum[1]+radius,tile.Maximum[2]+radius);if(firstBounds){sourceBounds=new Bounds(lo,Vector3.zero);firstBounds=false;}sourceBounds.Encapsulate(lo);sourceBounds.Encapsulate(hi);}
                var resource=new Resource{SourceBounds=sourceBounds,Key=key,BlobIds=(ulong[])ids.Clone(),Tiles=tiles,Raw=raw,Directory=directory,Count=count,PayloadBytes=payloadBytes,PendingDirectory=entries,Bytes=bytes,Used=++clock};resources.Add(key,resource);ResidentBytes+=bytes;return resource;
            }
            catch{raw?.Dispose();directory?.Dispose();throw;}
        }
        public int Upload(int maximumBytes,double milliseconds)
        {
            UploadBytesLastFrame=0;if(disposed||maximumBytes<=0||milliseconds<=0)return 0;work.Clear();foreach(var resource in resources.Values)if(!resource.Complete&&retained.Contains(resource.Key))work.Add(resource);if(work.Count==0)return 0;
            var timer=System.Diagnostics.Stopwatch.StartNew();var visited=0;while(visited<work.Count&&maximumBytes>=4){var index=next%work.Count;next=(index+1)%work.Count;var resource=work[index];visited++;if(resource.Complete)continue;
                if(resource.PendingDirectory!=null){var bytes=resource.PendingDirectory.Length*64;if(maximumBytes<bytes)continue;resource.Directory.SetData(resource.PendingDirectory);resource.PendingDirectory=null;maximumBytes-=bytes;UploadBytesLastFrame+=bytes;TotalUploadBytes+=bytes;if(timer.Elapsed.TotalMilliseconds>=milliseconds)break;}
                while(resource.UploadedBytes<resource.PayloadBytes&&maximumBytes>=4){var count=Math.Min(Math.Min(MaximumUploadChunk,maximumBytes&~3),resource.PayloadBytes-resource.UploadedBytes);CopyPayload(resource,resource.UploadedBytes,staging,count);resource.Raw.SetData(staging,0,resource.UploadedBytes/4,count/4);resource.UploadedBytes+=count;UploadBytesLastFrame+=count;TotalUploadBytes+=count;maximumBytes-=count;if(timer.Elapsed.TotalMilliseconds>=milliseconds)break;}
                if(resource.UploadedBytes==resource.PayloadBytes){resource.Complete=true;CompletedUploads++;foreach(var t in resource.Tiles)t.ReleaseEncodedInput();}if(timer.Elapsed.TotalMilliseconds>=milliseconds)break;
            }return UploadBytesLastFrame;
        }
        static void CopyPayload(Resource resource,int offset,uint[] destination,int bytes)
        {
            // Copy exact aligned payload ranges, including a possible tile
            // boundary, into a fixed1MiB CPU staging pool.
            var written=0;foreach(var tile in resource.Tiles){var size=checked((int)tile.Header.PayloadLength);if(offset>=size){offset-=size;continue;}var count=Math.Min(bytes-written,size-offset);Buffer.BlockCopy(tile.Frame,BinaryHeader.Size+offset,destination,written,count);written+=count;offset=0;if(written==bytes)return;}throw new InvalidOperationException("Incomplete splat upload input");
        }
        public SortResource? AcquireSort(string key,int count,int poses)
        {
            if(count<1||count>MaximumSourceCount||poses<1||poses>32768)throw new ArgumentOutOfRangeException(nameof(count));if(sorts.TryGetValue(key,out var old)&&old.Count==count&&old.PoseCount==poses)return old;ReleaseSort(key);var groups=(count+255)/256;long bytes=count*16L+groups*8L+4+poses*256L;if(!Trim(bytes))return null;
            SortResource? result=null;try{result=new SortResource{Count=count,PoseCount=poses,Groups=groups,Bytes=bytes};result.A=new GraphicsBuffer(GraphicsBuffer.Target.Structured,count,8);result.B=new GraphicsBuffer(GraphicsBuffer.Target.Structured,count,8);result.Counts=new GraphicsBuffer(GraphicsBuffer.Target.Structured,groups,4);result.Offsets=new GraphicsBuffer(GraphicsBuffer.Target.Structured,groups,4);result.Total=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4);result.Affines=new GraphicsBuffer(GraphicsBuffer.Target.Structured,poses,128);result.StagingAffines=new GraphicsBuffer(GraphicsBuffer.Target.Structured,poses,128);sorts.Add(key,result);SortBytes+=bytes;return result;}catch{result?.Dispose();throw;}
        }
        public bool StageAffines(string key,Affine[] values,ulong epoch)
        {
            if(!sorts.TryGetValue(key,out var sort)||values.Length!=sort.PoseCount)throw new InvalidOperationException("Missing splat sort admission");if(epoch==0)throw new ArgumentOutOfRangeException(nameof(epoch));if(sort.AffineEpoch==epoch)return true;if(sort.PendingAffines==null){sort.PendingAffines=values;sort.PendingEpoch=epoch;sort.UploadedAffines=0;}return false;
        }
        public int UploadAffines(int maximumBytes,double milliseconds)
        {
            if(maximumBytes<128||milliseconds<=0)return 0;
            var bytes=0;var timer=System.Diagnostics.Stopwatch.StartNew();affineWork.Clear();foreach(var value in sorts.Values)if(value.PendingAffines!=null)affineWork.Add(value);var visited=0;while(visited<affineWork.Count){var index=nextAffine%affineWork.Count;nextAffine=(index+1)%affineWork.Count;var sort=affineWork[index];visited++;if(sort.PendingAffines==null)continue;while(maximumBytes-bytes>=128&&sort.UploadedAffines<sort.PoseCount){var count=Math.Min(Math.Min((maximumBytes-bytes)/128,MaximumUploadChunk/128),sort.PoseCount-sort.UploadedAffines);sort.StagingAffines.SetData(sort.PendingAffines,sort.UploadedAffines,sort.UploadedAffines,count);sort.UploadedAffines+=count;bytes+=count*128;if(timer.Elapsed.TotalMilliseconds>=milliseconds)break;}if(sort.UploadedAffines==sort.PoseCount){var old=sort.Affines;sort.Affines=sort.StagingAffines;sort.StagingAffines=old;sort.AffineEpoch=sort.PendingEpoch;sort.PendingAffines=null;}if(timer.Elapsed.TotalMilliseconds>=milliseconds)break;}UploadBytesLastFrame+=bytes;TotalUploadBytes+=bytes;return bytes;
        }
        public void CancelPendingAffines(string key){if(sorts.TryGetValue(key,out var sort)){sort.PendingAffines=null;sort.UploadedAffines=0;}}
        public void ReleaseSort(string key){if(!sorts.TryGetValue(key,out var value))return;sorts.Remove(key);SortBytes-=value.Bytes;value.Dispose();}
        bool Trim(long incoming){while(AllocatedBytes+incoming>budgetBytes){string? victim=null;ulong age=ulong.MaxValue;foreach(var pair in resources)if(!retained.Contains(pair.Key)&&pair.Value.Complete&&pair.Value.Used<age){age=pair.Value.Used;victim=pair.Key;}if(victim==null)return false;Remove(victim);}return true;}
        void Remove(string key){var value=resources[key];resources.Remove(key);ResidentBytes-=value.Bytes;value.Dispose();}
        public void Clear(){work.Clear();affineWork.Clear();remove.Clear();foreach(var value in sorts.Values)value.Dispose();sorts.Clear();SortBytes=0;foreach(var value in resources.Values)value.Dispose();resources.Clear();retained.Clear();ResidentBytes=0;}
        public void Dispose(){if(disposed)return;Clear();disposed=true;staging=Array.Empty<uint>();}
    }
}
