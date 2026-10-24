#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Packages
{
    /// <summary>Installation gate: validate indexed state chains, canonical asset identities and reference closure.</summary>
    public static class PackageVerifier
    {
        public static async Task VerifyAsync(IPackageStore store, CancellationToken cancellation)
        {
            foreach(var file in store.Manifest.Files.Values.Where(f=>f.Path.StartsWith("components/",StringComparison.Ordinal)&&f.Path.EndsWith("/directory.json",StringComparison.Ordinal)))
            {
                var component=await PackageComponentReader.OpenAsync(store,file.Id,cancellation).ConfigureAwait(false);
                if(!store.Manifest.Timelines.Contains(component.TimelineId))throw new InvalidDataException("Unknown normalized component timeline");
                await component.VerifyAsync(cancellation,row=>
                {
                    if(row.Encoding=="utf8_text"&&(component.Component=="TextLog:text"&&row.Count!=0&&row.Count!=2||component.Component=="TextDocument:text"&&row.Count>1))throw new InvalidDataException("Invalid normalized text row semantics");
                }).ConfigureAwait(false);
            }
            if(store.Manifest.RequiredFeatures.Contains("text_rows_v1"))
            {
                var text=await LocalTextQueryProvider.OpenAsync(store,cancellation).ConfigureAwait(false);
                await text.VerifyCatalogueAsync(cancellation).ConfigureAwait(false);
            }
            LocalTableQueryProvider? tables=null;
            if(store.Manifest.RequiredFeatures.Contains("table_rows_v1"))
            {
                tables=await LocalTableQueryProvider.OpenAsync(store,cancellation).ConfigureAwait(false);
                await tables.VerifyCatalogueAsync(cancellation).ConfigureAwait(false);
            }
            if(store.Manifest.RequiredFeatures.Contains("bar_rows_v1"))_=await LocalBarQueryProvider.OpenAsync(store,cancellation).ConfigureAwait(false);
            var assetFile = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == "blobs/directory.json");
            var assets = assetFile == null ? null : await PackageAssetReader.OpenAsync(store, assetFile.Id, cancellation).ConfigureAwait(false);
            if (assets != null) await assets.VerifyAsync(cancellation).ConfigureAwait(false);
            for (int i = 0; i < store.Manifest.Timelines.Count; i++)
            {
                string name = store.Manifest.Timelines[i];
                string path = "timelines/" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "/directory.json";
                var file = store.Manifest.Files.Values.SingleOrDefault(f => f.Path == path) ?? throw new InvalidDataException("Missing timeline directory");
                var timeline = await PackageTimelineReader.OpenAsync(store, file.Id, cancellation).ConfigureAwait(false);
                if (timeline.TimelineId != name) throw new InvalidDataException("Timeline identity differs from manifest");
                await timeline.VerifyAsync(async (state, token) =>
                {
                    var scene = new SceneState(store.Manifest.AllowLargeF16Volumes); scene.Apply(state.SceneAt(state.Time));
                    foreach(var table in scene.Representations.Where(e=>e.kind=="table")){
                        if(tables==null)throw new InvalidDataException("Prepared table scene is missing its query provider");
                        tables.VerifyDescriptor(table.view_id,table.entity_idx,table.Parameters["table"] as Newtonsoft.Json.Linq.JObject??throw new InvalidDataException("Missing prepared table descriptor"));
                    }
                    foreach (ulong id in scene.Representations.SelectMany(e => e.blob_ids.Concat(e.resource_blob_ids)).Distinct())
                    {
                        if (assets == null) throw new InvalidDataException("Missing package resource directory");
                        await assets.LookupAsync(id, token).ConfigureAwait(false);
                    }
                }, cancellation).ConfigureAwait(false);
            }
        }
    }
}
