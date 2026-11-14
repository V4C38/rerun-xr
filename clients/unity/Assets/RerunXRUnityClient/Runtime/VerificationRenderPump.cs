#if UNITY_EDITOR
using UnityEditor;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Batch-mode proofs need the real camera/end-frame callbacks that a Game view normally drives.</summary>
    [DefaultExecutionOrder(32000)]
    public sealed class VerificationRenderPump:MonoBehaviour
    {
        WorkspacePresenter owner;
        RenderTexture target;
        public long RenderedFrames {get;private set;}
        // Keep this editor helper independent of source and replay readiness decisions.
        public static void Install(WorkspacePresenter presenter)
        {
            var pump=presenter.GetComponent<VerificationRenderPump>()??presenter.gameObject.AddComponent<VerificationRenderPump>();
            pump.owner=presenter;pump.enabled=true;
        }
        void OnEnable(){if(owner==null)owner=GetComponent<WorkspacePresenter>();EditorApplication.quitting+=Release;}
        void LateUpdate()
        {
            if(owner==null)owner=GetComponent<WorkspacePresenter>();
            var camera=owner?.view;if(camera==null)return;
            if(target==null){target=new RenderTexture(320,240,24){name="Batch verification camera frame"};target.Create();}
            var previous=camera.targetTexture;var active=RenderTexture.active;bool builtin=GraphicsSettings.currentRenderPipeline==null;var stereo=StereoTargetEyeMask.None;if(builtin)stereo=camera.stereoTargetEye;
            try{camera.targetTexture=target;if(builtin)camera.stereoTargetEye=StereoTargetEyeMask.None;owner.RenderSpatialPresentation();camera.Render();RenderedFrames++;}
            finally{camera.targetTexture=previous;if(builtin)camera.stereoTargetEye=stereo;RenderTexture.active=active;}
        }
        void Release(){if(target==null)return;target.Release();DestroyImmediate(target);target=null;}
        void OnDisable(){EditorApplication.quitting-=Release;Release();}
        void OnDestroy(){EditorApplication.quitting-=Release;Release();}
    }
}
#endif
