using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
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
                var recording=await downloader.InstallAsync(library,prefix,identity,CancellationToken.None);
                if(library.List().Count!=1||recording.Manifest.Identity!=identity)throw new InvalidOperationException("Installed recording identity differs");
                string timeline=recording.Manifest.Timelines.First();
                library.SaveResume(identity,new RecordingResumeState(timeline,long.MinValue,.5));
                library.SaveResume(identity,new RecordingResumeState(timeline,long.MaxValue,2));
                var resume=new RecordingLibrary(Path.Combine(output,"library"),new HashSet<string>{"scene_v1"}).ReadResume(identity);
                if(resume==null||resume.Timeline!=timeline||resume.Cursor!=long.MaxValue||resume.Speed!=2)throw new InvalidOperationException("Unity resume preferences lost exact state");
                // Second install verifies disk data and fetches only the manifest, never payload files.
                await downloader.InstallAsync(library,prefix,identity,CancellationToken.None);
                await library.DeleteAsync(identity,CancellationToken.None);
                bool rejected=false;
                try { await downloader.InstallAsync(library,new Uri(prefix,"corrupt/"),identity,CancellationToken.None); }
                catch(InvalidDataException) { rejected=true; }
                if(!rejected||library.List().Count!=0)throw new InvalidOperationException("Corrupt HTTP package was advertised offline");
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,identity,file_backed_http=true,atomic_install=true,exact_resume_persistence=true,corrupt_download_rejected=true,hardware_verified=false},Formatting.Indented));
                UnityEngine.Object.DestroyImmediate(obj);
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
