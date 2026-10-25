using System;
using System.IO;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class ReplayFluidityVerification
    {
        const string Active="RerunXR.Fluidity";
        static ReplayFluidityProbe probe;
        static ReplayFluidityVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;
            if(probe==null)
            {
                probe=p.gameObject.AddComponent<ReplayFluidityProbe>();
                probe.PackagePath=Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE");
                probe.HostCode=Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_HOST_CODE");
                probe.Output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_FLUIDITY_OUTPUT"),"verification.json");
            }
            if(!probe.Finished)return;
            SessionState.SetBool(Active,false);EditorApplication.Exit(probe.Failure==null?0:1);
        }
    }
}
