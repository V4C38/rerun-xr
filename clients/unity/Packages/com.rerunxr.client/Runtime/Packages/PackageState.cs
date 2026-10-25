#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Detached checkpoint reconstruction. A failed delta never changes the candidate.</summary>
    public sealed class PackageState
    {
        JObject checkpoint;
        SceneSnapshot template = new SceneSnapshot();
        Dictionary<PresentationKey,(JObject Json,SceneEntity Entity,int Bytes)> validatedEntities=new Dictionary<PresentationKey,(JObject,SceneEntity,int)>();
        readonly bool allowLargeF16Volumes;
        public string TimelineId => PackageManifest.Text(checkpoint["timeline_id"], 4096);
        public long Time => PackageManifest.Integer(checkpoint["t"]);
        public ulong NextOrdinal => PackageManifest.ULong(checkpoint["next_ordinal"]);
        public JObject Blueprint => (JObject)(checkpoint["blueprint"] as JObject ?? throw new InvalidDataException("Invalid blueprint")).DeepClone();
        public JToken Provenance => checkpoint["provenance"]!.DeepClone();
        public SceneSnapshot Snapshot => DetachedSnapshot();
        SceneSnapshot DetachedSnapshot()
        {
            var result=template.DetachedMetadata();
            result.entities=validatedEntities.Values.Select(value=>value.Entity.DetachedEntity()).ToArray();
            return result;
        }
        public SceneSnapshot SceneAt(long cursor)
        {
            if (cursor < Time) throw new ArgumentOutOfRangeException(nameof(cursor));
            var scene = DetachedSnapshot();
            PackageProvenance.MaterializeTyped(scene,checkpoint["provenance"]!,cursor);
            return scene;
        }

        internal PackageState Copy()
        {
            var copy=new PackageState((JObject)checkpoint.DeepClone(),allowLargeF16Volumes);
            copy.validatedEntities=validatedEntities;copy.template=template;return copy;
        }
        PackageState(JObject validated,bool allowLargeF16Volumes){checkpoint=validated;this.allowLargeF16Volumes=allowLargeF16Volumes;}
        internal int EncodedBytes=>checked(System.Text.Encoding.UTF8.GetByteCount(checkpoint.ToString(Formatting.None))+validatedEntities.Values.Sum(value=>value.Bytes)+Math.Max(0,validatedEntities.Count-1));
        public PackageState(byte[] bytes,bool allowLargeF16Volumes=false)
        {
            this.allowLargeF16Volumes=allowLargeF16Volumes;
            checkpoint = PackageManifest.ParseObject(bytes);
            Validate(checkpoint);
        }

        void Validate(JObject state, Dictionary<PresentationKey,JObject>? replacementEntities=null)
        {
            string timeline = PackageManifest.Text(state["timeline_id"], 4096);
            long time = PackageManifest.Integer(state["t"]);
            _ = PackageManifest.ULong(state["next_ordinal"]);
            if (!(state["scene"] is JObject scene) || !(state["blueprint"] is JObject) || state["provenance"] == null ||
                scene["timeline"]?.Type != JTokenType.String || (string?)scene["timeline"] != timeline || PackageManifest.Integer(scene["t"]) != time)
                throw new InvalidDataException("Checkpoint cursor/metadata mismatch");
            var entities=replacementEntities??ReadEntities(scene["entities"]);
            // Only changed entity JSON needs typed decoding and encoded-size measurement.
            // Every transaction still runs complete contextual/aggregate scene validation.
            var metadata=new JObject(scene.Properties().Where(p=>p.Name!="entities").Select(p=>new JProperty(p.Name,p.Value)));
            metadata["entities"]=new JArray();
            int encoded=System.Text.Encoding.UTF8.GetByteCount(metadata.ToString(Formatting.None));
            var next=new Dictionary<PresentationKey,(JObject Json,SceneEntity Entity,int Bytes)>();
            foreach(var pair in entities)
            {
                var value=validatedEntities.TryGetValue(pair.Key,out var old)&&(ReferenceEquals(old.Json,pair.Value)||JToken.DeepEquals(old.Json,pair.Value))
                    ? old : ((JObject)pair.Value.DeepClone(),PackageManifest.Typed<SceneEntity>(pair.Value),System.Text.Encoding.UTF8.GetByteCount(pair.Value.ToString(Formatting.None)));
                next.Add(pair.Key,value);encoded=checked(encoded+value.Item3);
            }
            encoded=checked(encoded+Math.Max(0,next.Count-1));
            if(encoded>16*1024*1024)throw new InvalidDataException("Candidate metadata exceeds16MiB");
            var typed=PackageManifest.Typed<SceneSnapshot>(metadata);typed.entities=next.Values.Select(v=>v.Entity).ToArray();
            new SceneState(allowLargeF16Volumes).Apply(typed);
            template=typed;
            scene["entities"]=new JArray();
            validatedEntities=next;
        }

        static PresentationKey Key(JToken entity) => new PresentationKey(PackageManifest.UInt(entity["view_id"]), PackageManifest.UInt(entity["entity_idx"]));
        static Dictionary<PresentationKey, JObject> ReadEntities(JToken? token)
        {
            var result = new Dictionary<PresentationKey, JObject>();
            foreach (var entity in PackageManifest.Array(token))
            {
                if (!(entity is JObject value)) throw new InvalidDataException("Invalid entity");
                var key = Key(value);
                var kinds = new HashSet<string> { PackageManifest.Text(value["kind"], 256) };
                if (value.TryGetValue("attachments", out var attachments))
                    foreach (var part in PackageManifest.Array(attachments))
                        if (!kinds.Add(PackageManifest.Text(part["kind"], 256))) throw new InvalidDataException("Duplicate representation kind");
                if (result.ContainsKey(key)) throw new InvalidDataException("Duplicate entity");
                result.Add(key, value);
            }
            return result;
        }

        public void Apply(byte[] bytes) => Apply(PackageManifest.ParseObject(bytes));
        internal void Apply(JObject delta)
        {
            long time = PackageManifest.Integer(delta["t"]);
            ulong ordinal = PackageManifest.ULong(delta["ordinal"]);
            if (PackageManifest.Text(delta["timeline_id"], 4096) != TimelineId || time <= Time || ordinal != NextOrdinal || ordinal == ulong.MaxValue)
                throw new InvalidDataException("Delta source/time/ordinal mismatch");
            var next = (JObject)checkpoint.DeepClone();
            var scene = (JObject)next["scene"]!;
            var entities = validatedEntities.ToDictionary(pair=>pair.Key,pair=>pair.Value.Json);
            var removed = new HashSet<PresentationKey>();
            foreach (var keyToken in PackageManifest.Array(delta["remove_keys"]))
            {
                var key = Key(keyToken);
                if (!removed.Add(key) || !entities.Remove(key)) throw new InvalidDataException("Duplicate/missing entity removal");
            }
            var replacements = ReadEntities(delta["replace_entities"]);
            foreach (var entity in replacements)
            {
                if (removed.Contains(entity.Key)) throw new InvalidDataException("Contradictory entity removal/replacement");
                entities[entity.Key] = entity.Value;
            }
            entities=entities.OrderBy(e=>e.Key.ViewId).ThenBy(e=>e.Key.EntityIndex).ToDictionary(pair=>pair.Key,pair=>pair.Value);
            scene["t"] = time;
            next["t"] = time;
            next["next_ordinal"] = ordinal + 1;
            foreach (string field in new[] { "pinholes", "decimated" })
                if (delta.TryGetValue(field, out var value)) scene[field] = PackageManifest.Array(value).DeepClone();
            if (delta.TryGetValue("blueprint", out var blueprint)) next["blueprint"] = (blueprint as JObject ?? throw new InvalidDataException("Invalid blueprint replacement")).DeepClone();
            next["provenance"] = delta["provenance_updates"]?.DeepClone() ?? throw new InvalidDataException("Missing provenance update");
            Validate(next,entities);
            checkpoint = next;
        }
    }
}
