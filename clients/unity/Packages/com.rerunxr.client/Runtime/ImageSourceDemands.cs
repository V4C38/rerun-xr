#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RerunXR.Client
{
    /// <summary>Logical image consumers come from scene references, never binary header ownership.</summary>
    public sealed class ImageSourceDemands
    {
        Dictionary<ulong, uint[]> consumers = new Dictionary<ulong, uint[]>();
        HashSet<uint> sources = new HashSet<uint>();
        public IEnumerable<uint> Sources => sources;
        public uint[] SourcesFor(ulong blobId) => consumers.TryGetValue(blobId, out var owners) ? (uint[])owners.Clone() : Array.Empty<uint>();

        public void Replace(IEnumerable<SceneEntity> entities)
        {
            var next = new Dictionary<ulong, HashSet<uint>>();
            var nextSources = new HashSet<uint>();
            foreach (var entity in entities)
            {
                if (entity.kind != "image" && entity.kind != "image_overlay_panel") continue;
                var composition = ImageComposition.Read(entity.Parameters, entity.blob_ids, entity.resource_blob_ids);
                if (composition.RequiredIds.Length == 0) continue;
                nextSources.Add(entity.entity_idx);
                foreach (var id in composition.RequiredIds)
                {
                    if (!next.TryGetValue(id, out var owners)) next.Add(id, owners = new HashSet<uint>());
                    owners.Add(entity.entity_idx);
                }
            }
            consumers = next.ToDictionary(pair => pair.Key, pair => pair.Value.OrderBy(id => id).ToArray());
            sources = nextSources;
        }

        public void Clear() { consumers.Clear(); sources.Clear(); }
    }
}
