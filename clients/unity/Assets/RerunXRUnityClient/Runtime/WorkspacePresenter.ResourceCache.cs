using System;
using System.IO;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        DiskResourceCache diskResources;
        string diskResourceFallback;
        bool diskResourceInitialized;
        public bool ResourceCacheQuotaPending { get; private set; }
        const string CacheEnabledKey = "rerunxr.resource-cache.enabled";
        const string CacheQuotaKey = "rerunxr.resource-cache.mib";
        public DiskResourceCache PersistentResources => EnsurePersistentResources();
        int CacheQuotaMiB { get { var value = PlayerPrefs.GetInt(CacheQuotaKey,512); return value == 256 || value == 512 || value == 1024 ? value : 512; } }
        bool CacheEnabled => PlayerPrefs.GetInt(CacheEnabledKey,1) != 0;
        DiskResourceCache EnsurePersistentResources()
        {
            if (diskResourceInitialized) return diskResources;
            diskResourceInitialized = true;
            try {
                string root;
                if (Application.isEditor) {
                    root = Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
                    if (string.IsNullOrWhiteSpace(root)) { diskResourceFallback = "Editor cache disabled: set RERUN_XR_BUILDS to the external SSD."; return null; }
                } else root = Application.persistentDataPath;
                var path = Path.Combine(root,"rerun-xr-resource-cache-v1");
                if (Application.isEditor) { var proofPath = Environment.GetEnvironmentVariable("RERUN_XR_RESOURCE_CACHE_DIR"); if (!string.IsNullOrWhiteSpace(proofPath)) path = Path.GetFullPath(proofPath); }
                diskResources = new DiskResourceCache(path,new ResourceCacheOptions { QuotaBytes = (long)CacheQuotaMiB * 1024 * 1024, Enabled = CacheEnabled });
                diskResources.Enabled = CacheEnabled;
            } catch (Exception error) when (error is IOException || error is ArgumentException || error is UnauthorizedAccessException) { diskResourceFallback = UiLocalization.Text("Disk cache unavailable; memory caching remains active."); }
            return diskResources;
        }
        void ConfigureResourceCacheWizard()
        {
            ConnectionWizard.ConfigureResourceCache(() => diskResources != null ? diskResources.Enabled : CacheEnabled, value => { SaveDeviceBoolean(CacheEnabledKey,value); if (EnsurePersistentResources() != null) diskResources.Enabled = value; },
                () => diskResources != null ? (int)(diskResources.QuotaBytes/(1024*1024)) : CacheQuotaMiB,
                value => { if (!ResourceCacheQuotaPending) _ = UpdateDiskQuota(value); },
                () => { var cache = EnsurePersistentResources(); return cache == null ? diskResourceFallback : (ResourceCacheQuotaPending ? "Applying disk quota…\n" : "") + cache.Status + "\n" + cache.EntryCount + UiLocalization.Text(" resources · ") + (cache.ResidentBytes / (1024*1024)) + UiLocalization.Text(" MiB stored · ") + (cache.StagedBytes / 1024) + UiLocalization.Text(" KiB staging"); },
                () => EnsurePersistentResources()?.ClearAsync() ?? Task.CompletedTask);
        }
        async Task UpdateDiskQuota(int mib)
        {
            ResourceCacheQuotaPending = true;
            try {
                if (EnsurePersistentResources() != null) await diskResources.SetQuotaAsync((long)mib*1024*1024);
                try { PlayerPrefs.SetInt(CacheQuotaKey,mib); PlayerPrefs.Save(); }
                catch (PlayerPrefsException) { Status = UiLocalization.Text("Cache quota applies now but could not be saved."); }
            } catch (Exception error) { if (this != null) Status = UiLocalization.Text("Cache quota could not be applied: ") + error.Message; }
            finally { ResourceCacheQuotaPending = false; if (this != null) ConnectionWizard?.RefreshResourceCacheControls(); }
        }
    }
}
