using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        ExampleLoadMetrics exampleLoadMetrics;
        RerunXRSession exampleLoadOwner;
        long exampleLoadRequest = -1;
        public JObject LastExampleLoadMetrics => exampleLoadMetrics?.Snapshot();

        ExampleLoadMetrics BeginExampleLoading(BundledRecordingInfo entry)
        {
            exampleLoadMetrics?.Complete("superseded");
            var metrics = new ExampleLoadMetrics();
            metrics.Set("example_id", entry.Id); metrics.Set("manifest_sha256", entry.ManifestIdentity);
            metrics.Set("archive_sha256", entry.ArchiveSha256); metrics.Set("archive_bytes", entry.ArchiveBytes);
            metrics.Set("unpacked_bytes", entry.UnpackedBytes);
            metrics.Set("authentication", UseLegacyExampleVerification ? "full" : "on_demand");
            exampleLoadMetrics = metrics; exampleLoadOwner = null; exampleLoadRequest = -1;
            return metrics;
        }
        void ObserveExampleLoading()
        {
            if (exampleLoadMetrics == null || exampleLoadOwner == null || !ReferenceEquals(Session, exampleLoadOwner) ||
                exampleLoadRequest != sourcePresentationRequest || !Ready || !motion.ContentReady) return;
            exampleLoadMetrics.Set("source_generation", Session.SourceGeneration);
            exampleLoadMetrics.Set("stage_calls", localSceneApply?.StageCallCount ?? 0);
            exampleLoadMetrics.Set("last_stage_blockers", localSceneApply?.LastBlockers ?? "");
            exampleLoadMetrics.Set("initial_resource_bytes", Session.Blobs.Bytes);
            exampleLoadMetrics.Set("physical_hash_scan_bytes", localPackageStore?.HashBytesRead ?? 0);
            exampleLoadMetrics.Set("physical_range_read_bytes", localPackageStore?.RangeBytesRead ?? 0);
            exampleLoadMetrics.Set("loader_dismissal", "Ready && motion.ContentReady");
            exampleLoadMetrics.Complete("ready");
        }
        bool UseLegacyExampleVerification
        {
            get {
#if UNITY_EDITOR
                return editorLegacyExampleVerification;
#else
                return false;
#endif
            }
        }
        string ExampleCacheRoot
        {
            get {
#if UNITY_EDITOR
                if (!string.IsNullOrEmpty(editorExampleCacheRoot)) return editorExampleCacheRoot;
#endif
                return Path.Combine(Application.persistentDataPath, "BundledRecordings");
            }
        }
#if UNITY_EDITOR
        string editorExampleCacheRoot, editorExampleArchiveRoot, editorExampleIndexPath;
        bool editorLegacyExampleVerification;
        /// <summary>Qualification-only inputs; normal application cache and authentication remain unchanged.</summary>
        public void EditorConfigureExampleLoading(string indexPath, string archives, string cache, bool legacy)
        {
            editorExampleIndexPath = string.IsNullOrEmpty(indexPath) ? null : Path.GetFullPath(indexPath);
            editorExampleArchiveRoot = string.IsNullOrEmpty(archives) ? null : Path.GetFullPath(archives);
            editorExampleCacheRoot = Path.GetFullPath(cache);
            editorLegacyExampleVerification = legacy; bundledRecordings = null;
        }
#endif
    }
}
