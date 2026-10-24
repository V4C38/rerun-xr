using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace RerunXR.Presentation
{
    /// <summary>Presentation metadata for immutable examples; recording qualification stays in its original manifest.</summary>
    public sealed class BundledRecordingInfo
    {
        public string Id {get;internal set;}
        public string Title {get;internal set;}
        public string Description {get;internal set;}
        public string ThumbnailResource {get;internal set;}
        public string ArchiveFile {get;internal set;}
        public string ArchiveSha256 {get;internal set;}
        public string ManifestIdentity {get;internal set;}
        public long ArchiveBytes {get;internal set;}
        public long UnpackedBytes {get;internal set;}
        public double DurationSeconds {get;internal set;}
        public bool Preview {get;internal set;}
    }
    public sealed partial class WorkspacePresenter
    {
        static readonly SemaphoreSlim exampleExtraction=new SemaphoreSlim(1,1);
        IReadOnlyList<BundledRecordingInfo> bundledRecordings;
        public IReadOnlyList<BundledRecordingInfo> BundledRecordings
        {
            get
            {
                if(bundledRecordings!=null)return bundledRecordings;
                var asset=Resources.Load<TextAsset>("RerunXR/Examples/index");
                if(asset==null)return bundledRecordings=Array.Empty<BundledRecordingInfo>();
                if(asset.bytes.Length>1024*1024)throw new InvalidDataException("Bundled example index exceeds allowance");
                var root=JObject.Parse(asset.text);
                if((int?)root["schema"]!=1||!(root["recordings"] is JArray entries)||entries.Count>16)throw new InvalidDataException("Invalid bundled example index");
                var result=new List<BundledRecordingInfo>();var ids=new HashSet<string>();
                foreach(var entry in entries.OfType<JObject>())
                {
                    string id=(string)entry["id"];
                    if(string.IsNullOrEmpty(id)||id.Length>64||id.Any(c=>!(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='-'))||!ids.Add(id))throw new InvalidDataException("Invalid bundled example identity");
                    string archive=(string)entry["archive_file"],sha=(string)entry["archive_sha256"],manifest=(string)entry["manifest_sha256"];
                    if(archive!=id+".zip"||!ExampleHash(sha)||!ExampleHash(manifest))throw new InvalidDataException("Invalid bundled example archive");
                    long packed=(long?)entry["archive_bytes"]??0,unpacked=(long?)entry["unpacked_bytes"]??0;
                    if(packed<=0||packed>250L*1024*1024||unpacked<=0||unpacked>1024L*1024*1024)throw new InvalidDataException("Bundled example exceeds extraction allowance");
                    result.Add(new BundledRecordingInfo{Id=id,Title=(string)entry["title"]??id,Description=(string)entry["description"]??"",ThumbnailResource=(string)entry["thumbnail_resource"]??"",ArchiveFile=archive,ArchiveSha256=sha,ManifestIdentity=manifest,ArchiveBytes=packed,UnpackedBytes=unpacked,DurationSeconds=(double?)entry["duration_seconds"]??0,Preview=(bool?)entry["preview"]??false});
                }
                if(result.Count!=entries.Count)throw new InvalidDataException("Invalid bundled example entry");
                return bundledRecordings=result.AsReadOnly();
            }
        }
        static bool ExampleHash(string value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        static string ExampleFileHash(string path)
        {
            using(var sha=SHA256.Create())using(var input=File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }
        public async Task OpenBundledRecordingAsync(BundledRecordingInfo recording,CancellationToken cancellation)
        {
            var entry=BundledRecordings.SingleOrDefault(e=>e.Id==recording?.Id&&e.ManifestIdentity==recording.ManifestIdentity)??throw new ArgumentException("Unknown bundled example",nameof(recording));
#if !DEVELOPMENT_BUILD && !UNITY_EDITOR
            if(entry.Preview)throw new InvalidOperationException("This example requires the development build until its offline providers are qualified");
#endif
            string root=Path.Combine(Application.persistentDataPath,"BundledRecordings",entry.Id,entry.ManifestIdentity);
            await exampleExtraction.WaitAsync(cancellation);
            try
            {
                if(!Directory.Exists(root))await ExtractBundledExample(entry,root,cancellation);
                if(ExampleFileHash(Path.Combine(root,"manifest.json"))!=entry.ManifestIdentity)throw new InvalidDataException("Bundled example cache identity differs from its pinned manifest");
            }
            finally{exampleExtraction.Release();}
            await OpenLocalPackageAsync(root,cancellation,entry.Preview);
        }
        async Task ExtractBundledExample(BundledRecordingInfo entry,string destination,CancellationToken cancellation)
        {
            string parent=Path.GetDirectoryName(destination);Directory.CreateDirectory(parent);
            string staging=Path.Combine(parent,".extract-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            string archive=Path.Combine(staging,"example.zip"),content=Path.Combine(staging,"package");
            try
            {
                Status="Preparing "+entry.Title+" for offline replay…";
                string source=Application.streamingAssetsPath.TrimEnd('/')+"/RerunXRExamples/"+entry.ArchiveFile;
                if(!source.Contains("://")&&!source.StartsWith("jar:",StringComparison.Ordinal))source=new Uri(source).AbsoluteUri;
                using(var request=UnityWebRequest.Get(source))
                {
                    request.downloadHandler=new DownloadHandlerFile(archive);
                    var transfer=request.SendWebRequest();
                    try{while(!transfer.isDone){cancellation.ThrowIfCancellationRequested();await Task.Yield();}}
                    catch{request.Abort();throw;}
                    if(request.result!=UnityWebRequest.Result.Success)throw new IOException("Could not read bundled "+entry.Title+" archive");
                }
                await Task.Run(()=>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(new FileInfo(archive).Length!=entry.ArchiveBytes||ExampleFileHash(archive)!=entry.ArchiveSha256)throw new InvalidDataException("Bundled example archive integrity check failed");
                    Directory.CreateDirectory(content);long total=0;var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using(var zip=ZipFile.OpenRead(archive))
                    {
                        if(zip.Entries.Count>4096)throw new InvalidDataException("Too many bundled example files");
                        foreach(var file in zip.Entries)
                        {
                            cancellation.ThrowIfCancellationRequested();string name=file.FullName;
                            if(name.EndsWith("/",StringComparison.Ordinal))continue;
                            if(string.IsNullOrEmpty(name)||name.StartsWith("/",StringComparison.Ordinal)||name.Contains("\\")||name.Split('/').Any(s=>s==".."||s=="."||s.Length==0)||!paths.Add(name)||(file.ExternalAttributes>>16&0xf000)==0xa000)throw new InvalidDataException("Unsafe bundled example path");
                            total=checked(total+file.Length);if(total>entry.UnpackedBytes)throw new InvalidDataException("Bundled example exceeds unpacked allowance");
                            string path=Path.Combine(content,name);Directory.CreateDirectory(Path.GetDirectoryName(path));
                            using(var input=file.Open())using(var output=File.Create(path))input.CopyTo(output,65536);
                        }
                    }
                    if(total!=entry.UnpackedBytes||ExampleFileHash(Path.Combine(content,"manifest.json"))!=entry.ManifestIdentity)throw new InvalidDataException("Bundled example manifest does not match index");
                    cancellation.ThrowIfCancellationRequested();Directory.Move(content,destination);
                },cancellation);
            }
            finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        }
    }
}
