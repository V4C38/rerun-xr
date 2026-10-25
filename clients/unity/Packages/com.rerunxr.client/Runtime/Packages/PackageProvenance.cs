#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Restore query-clock diagnostics without changing actual source/registered-color timestamps.</summary>
    public static class PackageProvenance
    {
        public static JObject Materialize(JObject canonical, JToken provenance, long cursor)
            => MaterializeOwned((JObject)canonical.DeepClone(),provenance,cursor);
        internal static JObject MaterializeOwned(JObject scene,JToken provenance,long cursor)
        {
            scene["t"] = cursor;
            if (!(provenance is JObject metadata) || metadata["query_anchors"] == null) return scene;
            var anchors = PackageManifest.Array(metadata["query_anchors"]);
            if (anchors.Count > 65536) throw new InvalidDataException("Query anchor count exceeds admission");
            var parts = new Dictionary<(uint, uint, string), JObject>();
            foreach (var entity in PackageManifest.Array(scene["entities"]))
            {
                uint view = PackageManifest.UInt(entity["view_id"]), index = PackageManifest.UInt(entity["entity_idx"]);
                void Add(JToken part)
                {
                    if (!(part is JObject value) || !parts.TryAdd((view, index, PackageManifest.Text(part["kind"], 256)), value))
                        throw new InvalidDataException("Duplicate/invalid anchor representation");
                }
                Add(entity);
                if (entity["attachments"] != null) foreach (var part in PackageManifest.Array(entity["attachments"])) Add(part);
            }
            var destinations = new HashSet<(uint, uint, string, string)>();
            foreach (var policy in anchors)
            {
                uint view = PackageManifest.UInt(policy["view_id"]), index = PackageManifest.UInt(policy["entity_idx"]);
                string kind = PackageManifest.Text(policy["kind"], 256), pointer = PackageManifest.Text(policy["pointer"], 256);
                if (!destinations.Add((view, index, kind, pointer)) || !parts.TryGetValue((view, index, kind), out var part))
                    throw new InvalidDataException("Duplicate/missing query anchor destination");
                var destination = Destination(part, pointer);
                if (PackageManifest.Integer(destination.Value) != 0) throw new InvalidDataException("Invalid query anchor placeholder");
                ApplyAnchor(destination,policy,pointer,(string?)part["kind"],cursor);
            }
            return scene;
        }

        internal static void MaterializeTyped(SceneSnapshot scene,JToken provenance,long cursor)
        {
            scene.t=cursor;
            if (!(provenance is JObject metadata) || metadata["query_anchors"] == null) return;
            var anchors=PackageManifest.Array(metadata["query_anchors"]);
            if(anchors.Count>65536)throw new InvalidDataException("Query anchor count exceeds admission");
            var parts=new Dictionary<(uint,uint,string),ScenePart>();
            foreach(var entity in scene.entities)
                foreach(var part in new ScenePart[]{entity}.Concat(entity.attachments))
                    if(!parts.TryAdd((entity.view_id,entity.entity_idx,part.kind),part))throw new InvalidDataException("Duplicate/invalid anchor representation");
            var destinations=new HashSet<(uint,uint,string,string)>();
            foreach(var policy in anchors)
            {
                uint view=PackageManifest.UInt(policy["view_id"]),index=PackageManifest.UInt(policy["entity_idx"]);
                string kind=PackageManifest.Text(policy["kind"],256),pointer=PackageManifest.Text(policy["pointer"],256);
                if(!destinations.Add((view,index,kind,pointer))||!parts.TryGetValue((view,index,kind),out var part))throw new InvalidDataException("Duplicate/missing query anchor destination");
                ApplyAnchor(Destination(part.Parameters,kind,pointer),policy,pointer,kind,cursor);
            }
        }

        static void ApplyAnchor(JProperty destination,JToken policy,string pointer,string? kind,long cursor)
        {
            if (PackageManifest.Integer(destination.Value) != 0) throw new InvalidDataException("Invalid query anchor placeholder");
                var anchor = policy["anchor"] as JObject ?? throw new InvalidDataException("Missing anchor policy");
                var clock = anchor["clock"] as JObject ?? throw new InvalidDataException("Missing anchor clock");
                if (pointer == "/params/table/cursor" &&
                    ((string?)clock["mode"] != "cursor" || anchor["floor"] != null && anchor["floor"]!.Type != JTokenType.Null))
                    throw new InvalidDataException("Table cursor anchor must follow the exact query cursor");
                long value = Sample(clock, cursor);
                if (anchor["floor"] != null && anchor["floor"]!.Type != JTokenType.Null)
                {
                    long floor = PackageManifest.Integer(anchor["floor"]);
                    if (floor > cursor) throw new InvalidDataException("Query anchor precedes its source lifetime");
                    value = Math.Max(value, floor);
                }
                destination.Value = value;
        }

        static JProperty Destination(JObject part, string pointer)
        {
            var parameters = part["params"] as JObject ?? throw new InvalidDataException("Missing anchor parameters");
            return Destination(parameters,(string?)part["kind"],pointer);
        }
        static JProperty Destination(JObject parameters,string? kind,string pointer)
        {
            if (pointer == "/params/sample_time" || pointer == "/params/sample_t" || pointer == "/params/content_sample_time")
                return parameters.Property(pointer.Substring(8)) ?? throw new InvalidDataException("Missing anchor field");
            if (pointer == "/params/table/cursor")
            {
                if (kind != "table") throw new InvalidDataException("Table cursor anchor targets another representation");
                return (parameters["table"] as JObject)?.Property("cursor") ?? throw new InvalidDataException("Missing table cursor anchor");
            }
            if (pointer == "/params/pose_delivery/sample_time")
                return (parameters["pose_delivery"] as JObject)?.Property("sample_time") ?? throw new InvalidDataException("Missing pose query anchor");
            var tokens = pointer.Split('/');
            if (tokens.Length == 6 && tokens[0] == "" && tokens[1] == "params" && tokens[2] == "mesh_draws" && tokens[4] == "pose_delivery" && tokens[5] == "sample_time")
            {
                if (!int.TryParse(tokens[3], NumberStyles.None, CultureInfo.InvariantCulture, out int drawIndex) || drawIndex.ToString(CultureInfo.InvariantCulture) != tokens[3])
                    throw new InvalidDataException("Invalid mesh draw query anchor index");
                var draws = PackageManifest.Array(parameters["mesh_draws"]);
                if (drawIndex < 0 || drawIndex >= draws.Count) throw new InvalidDataException("Missing query anchor mesh draw");
                return (draws[drawIndex]["pose_delivery"] as JObject)?.Property("sample_time") ?? throw new InvalidDataException("Missing mesh draw pose query anchor");
            }
            if (tokens.Length != 5 || tokens[0] != "" || tokens[1] != "params" || (tokens[2] != "image_layers" && tokens[2] != "transform_sources") || tokens[4] != "sample_time" ||
                !int.TryParse(tokens[3], NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index.ToString(CultureInfo.InvariantCulture) != tokens[3])
                throw new InvalidDataException("Unsupported anchor field pointer");
            var layers = PackageManifest.Array(parameters[tokens[2]]);
            if (index < 0 || index >= layers.Count || !(layers[index] is JObject layer)) throw new InvalidDataException("Missing anchor image layer");
            return layer.Property("sample_time") ?? throw new InvalidDataException("Missing image layer anchor");
        }

        static long Sample(JObject clock, long cursor)
        {
            string mode = PackageManifest.Text(clock["mode"], 32);
            decimal result;
            if (mode == "cursor") return cursor;
            if (mode == "temporal")
            {
                uint hz = PackageManifest.UInt(clock["hz"]);
                if (hz < 1 || hz > 30) throw new InvalidDataException("Invalid anchor rate");
                result = decimal.Floor(decimal.Floor((decimal)cursor * hz / 1000000000m) * 1000000000m / hz);
            }
            else if (mode == "sequence")
            {
                uint stride = PackageManifest.UInt(clock["stride"]);
                if (stride < 1 || stride > 30) throw new InvalidDataException("Invalid anchor stride");
                result = decimal.Floor((decimal)cursor / stride) * stride;
            }
            else throw new InvalidDataException("Unknown query anchor clock");
            if (result < long.MinValue || result > long.MaxValue) throw new InvalidDataException("Query anchor overflow");
            return (long)result;
        }
    }
}
