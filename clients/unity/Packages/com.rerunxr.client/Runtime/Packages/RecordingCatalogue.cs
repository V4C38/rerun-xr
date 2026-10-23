#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Discovery metadata only. Installation still verifies the pinned manifest and every payload.</summary>
    public sealed class RecordingCatalogue
    {
        public const int MaximumBytes=1024*1024;
        public IReadOnlyList<RecordingCatalogueEntry> Entries {get;}
        public RecordingCatalogue(byte[] bytes)
        {
            if(bytes==null||bytes.Length>MaximumBytes)throw new InvalidDataException("Recording catalogue exceeds 1 MiB");
            var value=PackageManifest.ParseObject(bytes);
            Keys(value,"schema","recordings");
            if(PackageManifest.UInt(value["schema"])!=1)throw new InvalidDataException("Unsupported recording catalogue schema");
            var entries=PackageManifest.Array(value["recordings"]);
            if(entries.Count>128)throw new InvalidDataException("Recording catalogue exceeds 128 entries");
            var parsed=entries.Select(v=>new RecordingCatalogueEntry(v as JObject??throw new InvalidDataException("Invalid catalogue entry"))).ToArray();
            if(parsed.Select(e=>e.Identity).Distinct(StringComparer.Ordinal).Count()!=parsed.Length)throw new InvalidDataException("Duplicate catalogue recording identity");
            Entries=Array.AsReadOnly(parsed);
        }
        internal static void Keys(JObject value,params string[] names)
        {
            if(value.Properties().Any(p=>!names.Contains(p.Name,StringComparer.Ordinal))||names.Any(n=>value[n]==null))throw new InvalidDataException("Unexpected/missing catalogue field");
        }
        public static Uri DownloadUri(string value,bool directory=false)
        {
            if(value.Length>2048||!Uri.TryCreate(value,UriKind.Absolute,out var uri)||
                !(uri.Scheme=="https"||uri.Scheme=="http"&&uri.IsLoopback)||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||
                (directory&&!uri.AbsolutePath.EndsWith("/",StringComparison.Ordinal)))throw new InvalidDataException("Use a direct HTTPS recording URL");
            return uri;
        }
    }
    public sealed class RecordingCatalogueEntry
    {
        public string Identity {get;}
        public string Title {get;}
        public string Description {get;}
        public string License {get;}
        public Uri Source {get;}
        public Uri PackageDirectory {get;}
        public long DownloadBytes {get;}
        public uint PayloadMinor {get;}
        public IReadOnlyList<string> RequiredFeatures {get;}
        internal RecordingCatalogueEntry(JObject value)
        {
            RecordingCatalogue.Keys(value,"manifest_sha256","title","description","license","source_url","package_url","download_bytes","payload_minor","required_features");
            Identity=PackageManifest.Hash(value["manifest_sha256"]);
            Title=PackageManifest.Text(value["title"],256);Description=PackageManifest.Text(value["description"],1024);License=PackageManifest.Text(value["license"],256);
            if(string.IsNullOrWhiteSpace(Title)||string.IsNullOrWhiteSpace(License))throw new InvalidDataException("Catalogue title and license required");
            Source=RecordingCatalogue.DownloadUri(PackageManifest.Text(value["source_url"],2048));
            PackageDirectory=RecordingCatalogue.DownloadUri(PackageManifest.Text(value["package_url"],2048),true);
            string count=PackageManifest.Text(value["download_bytes"],20);
            if(!long.TryParse(count,NumberStyles.None,CultureInfo.InvariantCulture,out var size)||size<=0||size.ToString(CultureInfo.InvariantCulture)!=count)throw new InvalidDataException("Invalid exact catalogue download size");
            DownloadBytes=size;PayloadMinor=PackageManifest.UInt(value["payload_minor"]);
            var features=PackageManifest.Array(value["required_features"]);
            if(features.Count>128)throw new InvalidDataException("Catalogue feature count exceeds allowance");
            var parsed=features.Select(v=>PackageManifest.Text(v,256)).ToArray();
            if(parsed.Any(string.IsNullOrEmpty)||parsed.Distinct(StringComparer.Ordinal).Count()!=parsed.Length)throw new InvalidDataException("Invalid/duplicate catalogue feature");
            RequiredFeatures=Array.AsReadOnly(parsed);
        }
        public string? CompatibilityIssue(ISet<string> supported)
        {
            if(PayloadMinor>1)return "Requires a newer recording reader";
            var missing=RequiredFeatures.Where(f=>!supported.Contains(f)).ToArray();
            return missing.Length==0?null:"Requires "+string.Join(", ",missing);
        }
        public void ValidateManifest(byte[] bytes)
        {
            var manifest=new PackageManifest(bytes,new HashSet<string>(RequiredFeatures),Identity);
            long actual=bytes.LongLength;
            foreach(var file in manifest.Files.Values)actual=checked(actual+file.Length);
            if(!manifest.Complete||manifest.PayloadMinor!=PayloadMinor||actual!=DownloadBytes||!new HashSet<string>(manifest.RequiredFeatures).SetEquals(RequiredFeatures))throw new InvalidDataException("Catalogue does not match the complete pinned recording manifest");
        }
    }
}
