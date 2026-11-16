#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace RerunXR.Client.Packages
{
    /// <summary>Bounded, lossless offline bundle extraction. Original package files retain their hashes.</summary>
    public static class BundledReplayArchive
    {
        public const long MaximumUnpackedBytes = 1024L * 1024 * 1024;
        public static void Extract(string archive, string destination, long archiveBytes, string archiveHash,
            long unpackedBytes, string manifestHash, CancellationToken cancellation, Action<double>? progress = null, ExampleLoadMetrics? metrics = null)
        {
            if (unpackedBytes <= 0 || unpackedBytes > MaximumUnpackedBytes || archiveBytes <= 0 ||
                !HashText(archiveHash) || !HashText(manifestHash) || Directory.Exists(destination))
                throw new InvalidDataException("Invalid bundled archive admission");
            if (new FileInfo(archive).Length != archiveBytes)
                throw new InvalidDataException("Bundled archive identity differs from index");
            try
            {
                Directory.CreateDirectory(destination);
                var files = new Dictionary<string, (long Length, string Hash)>(StringComparer.Ordinal);
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var input = File.OpenRead(archive))
                {
                    var prefix = new byte[5]; ReadExact(input, prefix, 5, cancellation);
                    if (prefix[0] != 0x28 || prefix[1] != 0xb5 || prefix[2] != 0x2f || prefix[3] != 0xfd ||
                        (prefix[4] & 4) == 0 || (prefix[4] & 3) != 0)
                        throw new InvalidDataException("Bundle requires checksummed dictionary-free zstd");
                    input.Position = 0;
                    using var hashed = new HashingInput(input, archiveBytes, cancellation, metrics);
                    using (var decoded = new DecompressionStream(hashed, 65536, true, true))
                    {
                        decoded.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, 23);
                        using (var reader = new BinaryReader(decoded, new UTF8Encoding(false, true), true))
                        {
                            var magic = new byte[8]; ReadExact(decoded, magic, 8, cancellation);
                            if (Encoding.ASCII.GetString(magic) != "RXBA0001") throw new InvalidDataException("Invalid bundle container");
                            uint count = reader.ReadUInt32();
                            if (count == 0 || count > 4096) throw new InvalidDataException("Bundle entry count exceeds allowance");
                            long total = 0; var buffer = new byte[65536];
                            for (uint i = 0; i < count; i++)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                ushort nameBytes = reader.ReadUInt16(); ulong size = reader.ReadUInt64();
                                if (nameBytes == 0 || nameBytes > 1024 || size > (ulong)(unpackedBytes - total))
                                    throw new InvalidDataException("Bundle entry exceeds allowance");
                                var expected = new byte[32]; ReadExact(decoded, expected, expected.Length, cancellation);
                                var nameBuffer = new byte[nameBytes]; ReadExact(decoded, nameBuffer, nameBytes, cancellation);
                                string name = new UTF8Encoding(false, true).GetString(nameBuffer);
                                if (!SafePath(name) || !paths.Add(name)) throw new InvalidDataException("Unsafe or duplicate bundle path");
                                string path = Path.Combine(destination, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                                using (var hash = SHA256.Create())
                                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                {
                                    long remaining = (long)size;
                                    while (remaining > 0)
                                    {
                                        int take = (int)Math.Min(remaining, buffer.Length); ReadExact(decoded, buffer, take, cancellation);
                                        output.Write(buffer, 0, take); hash.TransformBlock(buffer, 0, take, buffer, 0);metrics?.AddBytes("extracted",take); remaining -= take;progress?.Invoke((total+(long)size-remaining)/(double)unpackedBytes);
                                    }
                                    hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                                    string actual = Hex(hash.Hash!);
                                    if (actual != Hex(expected)) throw new InvalidDataException("Bundle file integrity failed");
                                    files.Add(name, ((long)size, actual));
                                }
                                total = checked(total + (long)size);
                            }
                            if (total != unpackedBytes || decoded.ReadByte() != -1) throw new InvalidDataException("Bundle size or trailer differs from index");
                        }
                    }
                    // Decoder read-ahead is charged when it reaches the hashing stream.
                    // Drain any physical bytes it did not consume before accepting identity.
                    var remainder = new byte[65536];
                    while (hashed.Read(remainder, 0, remainder.Length) != 0) { }
                    if (hashed.Finish() != archiveHash) throw new InvalidDataException("Bundled archive identity differs from index");
                }
                if (!files.TryGetValue("manifest.json", out var manifest) || manifest.Hash != manifestHash || manifest.Length > 1024 * 1024)
                    throw new InvalidDataException("Bundle manifest differs from index");
                var metadata = JObject.Parse(File.ReadAllText(Path.Combine(destination, "manifest.json")));
                if (!(metadata["files"] is JArray inventory) || inventory.Count + 1 != files.Count)
                    throw new InvalidDataException("Bundle inventory differs from manifest");
                var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "manifest.json" };
                foreach (var item in inventory)
                {
                    string? name = (string?)item["path"];
                    if (name == null || !declared.Add(name) || !files.TryGetValue(name, out var file) ||
                        (long?)item["length"] != file.Length || (string?)item["sha256"] != file.Hash)
                        throw new InvalidDataException("Bundle file differs from manifest inventory");
                }
                cancellation.ThrowIfCancellationRequested();
            }
            catch { if (Directory.Exists(destination)) Directory.Delete(destination, true); throw; }
        }
        static bool SafePath(string name) => !Path.IsPathRooted(name) && !name.Contains("\\") && !name.Contains(":") &&
            name.Split('/').All(part => part.Length > 0 && part != "." && part != ".." && !part.Any(char.IsControl));
        static bool HashText(string value) => value != null && value.Length == 64 && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');
        static string Hex(byte[] value) => BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
        sealed class HashingInput : Stream
        {
            readonly Stream input;
            readonly long expected;
            readonly CancellationToken cancellation;
            readonly ExampleLoadMetrics? metrics;
            readonly SHA256 hash = SHA256.Create();
            long count;
            public HashingInput(Stream input, long expected, CancellationToken cancellation, ExampleLoadMetrics? metrics)
            { this.input=input;this.expected=expected;this.cancellation=cancellation;this.metrics=metrics; }
            public override int Read(byte[] buffer, int offset, int length)
            {
                cancellation.ThrowIfCancellationRequested();
                int read=input.Read(buffer,offset,length);
                count=checked(count+read);
                if(count>expected)throw new InvalidDataException("Bundled archive grew during extraction");
                if(read!=0){using(metrics?.Measure("archive_sha256"))hash.TransformBlock(buffer,offset,read,buffer,offset);metrics?.AddBytes("archive_read",read);}
                return read;
            }
            public string Finish(){cancellation.ThrowIfCancellationRequested();if(count!=expected)throw new InvalidDataException("Bundled archive length differs from index");hash.TransformFinalBlock(Array.Empty<byte>(),0,0);return Hex(hash.Hash!);}
            protected override void Dispose(bool disposing){if(disposing)hash.Dispose();base.Dispose(disposing);}
            public override bool CanRead=>true;
            public override bool CanSeek=>false;
            public override bool CanWrite=>false;
            public override long Length=>expected;
            public override long Position{get=>count;set=>throw new NotSupportedException();}
            public override void Flush()=>throw new NotSupportedException();
            public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
            public override void SetLength(long value)=>throw new NotSupportedException();
            public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        }
        static void ReadExact(Stream input, byte[] bytes, int count, CancellationToken cancellation)
        {
            int offset = 0;
            while (offset < count) { cancellation.ThrowIfCancellationRequested(); int read = input.Read(bytes, offset, count - offset); if (read == 0) throw new EndOfStreamException("Truncated bundle"); offset += read; }
        }
    }
}
