#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    public sealed class PackageFileEntry
    {
        public uint Id { get; }
        public string Path { get; }
        public long Length { get; }
        public string Sha256 { get; }
        internal PackageFileEntry(JToken value,bool allowLargeF16Volumes=false)
        {
            Id = PackageManifest.UInt(value["id"]);
            Path = PackageManifest.Text(value["path"], 1024);
            PackageManifest.ValidatePath(Path);
            Length = PackageManifest.Integer(value["length"]);
            Sha256 = PackageManifest.Hash(value["sha256"]);
            if (Length < 0 || Length > (allowLargeF16Volumes&&Path.StartsWith("blobs/data-",StringComparison.Ordinal)&&Path.EndsWith(".pack",StringComparison.Ordinal)?PackageManifest.MaximumLargeVolumeFrameBytes:PackageManifest.MaximumFrameBytes) || Path == "manifest.json") throw new InvalidDataException("Invalid/reserved package file");
        }
    }

    public sealed class PackageManifest
    {
        internal static T Typed<T>(JToken token) => token.ToObject<T>(new JsonSerializer {
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            MaxDepth = 64,
            Culture = CultureInfo.InvariantCulture
        }) ?? throw new InvalidDataException("Invalid typed package metadata");
        public const int MaximumJsonBytes = 4 * 1024 * 1024;
        public const int MaximumFrameBytes = 64 * 1024 * 1024 + 24;
        public const int MaximumLargeVolumeFrameBytes = BinaryHeader.MaxLargeF16Payload + BinaryHeader.Size;
        public bool AllowLargeF16Volumes=>PayloadMinor==1&&RequiredFeatures.Contains("large_volume_f16");
        public int MaximumAdmittedFrameBytes=>AllowLargeF16Volumes?MaximumLargeVolumeFrameBytes:MaximumFrameBytes;
        public string Identity { get; }
        public string StoreId { get; }
        public string ApplicationId { get; }
        public string DefaultTimeline { get; }
        public IReadOnlyList<string> Timelines { get; }
        public IReadOnlyList<string> RequiredFeatures { get; }
        public IReadOnlyDictionary<uint, PackageFileEntry> Files { get; }
        public bool Complete { get; }
        public ushort PayloadMinor { get; }
        readonly JObject metadata;
        public JObject Metadata => (JObject)metadata.DeepClone();

        public PackageManifest(byte[] bytes, ISet<string> supported, string? expectedIdentity = null)
        {
            Identity = ComputeHash(bytes);
            if (expectedIdentity != null && Hash(new JValue(expectedIdentity)) != Identity) throw new InvalidDataException("Manifest identity mismatch");
            metadata = ParseObject(bytes);
            if (Text(metadata["format"], 64) != "rerun-xr-package/1" || UInt(metadata["major"]) != 1) throw new InvalidDataException("Unsupported package format/major");
            if (UInt(metadata["minor"]) > ushort.MaxValue) throw new InvalidDataException("Invalid package minor");
            _ = Text(metadata["exporter_revision"], 4096);
            _ = Text(metadata["upstream_revision"], 4096);
            _ = ULong(metadata["source_bytes"]);
            foreach (string field in new[] { "profile", "resource_maxima", "provenance" })
                if (!(metadata[field] is JObject)) throw new InvalidDataException("Invalid package " + field);
            foreach (var extension in Array(metadata["extensions"])) _ = Text(extension, 256);
            uint minor = UInt(metadata["payload_minor"]);
            if (minor > 1) throw new InvalidDataException("Unsupported package payload minor");
            PayloadMinor = (ushort)minor;
            _ = Hash(metadata["source_sha256"]);
            StoreId = Text(metadata["store_id"], 4096);
            ApplicationId = Text(metadata["application_id"], 4096);
            DefaultTimeline = Text(metadata["default_timeline"], 4096);
            Timelines = Array(metadata["timelines"]).Select(v => Text(v, 4096)).ToArray();
            if (Timelines.Count == 0 || Timelines.Distinct().Count() != Timelines.Count || !Timelines.Contains(DefaultTimeline)) throw new InvalidDataException("Invalid timeline inventory");
            RequiredFeatures = Array(metadata["required_features"]).Select(v => Text(v, 256)).ToArray();
            if (RequiredFeatures.Distinct().Count() != RequiredFeatures.Count || RequiredFeatures.Any(f => !supported.Contains(f))) throw new InvalidDataException("Unsupported/duplicate required package feature");
            if (metadata["complete"]?.Type != JTokenType.Boolean) throw new InvalidDataException("Missing preparation status");
            Complete = (bool)metadata["complete"]!;
            if (Complete && Array(metadata["omissions"]).Count != 0) throw new InvalidDataException("Complete package declares omissions");
            if(RequiredFeatures.Contains("large_volume_f16")&&(!AllowLargeF16Volumes||!RequiredFeatures.Contains("volume_f16")||!RequiredFeatures.Contains("volumes")))throw new InvalidDataException("Large F16 package requires minor1 raw volume features");
            var files = new Dictionary<uint, PackageFileEntry>();
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in Array(metadata["files"]))
            {
                var file = new PackageFileEntry(value,AllowLargeF16Volumes);
                if (!paths.Add(file.Path) || files.ContainsKey(file.Id)) throw new InvalidDataException("Duplicate package file");
                files.Add(file.Id, file);
            }
            if (!files.ContainsKey(UInt(metadata["report_file"]))) throw new InvalidDataException("Missing preparation report");
            Files = new System.Collections.ObjectModel.ReadOnlyDictionary<uint, PackageFileEntry>(files);
        }

        public static JObject ParseObject(byte[] bytes)
        {
            if (bytes.Length > MaximumJsonBytes) throw new InvalidDataException("Package JSON exceeds4MiB");
            try
            {
                using var text = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
                using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
                var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new InvalidDataException("Trailing package JSON content");
                return result;
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid package JSON", error); }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid package UTF8", error); }
        }

        public static void ValidatePath(string path)
        {
            if (path.Length == 0 || path.Length > 1024 || path.IndexOfAny(new[] { '\\', ':', '\0' }) >= 0 ||
                path.Split('/').Any(p => p.Length == 0 || p == "." || p == "..")) throw new InvalidDataException("Invalid relative package path");
        }
        internal static JArray Array(JToken? token) => token as JArray ?? throw new InvalidDataException("Missing package array");
        internal static string Text(JToken? token, int limit)
        {
            if (token?.Type != JTokenType.String || string.IsNullOrEmpty((string?)token) || Encoding.UTF8.GetByteCount((string)token!) > limit) throw new InvalidDataException("Invalid package string");
            return (string)token!;
        }
        internal static long Integer(JToken? token)
        {
            if (token?.Type != JTokenType.Integer || !long.TryParse(token.ToString(Formatting.None), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) throw new InvalidDataException("Invalid package integer");
            return value;
        }
        internal static uint UInt(JToken? token)
        {
            long n = Integer(token);
            if (n < 0 || n > uint.MaxValue) throw new InvalidDataException("Invalid package u32");
            return (uint)n;
        }
        internal static ulong ULong(JToken? token)
        {
            if (token?.Type != JTokenType.Integer || !ulong.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out ulong n)) throw new InvalidDataException("Invalid package u64");
            return n;
        }
        internal static string Hash(JToken? token)
        {
            string hash = Text(token, 64);
            if (hash.Length != 64 || hash.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))) throw new InvalidDataException("Invalid SHA256");
            return hash;
        }
        public static string ComputeHash(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return Hex(hash.ComputeHash(bytes));
        }
        internal static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }
}
