using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>One top-edge anchored reveal for all world-space surfaces. Pose remains owned by its driver.</summary>
    [DefaultExecutionOrder(1050)]
    public sealed class PanelReveal : MonoBehaviour
    {
        public float Progress {get;private set;}
        public bool Requested {get;private set;}
        public bool Interactive=>Requested&&Progress>=.999f;
        float phase;int advancedFrame=-1;
        public static float Ease(float t)=>t*t*(3-2*t);
        public void SetVisible(bool visible){Requested=visible;}
        public void HideImmediately(){Requested=false;phase=Progress=0;}
        // Drivers call this after assigning their full pose; it does not accumulate scaling between frames.
        public void Apply(float height,float deltaTime)
        {
            if(advancedFrame!=Time.frameCount){phase=Mathf.MoveTowards(phase,Requested?1:0,deltaTime/RerunTheme.PanelRevealSeconds);advancedFrame=Time.frameCount;}Progress=phase;
            ApplyProgress(transform,height,Progress);
        }
        public static Vector2 ScaleAt(float progress,float height=0){float phase=progress;float start=height>0?Mathf.Clamp01(RerunTheme.DefaultTitleBarHeight/height):.01f; return new Vector2(Ease(Mathf.Clamp01(phase/.3f)),Mathf.Lerp(start,1,Ease(Mathf.Clamp01((phase-.3f)/.7f))));}
        public static void ApplyProgress(Transform transform,float height,float progress){
            var chrome=transform.GetComponentInChildren<RerunPanelChrome>();var dimensions=ScaleAt(progress,chrome!=null?height:0);if(chrome!=null)chrome.ApplyHeaderReveal(dimensions.y);
            var group=transform.GetComponent<CanvasGroup>();if(group!=null)group.alpha=Ease(progress);
            var scale=transform.localScale;var top=transform.TransformPoint(Vector3.up*(height*.5f));
            transform.localScale=new Vector3(scale.x*Mathf.Max(.00001f,dimensions.x),scale.y*dimensions.y,scale.z);
            transform.position+=top-transform.TransformPoint(Vector3.up*(height*.5f));
        }
        public void Begin(){phase=Progress=0;Requested=true;}
        public static PanelReveal Ensure(GameObject go){if(go.GetComponent<CanvasGroup>()==null)go.AddComponent<CanvasGroup>();var reveal=go.GetComponent<PanelReveal>();return reveal!=null?reveal:go.AddComponent<PanelReveal>();}
    }
}
