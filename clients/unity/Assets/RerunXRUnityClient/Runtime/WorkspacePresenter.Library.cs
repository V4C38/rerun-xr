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
        RecordingLibrary recordingLibrary;
        IDisposable localLibraryLease;
        public RecordingLibrary LocalRecordingLibrary => recordingLibrary;
        void ConfigureLocalRecordingLibrary()
        {
            try
            {
                var installedFeatures = LocalPackageFeatures();
                // These retained providers still need package query/resource staging before installation can advertise them.
                installedFeatures.ExceptWith(new[]{"tensor_slices","graph_panels","geo_maps","state_timelines","bar_charts","component_mappings","table_panels","splats","volumes","volume_f16"});
                recordingLibrary ??= new RecordingLibrary(Path.Combine(Application.persistentDataPath, "Recordings"), installedFeatures);
                ConnectionWizard.ConfigureLocalLibrary(recordingLibrary.List, OpenInstalledRecordingAsync, recordingLibrary.DeleteAsync);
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
            }
            finally { lease?.Dispose(); }
        }
        async Task RetireLocalLibraryOnDestroyAsync()
        {
            var owner=Session;
            var work = localPreparationTask;
            if (work != null) try { await work; } catch (Exception) { }
            if(owner!=null)await owner.StopLocalPlotQueriesAsync();
            localPackageStore?.Dispose(); localPackageStore = null;
            localLibraryLease?.Dispose(); localLibraryLease = null;
        }
    }
}
