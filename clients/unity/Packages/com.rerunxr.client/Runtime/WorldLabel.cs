#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RerunXR.Client
{
    /// <summary>Source text and a root-space anchor; geometry and label identity remain independent.</summary>
    public sealed class WorldLabel
    {
        public float[] anchor = Array.Empty<float>();
        public string text = "";
        public byte[] rgba = Array.Empty<byte>();
        public float? height_world;
        public uint source_instance;
        /// <summary>Owning local pose; omitted legacy labels belong to pose zero.</summary>
        public uint pose_index;

        public int Validate()
        {
            if (anchor == null || anchor.Length != 3 || anchor.Any(value => float.IsNaN(value) || float.IsInfinity(value)) ||
                rgba == null || rgba.Length != 4 || text == null ||
                height_world.HasValue && (float.IsNaN(height_world.Value) || float.IsInfinity(height_world.Value) || height_world.Value <= 0))
                throw new InvalidDataException("Invalid world label");
            var bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes > 4096) throw new InvalidDataException("Label text exceeds source limit");
            return bytes;
        }

        /// <summary>Bound visible glyph geometry while retaining full source text for inspection.</summary>
        public string DisplayText(out bool truncated)
        {
            var end = 0; var characters = 0; var lines = 1;
            while (end < text.Length && characters < 255)
            {
                if (text[end] == '\n' && ++lines > 4) break;
                end += char.IsHighSurrogate(text[end]) && end + 1 < text.Length && char.IsLowSurrogate(text[end + 1]) ? 2 : 1;
                characters++;
            }
            truncated = end < text.Length;
            return truncated ? text.Substring(0, end) + "…" : text;
        }
    }
}
