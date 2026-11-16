using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using UnityEngine;

namespace RerunXR.Presentation
{
    sealed class CaptureReplayTimeSource:RerunXR.Client.Replay.IReplayTimeSource {public long Ticks=>(long)(PresentationTime.Seconds*1000000000);public long Frequency=>1000000000;}

    public sealed partial class WorkspacePresenter
    {
        LocalPackageStore localPackageStore;
        SceneApplySystem localSceneApply;
        Task localPreparationTask;
        CancellationTokenSource localOpenCancellation;
        bool localPresentationFailed, localApplicationPaused, localFocusLost;
        void UpdateLocalSuspension()
        {
            Session?.SetLocalSuspended(localApplicationPaused||localFocusLost);
            if(localApplicationPaused||localFocusLost){AudioRenderer?.MuteImmediately();SaveLocalResume();}
        }
        public string LocalPackageIdentity => localPackageStore?.Manifest.Identity;

        static HashSet<string> LocalPackageFeatures() => new HashSet<string>(new[] { "tensor_rows_v1", "large_volume_f16", "table_rows_v1", "bar_rows_v1", "text_rows_v1", "component_rows_v1", "query_anchors_v1", "entity_attachments", "multi_view", "recorded_blueprint", "retained_placements", "instance_poses", "typed_depth", "rich_series", "capsule_dimensions", "line_radii", "transform_axes", "arrow_radii", "tensor_slices", "graph_panels", "geo_maps", "state_timelines", "bar_charts", "component_mappings", "table_panels", "splats", "volumes", "volume_f16" });

#if UNITY_EDITOR
        // Qualification observes the actual session before preparation; no alternate playback path.
        public event Action<RerunXRSession> EditorLocalSourceConfigured;
#endif
        public async Task OpenLocalPackageAsync(string path, CancellationToken cancellation, bool allowDiagnostics = false,BundledRecordingInfo example=null)
        {
            var load = example == null ? null : exampleLoadMetrics;
            if (example != null && (load == null || (string)load.Snapshot()["result"] != "opening" ||
                (string)load.Snapshot()["metadata"]?["manifest_sha256"] != example.ManifestIdentity)) load = BeginExampleLoading(example);
            long request=++sourcePresentationRequest;Onboarding?.SourceRequested();Onboarding?.BeginSampleIntroduction();
            if (!isActiveAndEnabled) throw new InvalidOperationException("Workspace is inactive");
            localOpenCancellation?.Cancel();
            var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            localOpenCancellation = opening;
            LocalPackageStore store = null;
            RerunXRSession owner = null;
            try
            {
                Status = UiLocalization.Text("Checking local recording…");
                var supported = LocalPackageFeatures();
                PackageManifest manifest;
                using (load?.Measure("manifest")) manifest = await Task.Run(() =>
                {
                    var file = new FileInfo(Path.Combine(path, "manifest.json"));
                    if (file.Length > PackageManifest.MaximumJsonBytes) throw new InvalidDataException("Manifest exceeds bound");
                    return new PackageManifest(File.ReadAllBytes(file.FullName), supported);
                }, opening.Token);
                if(example!=null&&manifest.Identity!=example.ManifestIdentity)throw new InvalidDataException("Example metadata does not match the selected recording");
                if (!manifest.Complete && !allowDiagnostics) throw new InvalidDataException("This recording is an incomplete development export");
                store = example != null && !UseLegacyExampleVerification
                    ? LocalPackageStore.OpenBundled(path, manifest, example.ManifestIdentity)
                    : new LocalPackageStore(path, manifest);
                store.LoadMetrics = load;
                if (!store.AuthenticateOnRead)
                    await store.VerifyAsync(opening.Token,value=>{if(!opening.IsCancellationRequested)ConnectionWizard?.ReportOpeningProgress(.4f+.4f*(float)value,UiLocalization.Text("Checking recording"));});
                opening.Token.ThrowIfCancellationRequested();
                ConnectionWizard?.ReportOpeningProgress(.8f,UiLocalization.Text("Preparing replay"));
                DerivedPosePlot posePlot=null;
                var poseFile=store.Manifest.Files.Values.SingleOrDefault(file=>file.Path=="presentation/camera-position.json");
                if(poseFile!=null){if(poseFile.Length>1024*1024)throw new InvalidDataException("Camera plot exceeds bound");posePlot=new DerivedPosePlot(JObject.Parse(System.Text.Encoding.UTF8.GetString(await store.ReadAsync(poseFile.Id,0,(int)poseFile.Length,opening.Token))));}
                using (load?.Measure("source_retirement")) {
                    var previous = recoveryTask;
                    CancelTransportRecovery();
                    if (gracefulStopTask != null) await gracefulStopTask;
                    if (previous != null) await previous;
                    opening.Token.ThrowIfCancellationRequested();
                    if (blockedTransport) throw new InvalidOperationException("The previous source has not finished shutting down");
                }
                recoveryOwner?.Dispose(); recoveryOwner = null; currentRecoveryAttempt = null;
                activeSourceResume = null; resumePoint = null; resumePanels = null; ClearRecoveryIntents();
                lifetime?.Cancel(); Session?.Dispose(); lifetime?.Dispose();
                lifetime = CancellationTokenSource.CreateLinkedTokenSource(opening.Token);
                ResetRecordingPresentation(example); points.Residency.ResetSource(); instances.ResetSource();
                owner = ConfigureSourceSession();
                if (load != null) { exampleLoadOwner = owner; exampleLoadRequest = request; }
                localPackageStore = store; store = null;arkitPosePlot=posePlot;arkitBlueprint=null;arkitPoseFrame=null;
                localSceneApply = new SceneApplySystem(this);
                owner.LocalCandidateChanging+=()=>localSceneApply?.Reset(owner);
                localPresentationFailed = false; stoppingRecovery = false;
#if UNITY_EDITOR
                EditorLocalSourceConfigured?.Invoke(owner);
#endif
                // Borrowed store stays owned here until jobs and renderer input loans retire.
                using (load?.Measure("initial_prepare")) {
                    localPreparationTask = owner.OpenLocalAsync(localPackageStore, lifetime.Token, timeSource: PresentationTime.Capturing?new CaptureReplayTimeSource():null, allowDiagnostics: allowDiagnostics, initialCursor: example?.InitialCursor);
                    await localPreparationTask;
                }
                if (Session != owner) throw new OperationCanceledException(opening.Token);
                UpdateLocalSuspension();
                ConnectionWizard?.ReportOpeningProgress(.9f,UiLocalization.Text("Preparing first frame"));
                Status = UiLocalization.Text("Preparing local recording…");
                dirty = true;
            }
            catch (Exception error)
            {
                load?.Set("error_type", error.GetType().Name);
                load?.Complete(error is OperationCanceledException ? "cancelled" : "failed");
                if(request==sourcePresentationRequest)Onboarding?.CancelSampleIntroduction();
                if (owner != null && Session == owner)
                {
                    ResetRecordingPresentation(); points.Residency.ResetSource(); instances.ResetSource();
                    owner.Dispose(); Session = null; localPackageStore?.Dispose(); localPackageStore = null;
                }
                throw;
            }
            finally
            {
                store?.Dispose();
                if (ReferenceEquals(localOpenCancellation, opening)) localOpenCancellation = null;
                // lifetime is linked to this token while local replay is active. Disposal removes
                // upstream registrations, but does not cancel that source on successful opening.
                opening.Dispose();
            }
        }

