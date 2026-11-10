using System;
using System.Threading.Tasks;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<bool> cacheEnabled;
        Action<bool> setCacheEnabled;
        Func<int> cacheQuota;
        Action<int> setCacheQuota;
        Func<string> cacheStatus;
        Func<Task> clearCache;
        bool clearingCache;
        public bool ResourceCacheBusy => clearingCache;
        public void ConfigureResourceCache(Func<bool> enabled, Action<bool> setEnabled, Func<int> quotaMiB, Action<int> setQuotaMiB, Func<string> status, Func<Task> clear)
        {
            cacheEnabled = enabled; setCacheEnabled = setEnabled; cacheQuota = quotaMiB; setCacheQuota = setQuotaMiB; cacheStatus = status; clearCache = clear;
        }
        public void RefreshResourceCacheControls() { if (page == "resource-cache" && isActiveAndEnabled) Show("resource-cache"); }
        void DrawResourceCache()
        {
            SetMessage(UiLocalization.Text("Optional disk copies of immutable recording resources."));
            Label(cacheStatus?.Invoke() ?? UiLocalization.Text("Cache is unavailable on this device."), new Rect(-330,124,660,112));
            Button("cache-enabled", UiLocalization.Text("Resource cache: ") + ((cacheEnabled?.Invoke() ?? false) ? UiLocalization.Text("On") : UiLocalization.Text("Off")), new Rect(-330,16,660,64), () => { setCacheEnabled?.Invoke(!(cacheEnabled?.Invoke() ?? false)); Show("resource-cache"); });
            var quota = cacheQuota?.Invoke() ?? 512;
            Button("cache-quota", UiLocalization.Text("Disk quota: ") + quota + UiLocalization.Text(" MiB · change"), new Rect(-330,-60,660,64), () => { var current = cacheQuota?.Invoke() ?? 512; setCacheQuota?.Invoke(current == 256 ? 512 : current == 512 ? 1024 : 256); Show("resource-cache"); });
            Button("cache-clear", clearingCache ? UiLocalization.Text("Clearing…") : UiLocalization.Text("Clear stored recording resources"), new Rect(-330,-136,660,64), ClearResourceCache);
            Label(UiLocalization.Text("Turning off stops future reads/writes. Clear removes disk copies; the current scene stays visible. Failed disk operations fall back to the host."), new Rect(-330,-264,660,104));
            Button("back", UiLocalization.Text("Back"), new Rect(-300,-248,600,38), () => Show("settings"));
        }
        async void ClearResourceCache()
        {
            if (clearingCache || clearCache == null) return;
            clearingCache = true; Show("resource-cache");
            string failure = null;
            try { await clearCache(); }
            catch (Exception error) { failure = "Cache clear failed: " + error.Message; }
            finally { clearingCache = false; if (this != null && page == "resource-cache") { Show("resource-cache"); if (failure != null) SetMessage(failure); } }
        }
    }
}
