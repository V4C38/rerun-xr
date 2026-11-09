using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>Receipt from the target camera completing a frame with eligible presentation geometry.</summary>
    public sealed class AssistantCameraReceipt : MonoBehaviour
    {
        Camera target;
        Func<bool> eligible;
        Func<int> submittedFrame;
        int renderedFrame = -100;
        public void Initialize(Camera camera, Func<bool> presentationEligible, Func<int> lastSubmittedFrame = null)
        { target=camera;eligible=presentationEligible;submittedFrame=lastSubmittedFrame;renderedFrame=-100; }
        public bool Presented => isActiveAndEnabled && renderedFrame >= Time.frameCount-1 && eligible != null && eligible();
        void OnEnable() { RenderPipelineManager.endCameraRendering += CameraCompleted; }
        void OnDisable() { RenderPipelineManager.endCameraRendering -= CameraCompleted; renderedFrame=-100; }
        void CameraCompleted(ScriptableRenderContext context, Camera camera)
        {
            if(camera==target && eligible!=null && eligible() && (submittedFrame==null || submittedFrame()==Time.frameCount))
                renderedFrame=Time.frameCount;
        }
    }
}
