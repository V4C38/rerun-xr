#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// Speculation never competes with missing current-scene resources. Source
    /// byte sizes are mandatory; old unsized hints remain optional and are skipped.
    public sealed class BoundedPrefetch
    {
        public const int MaximumHints=256,MaximumOutstanding=16;
        public const long MaximumBytes=8L*1024*1024;
        public readonly struct Hint
        {
            public readonly ulong BlobId;public readonly int Bytes;
            public Hint(ulong id,int bytes){if(bytes<=0||bytes>MaximumBytes)throw new InvalidDataException("Prefetch blob exceeds speculative allowance");BlobId=id;Bytes=bytes;}
        }
        readonly Dictionary<ulong,int> hints=new Dictionary<ulong,int>();
        readonly Dictionary<ulong,int> inFlight=new Dictionary<ulong,int>();
        readonly HashSet<ulong> attempted=new HashSet<ulong>();
        readonly List<ulong> order=new List<ulong>();
        public long OutstandingBytes{get;private set;}
        public static Hint[] Read(JToken? token,IEnumerable<ulong> declared)
        {
            if(token==null)return Array.Empty<Hint>();
            if(!(token is JArray array)||array.Count>MaximumHints)throw new InvalidDataException("Invalid bounded prefetch descriptors");
            var allowed=new HashSet<ulong>(declared??Array.Empty<ulong>());var seen=new HashSet<ulong>();var result=new List<Hint>();
            foreach(var item in array){if(!(item is JObject obj)||obj.Count!=2||obj["blob_id"]==null||obj["bytes"]==null)throw new InvalidDataException("Invalid prefetch descriptor");var id=StrictJson.Unsigned64(obj["blob_id"]);var bytes=StrictJson.Unsigned64(obj["bytes"]);if(!allowed.Contains(id)||!seen.Add(id)||bytes==0||bytes>MaximumBytes)throw new InvalidDataException("Unbounded or undeclared prefetch blob");result.Add(new Hint(id,checked((int)bytes)));}
            return result.ToArray();
        }
        public void SetHints(IEnumerable<Hint> candidates)
        {
            var next=new Dictionary<ulong,int>();var nextOrder=new List<ulong>();foreach(var candidate in candidates){if(next.Count>=MaximumHints||!next.TryAdd(candidate.BlobId,candidate.Bytes))throw new InvalidDataException("Duplicate or unbounded prefetch hints");nextOrder.Add(candidate.BlobId);}
            attempted.IntersectWith(next.Keys);hints.Clear();foreach(var pair in next)hints.Add(pair.Key,pair.Value);order.Clear();order.AddRange(nextOrder);
        }
        public ulong[] Take(HashSet<ulong> required,ISet<ulong> allOutstanding,Func<ulong,bool> cached,int requestCapacity)
        {
            if(requestCapacity<=0||required.Any(id=>!cached(id)))return Array.Empty<ulong>();
            var result=new List<ulong>();foreach(var id in order){if(result.Count>=requestCapacity||inFlight.Count>=MaximumOutstanding)break;if(required.Contains(id)||allOutstanding.Contains(id)||cached(id)||attempted.Contains(id))continue;var bytes=hints[id];if(OutstandingBytes+bytes>MaximumBytes)continue;attempted.Add(id);inFlight.Add(id,bytes);OutstandingBytes+=bytes;result.Add(id);}return result.ToArray();
        }
        /// Returns whether a received speculative response still belongs to the
        /// current candidate set. A newly required blob always wins this check.
        public bool Complete(ulong id,int actualBytes,bool requiredNow)
        {
            if(!inFlight.TryGetValue(id,out var expected))return true;
            inFlight.Remove(id);OutstandingBytes-=expected;
            if(requiredNow)return true;
            return hints.ContainsKey(id)&&actualBytes==expected;
        }
        public void Unavailable(ulong id){if(inFlight.TryGetValue(id,out var size)){inFlight.Remove(id);OutstandingBytes-=size;}if(hints.ContainsKey(id))attempted.Add(id);}
        public bool IsSpeculative(ulong id)=>inFlight.ContainsKey(id);
        public void Clear(){hints.Clear();inFlight.Clear();attempted.Clear();order.Clear();OutstandingBytes=0;}
    }
}