        void CancelLocalOpening()
        {
            exampleLoadMetrics?.Complete("cancelled");
            localOpenCancellation?.Cancel();
            GetComponent<TimelinePointerInput>()?.CancelCapturedInput();Manipulator?.Release();AudioRenderer?.MuteImmediately();
            CancelTransportRecovery();
            Ready=false;motion.HideImmediately();motion.ContentReady=false;panelMotion?.HideImmediately();MapBase?.HideImmediately();GetComponent<WristTimeline>()?.HideImmediately();
            ResetRecordingPresentation();
        }

        bool LocalPresentationPending => Session?.IsLocal==true && Session.PendingLocalFrame!=null;
        void UpdateLocalReplay()
        {
            var session = Session;
            if (session?.IsLocal != true || stoppingRecovery || localPresentationFailed || localSceneApply == null) return;
            if(session.LocalSuspended)return;
            session.PumpLocalClock();
            ObserveLocalClockPresentation();
            if (localPreparationTask != null)
            {
                if (!localPreparationTask.IsCompleted && session.PendingLocalFrame == null) return;
                if (localPreparationTask.IsCompleted)
                {
                    if (localPreparationTask.IsFaulted)
                    {
                        FailLocalPresentation(localPreparationTask.Exception.GetBaseException());return;
                    }
                    localPreparationTask = null;
                }
            }
            try
            {
                if(localPreparationTask==null && Ready && lifetime!=null && session.LocalPlayingIntent)
                    localPreparationTask=session.AdvanceLocalAsync(lifetime.Token);
                var ahead=session.FutureLocalFrame;
                images.PrepareAheadImages(ahead==null?Array.Empty<ulong>():ahead.Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct(),ahead?.Blobs);
                var candidate = session.PendingLocalFrame;
                if (candidate != null)
                {
                    // Start useful work on the replacement in this same owner update.
                    // Returning here can keep replacing an unstaged candidate forever.
                    if(!localSceneApply.IsStaging(candidate)&&session.CoalesceOverdueLocalPresentation(beforeStaging:true))
                        candidate=session.PendingLocalFrame;
                    images.Playing = false; depths.Playing = false;
                    bool staged;
                    using(exampleLoadMetrics?.Measure("renderer_staging"))
                    using(new ReplayTrace.Scope(ReplayStage.GpuStage,session.SourceGeneration,session.QueryGeneration))
                        staged=localSceneApply.Stage(session,candidate,(motion.manipulating?2:6)*1024*1024);
                    if(!staged)return;
                    bool initial = !Ready;
                    session.MarkLocalCandidateStaged(session.SceneRevision);
                    if(session.CoalesceOverdueLocalPresentation())return;
                    if(!session.LocalCandidateDue)return;
                    localSceneApply.Reset(session);
                    session.CommitLocalPresentation(session.SceneRevision);ObserveTimelinePresentation();
                    var spatial = (session.Blueprint["views"] as JArray)?.FirstOrDefault(value => (string)value["class"] == "Spatial3D" && value["view_coordinates"] != null);
                    points.wireToUnity = Axes((string)spatial?["view_coordinates"] ?? "RDF");
                    PanelMotion.SetPreferenceViews(PresentationBlueprint,activeExample?.PrimaryViewId);
                    Ready = true; dirty = true;
                    if (initial)
                    {
                        ConfigureApplicationSettings(); ResetLoadGovernor();
                        ConnectionWizard?.DismissPresented();
                    }
                    // Reuse the now-free single lookahead slot in this owner update;
                    // waiting for the next Update adds a frame at every state boundary.
                    if(localPreparationTask==null&&lifetime!=null&&session.LocalPlayingIntent)
                        localPreparationTask=session.AdvanceLocalAsync(lifetime.Token);
                }
                // Buffering freezes the clock; it must not block the lookahead that can
                // clear that condition. Candidate staging still enforces renderer admission.
                else if (localPreparationTask==null && Ready && (!Loading || session.LocalBuffering) && lifetime != null)
                    localPreparationTask = session.AdvanceLocalAsync(lifetime.Token);
            }
            catch (Exception error)
            {
                FailLocalPresentation(error);
            }
        }

