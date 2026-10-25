#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Bounded differences between complete epochs. Clears, dependencies, transforms,
    /// source metadata and original row identities participate; no samples are merged in storage.</summary>
    public sealed class SceneChanges
    {
        Dictionary<(PresentationKey,string),SceneEntity> previous=new Dictionary<(PresentationKey,string),SceneEntity>();
        readonly HashSet<string> changed=new HashSet<string>();
        readonly Dictionary<string,ulong[]> demands=new Dictionary<string,ulong[]>();
        public bool Changed(string kind)=>changed.Contains(kind);
        public void Apply(IEnumerable<SceneEntity> entities)
        {
            var next=entities.ToDictionary(e=>(e.Key,e.kind));changed.Clear();
            foreach(var pair in next)
                if(!previous.TryGetValue(pair.Key,out var old)||!Equivalent(old,pair.Value))changed.Add(pair.Key.Item2);
            foreach(var pair in previous)if(!next.ContainsKey(pair.Key))changed.Add(pair.Key.Item2);
            foreach(var kind in changed)
            {
                var ids=next.Values.Where(e=>e.kind==kind).SelectMany(e=>e.blob_ids).Distinct().ToArray();
                if(!demands.TryGetValue(kind,out var old)||!old.SequenceEqual(ids))demands[kind]=ids;
            }
            previous=next;
        }
        public ulong[] Resources(string kind)=>demands.TryGetValue(kind,out var ids)?ids:Array.Empty<ulong>();
        static bool Equivalent(SceneEntity a,SceneEntity b)
            => a.SelectionOffer==b.SelectionOffer&&a.SelectionTime==b.SelectionTime
            &&a.blob_ids.SequenceEqual(b.blob_ids)&&a.resource_blob_ids.SequenceEqual(b.resource_blob_ids)
            &&a.pos.SequenceEqual(b.pos)&&a.quat.SequenceEqual(b.quat)&&a.scale.SequenceEqual(b.scale)
            &&a.rate.delivered_hz==b.rate.delivered_hz&&a.rate.source_hz==b.rate.source_hz
            &&a.density.delivered==b.density.delivered&&a.density.source==b.density.source&&a.density.unit==b.density.unit
            &&JToken.DeepEquals(a.Parameters,b.Parameters)
            &&(ReferenceEquals(a.labels,b.labels)||a.labels.Length==0&&b.labels.Length==0||JToken.DeepEquals(JArray.FromObject(a.labels),JArray.FromObject(b.labels)));
    }
}
