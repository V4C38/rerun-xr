using System;
using System.Collections.Generic;
using System.IO;
using RerunXR.Client.Packages;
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
        public Bounds? SpatialFit {get;internal set;}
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
                    if(archive!=id+".rxba.zst"||!ExampleHash(sha)||!ExampleHash(manifest))throw new InvalidDataException("Invalid bundled example archive");
                    long packed=(long?)entry["archive_bytes"]??0,unpacked=(long?)entry["unpacked_bytes"]??0;
                    if(packed<=0||packed>250L*1024*1024||unpacked<=0||unpacked>1024L*1024*1024)throw new InvalidDataException("Bundled example exceeds extraction allowance");
                    Bounds? fit=null;if(entry["spatial_fit"] is JObject spatial){if((int?)spatial["schema"]!=1||(string)spatial["source_sha256"]!=(string)entry["source_sha256"]||(string)spatial["coordinate_frame"]!="recorded root RFU"||!(spatial["bounds_min"] is JArray lo)||!(spatial["bounds_max"] is JArray hi)||lo.Count!=3||hi.Count!=3)throw new InvalidDataException("Invalid example spatial fit");var min=new Vector3((float)lo[0],(float)lo[1],(float)lo[2]);var max=new Vector3((float)hi[0],(float)hi[1],(float)hi[2]);if(!float.IsFinite(min.sqrMagnitude)||!float.IsFinite(max.sqrMagnitude)||max.x<=min.x||max.y<=min.y||max.z<=min.z)throw new InvalidDataException("Invalid example spatial extent");fit=new Bounds((min+max)/2,max-min);}
                    result.Add(new BundledRecordingInfo{SpatialFit=fit,Id=id,Title=(string)entry["title"]??id,Description=(string)entry["description"]??"",ThumbnailResource=(string)entry["thumbnail_resource"]??"",ArchiveFile=archive,ArchiveSha256=sha,ManifestIdentity=manifest,ArchiveBytes=packed,UnpackedBytes=unpacked,DurationSeconds=(double?)entry["duration_seconds"]??0,Preview=(bool?)entry["preview"]??false});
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
        BundledRecordingInfo activeExample;long sourcePresentationRequest;
        void ResetExamplePresentation(BundledRecordingInfo example){activeExample=example;if(Manipulator!=null)Manipulator.TrueSizeScale=example!=null&&(example.Id=="urdf"||example.Id=="arkit-scenes"||example.Id=="go2-moving")?(float?)1:null;}
        public string ActiveExampleId=>activeExample?.Id;
        public string ActiveExampleTitle=>activeExample?.Title;
        public string ActiveExampleDescription=>activeExample?.Description;
        float FitExtent(Bounds bounds)=>activeExample?.SpatialFit!=null?Mathf.Sqrt(bounds.size.x*bounds.size.x+bounds.size.y*bounds.size.y)*1.08f:Mathf.Max(bounds.size.x,Mathf.Max(bounds.size.y,bounds.size.z));
        public float InitialExampleScale=>activeExample?.Id=="urdf"?1.5f:1;
        public async Task OpenBundledRecordingAsync(BundledRecordingInfo recording,CancellationToken cancellation)
        {
            var entry=BundledRecordings.SingleOrDefault(e=>e.Id==recording?.Id&&e.ManifestIdentity==recording.ManifestIdentity)??throw new ArgumentException("Unknown bundled example",nameof(recording));
#if !DEVELOPMENT_BUILD && !UNITY_EDITOR
            if(entry.Preview)throw new InvalidOperationException("This example requires the development build until its offline providers are qualified");
#endif
            long request=++sourcePresentationRequest;Onboarding?.SourceRequested();
            bool introduction=(Onboarding?.BeginSampleIntroduction()??false);
            try {
            string root=Path.Combine(Application.persistentDataPath,"BundledRecordings",entry.Id,entry.ManifestIdentity);
            await exampleExtraction.WaitAsync(cancellation);
            try
            {
                if(!Directory.Exists(root))await ExtractBundledExample(entry,root,cancellation);
                if(ExampleFileHash(Path.Combine(root,"manifest.json"))!=entry.ManifestIdentity)throw new InvalidDataException("Bundled example cache identity differs from its pinned manifest");
            }
            finally{exampleExtraction.Release();}
            ConnectionWizard?.ReportOpeningProgress(.4f,"Checking recording");
            if(request!=sourcePresentationRequest)throw new OperationCanceledException(cancellation);await OpenLocalPackageAsync(root,cancellation,entry.Preview,entry);
            }catch{if(introduction&&request==sourcePresentationRequest)Onboarding?.CancelSampleIntroduction();throw;}
        }
        async Task ExtractBundledExample(BundledRecordingInfo entry,string destination,CancellationToken cancellation)
        {
            string parent=Path.GetDirectoryName(destination);Directory.CreateDirectory(parent);
            string staging=Path.Combine(parent,".extract-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            string archive=Path.Combine(staging,"example.rxba.zst"),content=Path.Combine(staging,"package");
            try
            {
                Status="Preparing "+entry.Title+" for offline replay…";
                string source=Application.streamingAssetsPath.TrimEnd('/')+"/RerunXRExamples/"+entry.ArchiveFile;
                if(!source.Contains("://")&&!source.StartsWith("jar:",StringComparison.Ordinal))source=new Uri(source).AbsoluteUri;
                using(var request=UnityWebRequest.Get(source))
                {
                    request.downloadHandler=new DownloadHandlerFile(archive);
                    var transfer=request.SendWebRequest();
                    try{while(!transfer.isDone){cancellation.ThrowIfCancellationRequested();ConnectionWizard?.ReportOpeningProgress(.1f*request.downloadProgress,"Reading recording");await Task.Yield();}}
                    catch{request.Abort();throw;}
                    if(request.result!=UnityWebRequest.Result.Success)throw new IOException("Could not read bundled "+entry.Title+" archive");
                }
                await Task.Run(()=>
                {
                    BundledReplayArchive.Extract(archive,content,entry.ArchiveBytes,entry.ArchiveSha256,
                        entry.UnpackedBytes,entry.ManifestIdentity,cancellation,value=>{if(!cancellation.IsCancellationRequested)ConnectionWizard?.ReportOpeningProgress(.1f+.3f*(float)value,"Unpacking recording");});
                    cancellation.ThrowIfCancellationRequested();Directory.Move(content,destination);
                },cancellation);
            }
            finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        }
    }
}
