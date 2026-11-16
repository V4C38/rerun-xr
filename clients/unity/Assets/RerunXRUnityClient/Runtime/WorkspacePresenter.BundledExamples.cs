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
        public RecordingPresentationProfile PresentationProfile {get;internal set;}=RecordingPresentationProfile.Default;
        public int DisplayOrder {get;internal set;}
        public uint? PrimaryViewId {get;internal set;}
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
        public bool TrueSizeMetres {get;internal set;}
        public long? InitialCursor {get;internal set;}
        public bool RuntimeQualified {get;internal set;}
        public bool DistributionCleared {get;internal set;}
        public bool PublicReleaseQualified=>RuntimeQualified&&DistributionCleared;
        public Bounds? SpatialFit {get;internal set;}
        public Bounds? InitialSpatialFit {get;internal set;}
        internal SourceFloorFit FloorFit {get;set;}
    }
    public sealed partial class WorkspacePresenter
    {
        static readonly SemaphoreSlim exampleExtraction=new SemaphoreSlim(1,1);
        IReadOnlyList<BundledRecordingInfo> bundledRecordings;bool retireObsoleteBundledContent;
        public IReadOnlyList<BundledRecordingInfo> BundledRecordings
        {
            get
            {
                if(bundledRecordings!=null)return bundledRecordings;
                var asset=Resources.Load<TextAsset>("RerunXR/Examples/index");
#if UNITY_EDITOR
                if (!string.IsNullOrEmpty(editorExampleIndexPath)) {
                    var bytes = File.ReadAllBytes(editorExampleIndexPath);
                    if (bytes.Length > 1024 * 1024) throw new InvalidDataException("Bundled example index exceeds allowance");
                    asset = new TextAsset(System.Text.Encoding.UTF8.GetString(bytes));
                }
#endif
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
                    var spatial=OptionalExampleObject(entry,"spatial_fit");
                    Bounds? fit=null;if(spatial!=null){if((int?)spatial["schema"]!=1||(string)spatial["source_sha256"]!=(string)entry["source_sha256"]||(string)spatial["coordinate_frame"]!="recording_root"||!(spatial["bounds_min"] is JArray lo)||!(spatial["bounds_max"] is JArray hi)||lo.Count!=3||hi.Count!=3)throw new InvalidDataException("Invalid example spatial fit");var min=new Vector3((float)lo[0],(float)lo[1],(float)lo[2]);var max=new Vector3((float)hi[0],(float)hi[1],(float)hi[2]);if(!float.IsFinite(min.sqrMagnitude)||!float.IsFinite(max.sqrMagnitude)||max.x<=min.x||max.y<=min.y||max.z<=min.z)throw new InvalidDataException("Invalid example spatial extent");fit=new Bounds((min+max)/2,max-min);}
                    var initialSpatial=OptionalExampleObject(entry,"initial_fit");
                    Bounds? initialFit=null;if(initialSpatial!=null){
                        if((int?)initialSpatial["schema"]!=1||(string)initialSpatial["source_sha256"]!=(string)entry["source_sha256"]||(string)initialSpatial["coordinate_frame"]!="recording_root"||!(initialSpatial["bounds_min"] is JArray ilo)||!(initialSpatial["bounds_max"] is JArray ihi)||ilo.Count!=3||ihi.Count!=3)throw new InvalidDataException("Invalid example initial fit");
                        var min=new Vector3((float)ilo[0],(float)ilo[1],(float)ilo[2]);var max=new Vector3((float)ihi[0],(float)ihi[1],(float)ihi[2]);
                        if(!float.IsFinite(min.sqrMagnitude)||!float.IsFinite(max.sqrMagnitude)||max.x<=min.x||max.y<=min.y||max.z<=min.z)throw new InvalidDataException("Invalid example initial extent");
                        initialFit=new Bounds((min+max)/2,max-min);
                    }
                    var floorFit=SourceFloorFit.Read(spatial?["floor_alignment"],(string)entry["source_sha256"]);
                    long? initialCursor=null;if(entry["initial_cursor"]!=null&&entry["initial_cursor"].Type!=JTokenType.Null){if(entry["initial_cursor"].Type!=JTokenType.String||!long.TryParse((string)entry["initial_cursor"],System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out var cursor))throw new InvalidDataException("Invalid initial recording cursor");initialCursor=cursor;}
                    var qualification=OptionalExampleObject(entry,"runtime_qualification");
                    bool runtimeQualified=false,distributionCleared=false;
                    if(qualification!=null){
                        if((int?)qualification["schema"]!=1)throw new InvalidDataException("Unknown bundled runtime qualification");
                        foreach(var pair in new[]{new[]{"source_sha256","source_sha256"},new[]{"replay_manifest_sha256","manifest_sha256"},new[]{"archive_sha256","archive_sha256"},new[]{"semantic_revision","semantic_manifest_sha256"},new[]{"portable_sha256","portable_sha256"}}){var value=(string)entry[pair[1]];if(!ExampleHash(value)||(string)qualification[pair[0]]!=value)throw new InvalidDataException("Bundled runtime qualification binding differs");}
                        var checks=qualification["checks"] as JObject;
                        runtimeQualified=qualification["runtime_qualified"]?.Type==JTokenType.Boolean&&(bool)qualification["runtime_qualified"]&&checks!=null&&new[]{"archive_integrity","bounded_replay","providers","replay","rendering","source_switching","cancellation","assistant_binding"}.All(check=>checks[check]?.Type==JTokenType.Boolean&&(bool)checks[check]);
                        distributionCleared=qualification["distribution_cleared"]?.Type==JTokenType.Boolean&&(bool)qualification["distribution_cleared"]&&ExampleHash((string)qualification["rights_evidence_sha256"]);
                        if(!(entry["required_features"] is JArray features)||features.Count>64||features.Any(feature=>feature.Type!=JTokenType.String||!LocalPackageFeatures().Contains((string)feature)))throw new InvalidDataException("Bundled provider requirements are unsupported");
                    }
                    result.Add(new BundledRecordingInfo{PresentationProfile=RecordingPresentationProfile.Read(entry["presentation_profile"],(string)entry["source_sha256"]),PrimaryViewId=(uint?)entry["primary_view_id"],DisplayOrder=(int?)entry["display_order"]??result.Count,InitialCursor=initialCursor,TrueSizeMetres=(bool?)entry["true_size_metres"]??false,RuntimeQualified=runtimeQualified,DistributionCleared=distributionCleared,FloorFit=floorFit,SpatialFit=fit,InitialSpatialFit=initialFit,Id=id,Title=(string)entry["title"]??id,Description=(string)entry["description"]??"",ThumbnailResource=(string)entry["thumbnail_resource"]??"",ArchiveFile=archive,ArchiveSha256=sha,ManifestIdentity=manifest,ArchiveBytes=packed,UnpackedBytes=unpacked,DurationSeconds=(double?)entry["duration_seconds"]??0,Preview=(bool?)entry["preview"]??false});
                }
                if(result.Count!=entries.Count)throw new InvalidDataException("Invalid bundled example entry");
                retireObsoleteBundledContent=root["retire_obsolete_content"]?.Type==JTokenType.Boolean&&(bool)root["retire_obsolete_content"]&&result.All(entry=>entry.RuntimeQualified);
                return bundledRecordings=result.AsReadOnly();
            }
        }
        static JObject OptionalExampleObject(JObject entry,string name)
        {
            var value=entry[name];
            if(value==null||value.Type==JTokenType.Null)return null;
            if(value is JObject result)return result;
            throw new InvalidDataException("Invalid bundled example "+name);
        }
        static bool ExampleHash(string value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        static string ExampleFileHash(string path)
        {
            using(var sha=SHA256.Create())using(var input=File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }
        BundledRecordingInfo activeExample;long sourcePresentationRequest;
        internal long SourcePresentationRequest=>sourcePresentationRequest;
        void ResetExamplePresentation(BundledRecordingInfo example){activeExample=example;WorkspacePanels?.ConfigureSourceAdmissionDefaults(ActivePresentationProfile.DefaultHiddenPaths);if(Manipulator!=null)Manipulator.TrueSizeScale=example?.TrueSizeMetres==true?(float?)1:null;}
        public string ActiveExampleId=>activeExample?.Id;
        public string ActiveExampleTitle=>UiLocalization.Text(activeExample?.Title);
        public string ActiveExampleDescription=>UiLocalization.Text(activeExample?.Description);
        float FitExtent(Bounds bounds)
        {
            if(ActiveSourceFloorFit==null||points.SpatialViews==null)return Mathf.Max(bounds.size.x,Mathf.Max(bounds.size.y,bounds.size.z));
            var basis=points.SpatialViews.FitBasisFor(points.SpatialViews.HeroView??0);var fitted=new Bounds();
            for(int i=0;i<8;i++){var q=basis.MultiplyPoint3x4(new Vector3((i&1)==0?bounds.min.x:bounds.max.x,(i&2)==0?bounds.min.y:bounds.max.y,(i&4)==0?bounds.min.z:bounds.max.z));if(i==0)fitted=new Bounds(q,Vector3.zero);else fitted.Encapsulate(q);}
            return Mathf.Max(fitted.size.x,Mathf.Max(fitted.size.y,fitted.size.z));
        }
        public RecordingPresentationProfile ActivePresentationProfile=>activeExample?.PresentationProfile??RecordingPresentationProfile.Default;
        public float InitialExampleScale=>ActivePresentationProfile.InitialContentMultiplier;
        public async Task OpenBundledRecordingAsync(BundledRecordingInfo recording,CancellationToken cancellation)
        {
            var entry=BundledRecordings.SingleOrDefault(e=>e.Id==recording?.Id&&e.ManifestIdentity==recording.ManifestIdentity)??throw new ArgumentException("Unknown bundled example",nameof(recording));
#if !DEVELOPMENT_BUILD && !UNITY_EDITOR
            // A complete=false export is admitted only through this pinned bundled receipt.
            // Ordinary imported/downloaded packages retain their existing completeness gate.
            if(!entry.PublicReleaseQualified)throw new InvalidOperationException("This recording is awaiting runtime qualification or redistribution clearance");
#endif
            var load = BeginExampleLoading(entry);
            string root=Path.Combine(ExampleCacheRoot,entry.Id,entry.ManifestIdentity);
            load.Set("installed_cache", Directory.Exists(root));
            try {
            await exampleExtraction.WaitAsync(cancellation);
            try
            {
                if(!Directory.Exists(root))await ExtractBundledExample(entry,root,cancellation,load);
                using (load.Measure("manifest_pin"))
                    if(ExampleFileHash(Path.Combine(root,"manifest.json"))!=entry.ManifestIdentity)throw new InvalidDataException("Bundled example cache identity differs from its pinned manifest");
            }
            finally{exampleExtraction.Release();}
            ConnectionWizard?.ReportOpeningProgress(.4f,UiLocalization.Text("Checking recording"));
            cancellation.ThrowIfCancellationRequested();var opening=OpenLocalPackageAsync(root,cancellation,entry.Preview,entry);long request=sourcePresentationRequest;
            await opening;cancellation.ThrowIfCancellationRequested();
            if(request!=sourcePresentationRequest||activeExample!=entry||LocalPackageIdentity!=entry.ManifestIdentity)throw new OperationCanceledException(cancellation);
            if(retireObsoleteBundledContent)_=RetireInactiveBundledCaches(entry);
            } catch (Exception error) {
                load.Set("error_type", error.GetType().Name);
                load.Complete(error is OperationCanceledException ? "cancelled" : "failed"); throw;
            }
        }
        async Task RetireInactiveBundledCaches(BundledRecordingInfo entry)
        {
            var owner=Session;long generation=owner?.SourceGeneration??-1,request=sourcePresentationRequest;
            bool Current()=>ReferenceEquals(Session,owner)&&generation==(owner?.SourceGeneration??-1)&&request==sourcePresentationRequest&&activeExample==entry;
            try{
                // Wait for the replacement's verified first scene to become usable; a failed/cancelled open never retires caches.
                for(int wait=0;wait<300&&Current()&&(!Ready||!motion.ContentReady||Loading);wait++)await Task.Delay(100);
                if(!Current()||!Ready||!motion.ContentReady||Loading)return;
                var catalogue=BundledRecordings.ToDictionary(row=>row.Id,row=>row.ManifestIdentity);var root=ExampleCacheRoot;
                await exampleExtraction.WaitAsync();
                try{if(Current())await Task.Run(()=>BundledCacheRetirement.Retire(root,catalogue,entry.ManifestIdentity,Current,CancellationToken.None));}
                finally{exampleExtraction.Release();}
            }catch(IOException){/* A later qualified opening can retry locked/disappearing obsolete cache entries. */}
            catch(UnauthorizedAccessException){/* Do not compromise the active replay for optional retirement. */}
        }
        async Task ExtractBundledExample(BundledRecordingInfo entry,string destination,CancellationToken cancellation,RerunXR.Client.ExampleLoadMetrics load)
        {
            string parent=Path.GetDirectoryName(destination);Directory.CreateDirectory(parent);
            string staging=Path.Combine(parent,".extract-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            string archive=Path.Combine(staging,"example.rxba.zst"),content=Path.Combine(staging,"package");
            try
            {
                Status="Preparing "+entry.Title+" for offline replay…";
                string source=Application.streamingAssetsPath.TrimEnd('/')+"/RerunXRExamples/"+entry.ArchiveFile;
#if UNITY_EDITOR
                if (!string.IsNullOrEmpty(editorExampleArchiveRoot)) source = Path.Combine(editorExampleArchiveRoot, entry.ArchiveFile);
#endif
                if(!source.Contains("://")&&!source.StartsWith("jar:",StringComparison.Ordinal))source=new Uri(source).AbsoluteUri;
                using(load.Measure("archive_copy"))
                using(var request=UnityWebRequest.Get(source))
                {
                    request.downloadHandler=new DownloadHandlerFile(archive);
                    var transfer=request.SendWebRequest();
                    try{while(!transfer.isDone){cancellation.ThrowIfCancellationRequested();ConnectionWizard?.ReportOpeningProgress(.1f*request.downloadProgress,UiLocalization.Text("Reading recording"));await Task.Yield();}}
                    catch{request.Abort();throw;}
                    if(request.result!=UnityWebRequest.Result.Success)throw new IOException("Could not read bundled "+entry.Title+" archive");
                }
                load.AddBytes("archive_copy",entry.ArchiveBytes);
                using (load.Measure("archive_extraction"))
                await Task.Run(()=>
                {
                    BundledReplayArchive.Extract(archive,content,entry.ArchiveBytes,entry.ArchiveSha256,
                        entry.UnpackedBytes,entry.ManifestIdentity,cancellation,value=>{if(!cancellation.IsCancellationRequested)ConnectionWizard?.ReportOpeningProgress(.1f+.3f*(float)value,UiLocalization.Text("Unpacking recording"));},metrics:load);
                    cancellation.ThrowIfCancellationRequested();Directory.Move(content,destination);
                },cancellation);
            }
            finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        }
    }
}
