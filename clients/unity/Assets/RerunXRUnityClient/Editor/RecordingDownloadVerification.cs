using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation.Connectivity;
using UnityEngine.UI;
using RerunXR.Client.Packages;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class RecordingDownloadVerification
    {
        const string Active="rerunxr.download.verify";
        static RecordingDownloadVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);
            Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;
        }
        static void Update(){if(EditorApplication.isPlaying&&SessionState.GetBool(Active,false)){SessionState.SetBool(Active,false);Verify();}}
        static async void Verify()
        {
            string output=Environment.GetEnvironmentVariable("RERUN_XR_TEST_DOWNLOAD_OUTPUT");
            try
            {
                if(string.IsNullOrEmpty(output))throw new InvalidOperationException("Explicit verification output required");
                Directory.CreateDirectory(output);
                var obj=new GameObject("Recording download verification");
                var downloader=obj.AddComponent<RecordingDownload>();
                var library=new RecordingLibrary(Path.Combine(output,"library"),new HashSet<string>{"scene_v1"});
                var prefix=new Uri(Environment.GetEnvironmentVariable("RERUN_XR_TEST_DOWNLOAD_URL"));
                string identity=Environment.GetEnvironmentVariable("RERUN_XR_TEST_DOWNLOAD_IDENTITY");
                var catalogue=await downloader.LoadCatalogueAsync(new Uri(prefix,"catalogue.json"),CancellationToken.None);
                if(catalogue.Entries.Count!=2||catalogue.Entries[0].Identity!=identity)throw new InvalidOperationException("HTTP catalogue identity differs");
                var theme=AssetDatabase.LoadAssetAtPath<RerunTheme>("Assets/RerunXRUnityClient/Settings/RerunTheme.asset");
                var chooserObject=new GameObject("Catalogue chooser",typeof(RectTransform));var chooser=chooserObject.AddComponent<ConnectWizard>();
                chooser.Initialize(theme,(credentials,cancellation)=>throw new InvalidOperationException("Offline catalogue attempted a host connection"));
                chooser.ConfigureLocalLibrary(library.List,(installed,cancellation)=>Task.CompletedTask,library.DeleteAsync);
                await downloader.InstallAsync(library,catalogue.Entries[0],CancellationToken.None);
                var recording=library.List().Single();chooser.ShowLocalLibrary();
                if(chooser.TryControlRect("browse-examples",out _)||chooser.TryControlRect("browse-recordings",out _))throw new InvalidOperationException("Removed catalogue UI route remains");
                if(!chooser.TryControlRect("local-open-0",out _))throw new InvalidOperationException("Verified installed recording is absent from Local replays");
                if(library.List().Count!=1||recording.Manifest.Identity!=identity)throw new InvalidOperationException("Installed recording identity differs");
                string timeline=recording.Manifest.Timelines.First();
                library.SaveResume(identity,new RecordingResumeState(timeline,long.MinValue,.5));
                library.SaveResume(identity,new RecordingResumeState(timeline,long.MaxValue,2));
                var resume=new RecordingLibrary(Path.Combine(output,"library"),new HashSet<string>{"scene_v1"}).ReadResume(identity);
                if(resume==null||resume.Timeline!=timeline||resume.Cursor!=long.MaxValue||resume.Speed!=2)throw new InvalidOperationException("Unity resume preferences lost exact state");
                // Second install verifies disk data and fetches only the manifest, never payload files.
                await downloader.InstallAsync(library,catalogue.Entries[0],CancellationToken.None);
                var wrong=await downloader.LoadCatalogueAsync(new Uri(prefix,"wrong-catalogue.json"),CancellationToken.None);
                bool metadataRejected=false;try{await downloader.InstallAsync(library,wrong.Entries[0],CancellationToken.None);}catch(InvalidDataException){metadataRejected=true;}
                if(!metadataRejected)throw new InvalidOperationException("Catalogue/manifest mismatch accepted");
                await library.DeleteAsync(identity,CancellationToken.None);
                bool rejected=false;
                try { await downloader.InstallAsync(library,new Uri(prefix,"corrupt/"),identity,CancellationToken.None); }
                catch(InvalidDataException) { rejected=true; }
                if(!rejected||library.List().Count!=0)throw new InvalidOperationException("Corrupt HTTP package was advertised offline");
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,identity,file_backed_http=true,atomic_install=true,exact_resume_persistence=true,installed_recording_ui=true,removed_catalogue_routes=true,catalogue_manifest_agreement=true,corrupt_download_rejected=true,hardware_verified=false},Formatting.Indented));
                UnityEngine.Object.DestroyImmediate(chooserObject);UnityEngine.Object.DestroyImmediate(obj);
                EditorApplication.Exit(0);
            }
            catch(Exception error)
            {
                if(!string.IsNullOrEmpty(output))File.WriteAllText(Path.Combine(output,"failure.txt"),error.ToString());
                Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
    }
}
