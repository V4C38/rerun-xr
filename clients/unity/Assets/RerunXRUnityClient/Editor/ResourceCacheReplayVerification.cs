#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Real served recording -> cold network resources -> reconnect disk reuse -> unchanged production mesh GPU bytes.</summary>
    [InitializeOnLoad]
    public static class ResourceCacheReplayVerification
    {
        const string Active = "rerunxr.resource-cache.active", Deadline = "rerunxr.resource-cache.deadline";
        static int stage, stable, gpuChecks, pointerChecks;
        static long target, revision, startingQuota;
        static ulong[] resources;
        static string store, timeline;
        static RerunXRSession first;
        static Task request;
        static string Output => Environment.GetEnvironmentVariable("RERUN_XR_CACHE_OUTPUT") ?? Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"resource-cache");
        static ResourceCacheReplayVerification() { EditorApplication.update += Update; }
        static void Need(bool value, string why) { if (!value) throw new InvalidOperationException("Persistent resource replay: " + why); }
        public static void Run()
        {
            Need(long.TryParse(Environment.GetEnvironmentVariable("RERUN_XR_CACHE_TIME"), NumberStyles.Integer,CultureInfo.InvariantCulture,out target),"set the independent actual-recording cursor in RERUN_XR_CACHE_TIME");
            var isolated = Environment.GetEnvironmentVariable("RERUN_XR_RESOURCE_CACHE_DIR");
            Need(!string.IsNullOrWhiteSpace(isolated) && !Directory.Exists(isolated),"use a new isolated Editor cache path");
            Directory.CreateDirectory(Output); WalkingSkeletonBuild.Configure(); EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true); SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(8).Ticks.ToString(CultureInfo.InvariantCulture)); EditorApplication.isPaused = false; EditorApplication.isPlaying = true;
        }
        static void Seek(WorkspacePresenter p)
        {
            if (target == 0) target = long.Parse(Environment.GetEnvironmentVariable("RERUN_XR_CACHE_TIME"),CultureInfo.InvariantCulture);
            timeline = p.Session.ActiveTimeline.name; revision = p.Session.SceneRevision; stable = 0;
            request = p.Session.SendAsync(new { type="time_request",timeline,t=target,mode="paused" },CancellationToken.None);
        }
        static bool Settled(WorkspacePresenter p) => p.Ready && !p.Loading && p.Session.SceneRevision > revision && p.Session.Scene.MatchesCursor(timeline,target) && p.motion.Opacity > .98f && ++stable >= 8;
        static void Update()
        {
            if (!SessionState.GetBool(Active,false)) return;
            try {
                Need(DateTime.UtcNow.Ticks < long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout stage " + stage);
                if (!EditorApplication.isPlaying) return;
                var p = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                if(p!=null)Need(p.Status==null||!p.Status.StartsWith("request_failed:",StringComparison.Ordinal),p.Status??"source admission");
                if (p == null || p.Session?.Recording == null || p.Session.ActiveTimeline == null) return;
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError ?? "presentation failure");
                if (request != null) { if (!request.IsCompleted) return; request.GetAwaiter().GetResult(); request = null; }
                if (stage == 0) { Need(p.PersistentResources != null,"composition cache unavailable"); store = (string)p.Session.Recording["store_id"]; first = p.Session; Seek(p); stage = 1; return; }
                if (stage == 1) {
                    if (!Settled(p)) return;
                    resources = p.Session.Scene.Representations.Where(e=>e.kind=="mesh"||e.kind=="grid_map"||e.kind=="voxel_grid"||e.kind=="volume").SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().Where(id=>{var bytes=p.Session.Blobs.Get(id);return bytes!=null&&DiskResourceCache.Supported(BinaryHeader.Read(bytes).FourCC);}).ToArray();
                    Need(resources.Length > 0 && p.Session.ResourceNetworkRequests > 0,"no cold admitted source resources");
                    VerifyGpu(p); request = p.PersistentResources.FlushAsync(); stage = 2; return;
                }
                if (stage == 2) { Need(p.PersistentResources.EntryCount >= resources.Length,"cold source resources were not persisted"); p.Connect(); stage = 3; return; }
                if (stage == 3) { if (ReferenceEquals(first,p.Session)) return; Need((string)p.Session.Recording["store_id"]==store,"recording identity changed"); Seek(p); stage = 4; return; }
                if (stage == 4) {
                    if (!Settled(p)) return;
                    Need(resources.All(id=>p.Session.Blobs.Get(id)!=null&&p.Session.WasResourceLoadedFromDisk(id)),"reconnect did not replay every admitted captured resource from disk");
                    VerifyGpu(p); p.ShowConnectionWizard(); p.ConnectionWizard.ShowSettings(); Click(p,"resource-cache");
                    Need(p.ConnectionWizard.Page=="resource-cache","resource cache page did not open");
                    startingQuota=p.PersistentResources.QuotaBytes; Click(p,"cache-quota"); stage=41; return;
                }
                if (stage == 41 || stage == 42) {
                    if (p.ResourceCacheQuotaPending) return;
                    Need(p.PersistentResources.QuotaBytes!=startingQuota,"XR quota did not apply");
                    Click(p,"cache-quota"); stage++; return;
                }
                if (stage == 43) {
                    if (p.ResourceCacheQuotaPending) return;
                    Need(p.PersistentResources.QuotaBytes==startingQuota,"XR quota cycle did not restore configured bytes");
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"resource-cache-settings.png"));
                    Click(p,"cache-enabled"); Need(!p.PersistentResources.Enabled,"XR optout did not apply");
                    Click(p,"cache-clear"); stage=5; return;
                }
                if (stage == 5) {
                    if (p.ConnectionWizard.ResourceCacheBusy) return;
                    Need(p.PersistentResources.EntryCount==0,"explicit clear retained disk entries");
                    Need(resources.All(id=>p.Session.Blobs.Get(id)!=null),"clear/optout evicted active memory resources"); VerifyGpu(p);
                    Click(p,"cache-enabled"); Need(p.PersistentResources.Enabled,"XR optin did not restore cache");
                    Directory.CreateDirectory(Output); File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject { ["result"]="passed",["store_id"]=store,["cursor"]=target,["reused_original_blob_ids"]=new JArray(resources.Select(v=>v.ToString(CultureInfo.InvariantCulture))),["cache_hits"]=p.Session.ResourceCacheHits,["gpu_payload_checks"]=gpuChecks,["production_pointer_checks"]=pointerChecks,["scope"]="immutable mesh/material/volume resources; temporal camera/point traffic remains networked",["hardware_verified"]=false }.ToString());
                    SessionState.SetBool(Active,false); Debug.Log("RERUN_XR_RESOURCE_CACHE_REPLAY_PASS"); EditorApplication.Exit(0);
                }
            } catch (Exception error) {
                SessionState.SetBool(Active,false); Directory.CreateDirectory(Output); File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString()}.ToString()); Debug.LogException(error); EditorApplication.Exit(1);
            }
        }
        static void Click(WorkspacePresenter p,string control)
        {
            var wizard=p.ConnectionWizard;
            Need(wizard!=null&&wizard.Interactive&&wizard.TryControlRect(control,out _),"missing XR control "+control);
            wizard.TryControlRect(control,out var rect);
            var ray=new Ray(wizard.transform.TransformPoint(new Vector3(rect.center.x,rect.center.y,-100)),wizard.transform.forward);
            var input=UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>(); Need(input!=null,"production pointer missing");
            input.SubmitRay(ray,true,2); input.SubmitRay(ray,false,2); pointerChecks++;
        }
        static void VerifyGpu(WorkspacePresenter p)
        {
            int checkedNow = 0;
            foreach (var id in resources ?? Array.Empty<ulong>()) {
                var frame = p.Session.Blobs.Get(id); if (frame == null || BinaryHeader.Read(frame).FourCC != "MESH") continue;
                var resource = p.points.Residency.Mesh(id); Need(resource != null,"production mesh is not resident");
                var words = new uint[(frame.Length-BinaryHeader.Size)/4]; resource.Buffer.GetData(words); var actual = new byte[words.Length*4]; Buffer.BlockCopy(words,0,actual,0,actual.Length);
                Need(actual.SequenceEqual(frame.Skip(BinaryHeader.Size)),"production GPU mesh bytes differ after disk replay"); checkedNow++;
            }
            Need(checkedNow>0,"actual source supplied no production mesh GPU proof"); gpuChecks += checkedNow;
        }
    }
}
#endif
