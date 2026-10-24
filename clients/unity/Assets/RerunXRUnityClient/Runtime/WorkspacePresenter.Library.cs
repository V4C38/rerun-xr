using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Packages;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        [Tooltip("Direct HTTPS catalogue JSON URL. Installed recordings never require this service.")]
        public string recordingCatalogueUrl="";
        RecordingDownload recordingDownloader;
        RecordingLibrary recordingLibrary;
        IDisposable localLibraryLease;
        string localInstalledIdentity;
        public RecordingLibrary LocalRecordingLibrary => recordingLibrary;
        void ConfigureLocalRecordingLibrary()
        {
            try
            {
                var installedFeatures = LocalPackageFeatures();
                // These retained providers still need package query/resource staging before installation can advertise them.
                installedFeatures.ExceptWith(new[]{"tensor_slices","graph_panels","geo_maps","state_timelines","component_mappings","splats","volumes","volume_f16"});
                recordingLibrary ??= new RecordingLibrary(Path.Combine(Application.persistentDataPath, "Recordings"), installedFeatures);
                ConnectionWizard.ConfigureLocalLibrary(recordingLibrary.List, OpenInstalledRecordingAsync, recordingLibrary.DeleteAsync);
                ConnectionWizard.ConfigureBundledExamples(()=>BundledRecordings,OpenBundledRecordingAsync);
#if DEVELOPMENT_BUILD || UNITY_EDITOR
                // Explicitly opt in by preloading this app-private directory. Never install or
                // relabel an incomplete export as a qualified offline recording.
                var preview=Path.Combine(Application.persistentDataPath,"DevelopmentRecordings","preloaded");
                if(File.Exists(Path.Combine(preview,"manifest.json")))
                    ConnectionWizard.ConfigureDevelopmentRecording(cancellation=>OpenLocalPackageAsync(preview,cancellation,true));
#endif
                recordingDownloader??=GetComponent<RecordingDownload>()??gameObject.AddComponent<RecordingDownload>();
                ConnectionWizard.ConfigureCatalogue(
                    cancellation=>string.IsNullOrWhiteSpace(recordingCatalogueUrl)?Task.FromException<RecordingCatalogue>(new InvalidOperationException("Examples are not configured for this build. Installed recordings remain available offline.")):recordingDownloader.LoadCatalogueAsync(RecordingCatalogue.DownloadUri(recordingCatalogueUrl),cancellation),
                    (entry,cancellation,progress)=>recordingDownloader.InstallAsync(recordingLibrary,entry,cancellation,progress),installedFeatures);
            }
            catch (Exception error) { Status = "Recording library: " + error.Message; }
        }
        public async Task OpenInstalledRecordingAsync(InstalledRecording recording, CancellationToken cancellation)
        {
            var lease = recordingLibrary.Pin(recording.Manifest.Identity);
            try
            {
                // Resolve through the library, rather than accepting a caller-supplied path for this identity.
                var installed = recordingLibrary.List().Single(r => r.Manifest.Identity == recording.Manifest.Identity);
                await OpenLocalPackageAsync(installed.Path, cancellation);
                if (LocalPackageIdentity != installed.Manifest.Identity) throw new OperationCanceledException(cancellation);
                localLibraryLease?.Dispose(); localLibraryLease = lease; lease = null;
                localInstalledIdentity=installed.Manifest.Identity;
                StartRecordingThumbnailCapture(localInstalledIdentity);
                var resume=recordingLibrary.ReadResume(localInstalledIdentity);
                var definition=resume==null?null:Session.Timelines.SingleOrDefault(t=>t.name==resume.Timeline);
                if(definition!=null&&resume.Cursor>=definition.Bounds.Start&&resume.Cursor<=definition.Bounds.End&&(!definition.IsNavigation||resume.Speed==1))
                {
                    await Session.SetSpeedAsync(resume.Speed,cancellation);
                    await Session.SeekAsync(resume.Timeline,resume.Cursor,cancellation,false);
                }
            }
            finally { lease?.Dispose(); }
        }
        void SaveLocalResume()
        {
            if(recordingLibrary==null||localInstalledIdentity==null||LocalPackageIdentity!=localInstalledIdentity||Session?.LocalPresentationCoversCursor!=true)return;
            try
            {
                var time=Session.Timeline.Current;
                recordingLibrary.SaveResume(localInstalledIdentity,new RecordingResumeState(time.timeline,time.t,time.speed));
            }
            catch(Exception error){Debug.LogWarning("Could not save recording position: "+error.Message);}
        }
        async Task RetireLocalLibraryOnDestroyAsync()
        {
            var owner=Session;
            var work = localPreparationTask;
            if (work != null) try { await work; } catch (Exception) { }
            if(owner!=null)await owner.StopLocalQueriesAsync();
            localPackageStore?.Dispose(); localPackageStore = null;
            localLibraryLease?.Dispose(); localLibraryLease = null;localInstalledIdentity=null;
        }
    }
}
