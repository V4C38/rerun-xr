#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Packages
{
    /// <summary>Unsigned-ID lookup and independent integrity checks; typed validation stays in BlobValidator.</summary>
    public sealed class PackageAssetReader
    {
        sealed class Page { public uint File; public ulong First, Last; public int Count; }
        readonly IPackageStore store;
        readonly Page[] pages;
        readonly SemaphoreSlim pageGate=new SemaphoreSlim(1,1);
        Page? cachedOwner;
        byte[]? cachedPage;
        public int CachedIndexBytes => cachedPage?.Length??0;
        PackageAssetReader(IPackageStore store, Newtonsoft.Json.Linq.JObject directory)
        {
            this.store = store;
            var list = new List<Page>();
            foreach (var entry in PackageManifest.Array(directory["pages"]))
            {
                string first = PackageManifest.Text(entry["first"], 16), last = PackageManifest.Text(entry["last"], 16);
                uint count = PackageManifest.UInt(entry["count"]);
                var page = new Page { File = PackageManifest.UInt(entry["file_id"]) };
                if (first.Length != 16 || last.Length != 16 || !ulong.TryParse(first, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out page.First) ||
                    !ulong.TryParse(last, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out page.Last) || count == 0 || count > PackageIndex.MaximumPageBytes / 64 ||
                    page.First > page.Last || list.Count > 0 && list[list.Count - 1].Last >= page.First || !store.Manifest.Files.ContainsKey(page.File)) throw new InvalidDataException("Invalid blob directory");
                page.Count = (int)count;
                list.Add(page);
            }
            pages = list.ToArray();
        }

        public static async Task<PackageAssetReader> OpenAsync(IPackageStore store, uint directoryFile, CancellationToken cancellation)
        {
            if (!store.Manifest.Files.TryGetValue(directoryFile, out var file) || file.Length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Invalid blob directory file");
            var bytes = await store.ReadAsync(file.Id, 0, (int)file.Length, cancellation).ConfigureAwait(false);
            return new PackageAssetReader(store, PackageManifest.ParseObject(bytes));
        }

        public async Task<PackageBlobRecord> LookupAsync(ulong id, CancellationToken cancellation)
        {
            int lo = 0, hi = pages.Length;
            while (lo < hi) { int mid = lo + (hi - lo) / 2; if (pages[mid].First <= id) lo = mid + 1; else hi = mid; }
            if (lo == 0 || pages[lo - 1].Last < id) throw new InvalidDataException("Missing package blob");
            var page = pages[lo - 1];
            await pageGate.WaitAsync(cancellation).ConfigureAwait(false);
            try {
                cancellation.ThrowIfCancellationRequested();
                byte[] index;
                if(cachedPage!=null&&ReferenceEquals(cachedOwner,page))index=cachedPage;
                else {
                    var file=store.Manifest.Files[page.File];
                    if(file.Length>PackageIndex.HeaderBytes+PackageIndex.MaximumPageBytes)throw new InvalidDataException("Blob index exceeds page bound");
                    index=await store.ReadAsync(file.Id,0,(int)file.Length,cancellation).ConfigureAwait(false);
                    if(PackageIndex.Validate(index,PackageIndexKind.Blobs)!=page.Count)throw new InvalidDataException("Blob index count differs from directory");
                    ulong previous=0;
                    for(int i=0;i<page.Count;i++){
                        var record=new PackageBlobRecord(index.AsSpan(32+i*64,64));
                        if(i==0&&record.Id!=page.First||i==page.Count-1&&record.Id!=page.Last||i>0&&record.Id<=previous||
                            !store.Manifest.Files.TryGetValue(record.FileId,out var pack)||record.Offset>(ulong)pack.Length||(ulong)record.Length>(ulong)pack.Length-record.Offset)
                            throw new InvalidDataException("Invalid blob index ordering/range");
                        previous=record.Id;
                    }
                    cancellation.ThrowIfCancellationRequested();cachedOwner=page;cachedPage=index;
                }
                int first=0,last=page.Count;
                while(first<last){int middle=first+(last-first)/2;ulong found=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(32+middle*64,8));if(found<id)first=middle+1;else last=middle;}
                if(first>=page.Count)throw new InvalidDataException("Missing package blob");
                var selected=new PackageBlobRecord(index.AsSpan(32+first*64,64));
                if(selected.Id!=id)throw new InvalidDataException("Missing package blob");
                return selected;
            }
            finally{pageGate.Release();}
        }

        public async Task VerifyAsync(CancellationToken cancellation)
        {
            foreach (var page in pages)
            {
                // Lookup validates every row in this page, including directory endpoints and pack bounds.
                await LookupAsync(page.First, cancellation).ConfigureAwait(false);
                var file = store.Manifest.Files[page.File];
                byte[] bytes = await store.ReadAsync(page.File, 0, (int)file.Length, cancellation).ConfigureAwait(false);
                for (int i = 0; i < page.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var record = new PackageBlobRecord(bytes.AsSpan(32 + i * 64, 64));
                    _ = await ReadBlobAsync(record, cancellation).ConfigureAwait(false);
                }
            }
        }

        public async Task<byte[]> ReadBlobAsync(ulong id, CancellationToken cancellation) =>
            await ReadBlobAsync(await LookupAsync(id, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);

        internal async Task<byte[]> ReadBlobAsync(PackageBlobRecord target, CancellationToken cancellation)
        {
            if(target.Length>PackageManifest.MaximumFrameBytes&&!store.Manifest.AllowLargeF16Volumes)throw new InvalidDataException("Large F16 volume requires explicit package feature");
            ulong id = target.Id;
            var bytes = await (store is IPackageBlobRangeStore ranges
                ? ranges.ReadBlobRangeAsync(target.FileId, target.Offset, target.Length, cancellation)
                : store.ReadAsync(target.FileId, target.Offset, target.Length, cancellation)).ConfigureAwait(false);
            await PackageWork.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                var metrics = (store as LocalPackageStore)?.LoadMetrics;
                using (metrics?.Measure("resource_sha256"))
                    if (PackageManifest.ComputeHash(bytes) != PackageManifest.Hex(target.Sha256)) throw new InvalidDataException("Blob SHA256 mismatch");
                var header = BinaryHeader.Read(bytes);
                if (header.EntityIndex != 0 || header.BlobId != id || header.FourCC != target.FourCC || header.Minor != target.Minor)
                    throw new InvalidDataException("Blob identity/header differs from index");
                using (metrics?.Measure("resource_identity"))
                    if (ResourceContentId.Compute(bytes, cancellation) != id) throw new InvalidDataException("Blob identity/header differs from index");
            }, cancellation).ConfigureAwait(false);
            return bytes;
        }
    }
}
