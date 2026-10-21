#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Optional immutable-resource hints for exactly one authoritative
    /// source cursor. This never changes the scene, cursor or visible resources.</summary>
    public sealed class ReplayPrefetchNotice
    {
        public string StoreId {get;}
        public string Timeline {get;}
        public long Cursor {get;}
        public BoundedPrefetch.Hint[] Resources {get;}
        ReplayPrefetchNotice(string store,string timeline,long cursor,BoundedPrefetch.Hint[] resources){StoreId=store;Timeline=timeline;Cursor=cursor;Resources=resources;}
        public static ReplayPrefetchNotice Read(JObject message)
        {
            if(message.Count!=5 || (string?)message["type"]!="prefetch" || message["store_id"]?.Type!=JTokenType.String || message["timeline"]?.Type!=JTokenType.String || message["t"]?.Type!=JTokenType.Integer || !long.TryParse(message["t"]!.ToString(Formatting.None),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var cursor))throw new InvalidDataException("Invalid source prefetch anchor");
            var store=(string)message["store_id"]!;var timeline=(string)message["timeline"]!;
            if(store.Length==0||store.Length>4096||timeline.Length==0||timeline.Length>1024||message["resources"] is not JArray resources||resources.Count>BoundedPrefetch.MaximumOutstanding)throw new InvalidDataException("Unbounded source prefetch notice");
            if(resources.Any(resource=>resource is not JObject))throw new InvalidDataException("Invalid prefetch resource");
            var ids=resources.Select(resource=>StrictJson.Unsigned64(resource["blob_id"])).ToArray();
            var hints=BoundedPrefetch.Read(resources,ids);
            if(hints.Sum(hint=>(long)hint.Bytes)>BoundedPrefetch.MaximumBytes)throw new InvalidDataException("Source prefetch batch exceeds8MiB");
            return new ReplayPrefetchNotice(store,timeline,cursor,hints);
        }
        public bool Matches(JObject? recording,SceneState scene)=>recording!=null && (string?)recording["store_id"]==StoreId && scene.Timeline==Timeline && scene.Cursor==Cursor;
    }
}
