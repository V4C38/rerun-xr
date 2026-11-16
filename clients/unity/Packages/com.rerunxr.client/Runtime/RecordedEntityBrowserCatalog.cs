#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>A recording identity is stable even when it has no current drawable representation.</summary>
    public sealed class RecordedEntityBrowserEntry
    {
        public uint Id { get; }
        public string Path { get; }
        public PresentationKey? Key { get; }
        public bool Spatial { get; }
        public bool Image { get; }
        public bool Chart { get; }
        public RecordedEntityBrowserEntry(uint id, string path, PresentationKey? key = null,
            bool spatial = false, bool image = false, bool chart = false)
        {
            if (key.HasValue && key.Value.EntityIndex != id) throw new ArgumentException("Browser presentation belongs to another entity");
            Id = id; Path = path; Key = key; Spatial = spatial; Image = image; Chart = chart;
        }
    }

    public static class RecordedEntityBrowserCatalog
    {
        public const int MaximumEntries = 65536;
        /// <summary>Union the complete recording catalogue with current contributors, once per source ID.</summary>
        public static RecordedEntityBrowserEntry[] Build(JObject? recording, IEnumerable<RecordedEntityBrowserEntry> current)
        {
            var rows = new Dictionary<uint, RecordedEntityBrowserEntry>();
            void Admit(RecordedEntityBrowserEntry entry)
            {
                rows[entry.Id] = entry;
                if (rows.Count > MaximumEntries) throw new InvalidDataException("Recorded entity catalogue exceeds admission");
            }
            if (recording?["entities"] is JArray entities)
                foreach (var entity in entities.OfType<JObject>())
                {
                    if (entity["entity_idx"]?.Type != JTokenType.Integer || !uint.TryParse(entity["entity_idx"]!.ToString(), out var id))
                        throw new InvalidDataException("Invalid recorded entity identity");
                    string path = (string?)entity["path"] ?? "/";
                    if (rows.TryGetValue(id, out var existing) && existing.Path != path)
                        throw new InvalidDataException("Conflicting recorded entity identity");
                    Admit(new RecordedEntityBrowserEntry(id, path));
                }
            foreach (var entry in current)
            {
                string path = rows.TryGetValue(entry.Id, out var original) ? original.Path : entry.Path;
                Admit(new RecordedEntityBrowserEntry(entry.Id, path, entry.Key, entry.Spatial, entry.Image, entry.Chart));
            }
            return rows.Values.OrderBy(row => row.Path, StringComparer.Ordinal).ThenBy(row => row.Id).ToArray();
        }
    }
}
