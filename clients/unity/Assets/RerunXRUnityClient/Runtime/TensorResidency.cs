using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Shared immutable scalar buffers. Only completed uploads may be presented.</summary>
    public sealed class TensorResidency:IDisposable
    {
        public const int MaximumBytes=16*1024*1024,ChunkBytes=64*1024;
        public sealed class Resource:IDisposable
        {
            public readonly ScalarImageTile Tile;public readonly GraphicsBuffer Buffer;public int Uploaded;public ulong Used;
            public int Bytes=>Tile.Pixels*4;public bool Complete=>Uploaded==Bytes;
            public Resource(ScalarImageTile tile){Tile=tile;Buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,tile.Pixels,4);}
            public void Dispose(){Buffer.Dispose();Tile.ReleaseEncodedInput();}
        }
        readonly Dictionary<ulong,Resource> resources=new Dictionary<ulong,Resource>();
        readonly HashSet<ulong> retained=new HashSet<ulong>();readonly uint[] staging=new uint[ChunkBytes/4];
        ulong clock;bool disposed;int next;
        public int ResidentBytes{get;private set;}public int Count=>resources.Count;public long TotalUploadBytes{get;private set;}
        public Resource Get(ulong id){if(!resources.TryGetValue(id,out var r)||!r.Complete)return null;r.Used=++clock;return r;}
        public void Retain(IEnumerable<ulong> ids)
        {
            retained.Clear();foreach(var id in ids)retained.Add(id);
            foreach(var id in resources.Keys.Where(id=>!retained.Contains(id)&&!resources[id].Complete).ToArray())Remove(id);
        }
        void Remove(ulong id){var r=resources[id];ResidentBytes-=r.Bytes;resources.Remove(id);r.Dispose();}
        public bool Admit(ScalarImageTile tile)
        {
            if(disposed)throw new ObjectDisposedException(nameof(TensorResidency));var id=tile.Header.BlobId;if(resources.ContainsKey(id))return true;if(!retained.Contains(id))return false;
            while(ResidentBytes+tile.Pixels*4>MaximumBytes){var victim=resources.Where(p=>!retained.Contains(p.Key)).OrderBy(p=>p.Value.Used).Select(p=>(ulong?)p.Key).FirstOrDefault();if(!victim.HasValue)return false;Remove(victim.Value);}
            var resource=new Resource(tile){Used=++clock};resources.Add(id,resource);ResidentBytes+=resource.Bytes;return true;
        }
        public int Pump(int maximumBytes,double milliseconds)
        {
            var timer=Stopwatch.StartNew();int uploaded=0;var work=resources.Values.Where(r=>!r.Complete&&retained.Contains(r.Tile.Header.BlobId)).ToArray();
            if(work.Length==0)return 0;
            while(uploaded+4<=maximumBytes && timer.Elapsed.TotalMilliseconds<milliseconds){var r=work[next++%work.Length];if(work.All(v=>v.Complete))break;if(r.Complete)continue;
                var bytes=Math.Min(ChunkBytes,Math.Min(r.Bytes-r.Uploaded,maximumBytes-uploaded))/4*4;if(bytes==0)break;
                Buffer.BlockCopy(r.Tile.Frame,ScalarImageTile.ValuesOffset+r.Uploaded,staging,0,bytes);r.Buffer.SetData(staging,0,r.Uploaded/4,bytes/4);r.Uploaded+=bytes;uploaded+=bytes;TotalUploadBytes+=bytes;
                if(r.Complete)r.Tile.ReleaseEncodedInput();
            }
            return uploaded;
        }
        public void Clear(){foreach(var r in resources.Values)r.Dispose();resources.Clear();retained.Clear();ResidentBytes=0;next=0;}
        public void Dispose(){if(disposed)return;Clear();disposed=true;}
    }
}