        void FailLocalPresentation(Exception error)
        {
            if(localPresentationFailed)return;
            exampleLoadMetrics?.Set("error_type", error.GetType().Name);
            exampleLoadMetrics?.Complete("failed");
            localPresentationFailed=true;Ready=false;
            Status=PresentationError=error.Message;
            AudioRenderer?.MuteImmediately();
            // Keep the failed source owned until the normal retirement path drains it,
            // but release introduction/menu suppression immediately for recovery.
            Onboarding?.CancelSampleIntroduction();motion.OpeningHeld=false;
            EnsureConnectionWizard();ConnectionWizard.ReportFailure(error.Message);
        }

        async Task StopLocalBeforeCloseAsync(RerunXRSession owner)
        {
            if(Session==owner)SaveLocalResume();
            lifetime?.Cancel();
            var work = localPreparationTask;
            if (work != null) try { await work; } catch (Exception) { }
            if (Session != owner) return;
            await owner.StopLocalQueriesAsync();
            if (!recoveryDestroyed)
            {
                ResetRecordingPresentation(); points.Residency.ResetSource(); instances.ResetSource();
                var drain=images.WaitForSourceIdleAsync();
                if(await Task.WhenAny(drain,Task.Delay(3000))!=drain){blockedTransport=true;Status="Image decoding did not retire before the source changed";throw new IOException(Status);}
                await drain;
                owner.ReleasePresentationResources("local-cpu-inputs");
            }
            owner.Dispose(); Session = null;
            localPackageStore?.Dispose(); localPackageStore = null;
            localLibraryLease?.Dispose(); localLibraryLease = null;localInstalledIdentity=null;
            localPreparationTask = null; localSceneApply = null;
        }
    }
}
