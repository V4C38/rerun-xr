using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class ManipulationHint : MonoBehaviour
    {
        MotionSystem motion;Canvas canvas;Image icon;float lastScale,scaleUntil;
        void Start()
        {
            motion=GetComponent<MotionSystem>();if(motion==null)return;
            var root=new GameObject("Manipulation pivot",typeof(RectTransform),typeof(Canvas));root.transform.SetParent(transform,false);canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.transform.localScale=Vector3.one*.001f;
            RerunPanelChrome.Surface(root.transform,"Pivot hint",new Rect(-32,-16,64,32),new Color(.08f,.08f,.1f,.95f),16);
            icon=RerunPanelChrome.Icon(root.transform,PanelIcon.Spatial,new Rect(-10,-10,20,20),Color.white);lastScale=motion.targetScale;
        }
        void LateUpdate()
        {
            if(canvas==null||motion==null)return;
            if(Mathf.Abs(motion.targetScale-lastScale)>.000001f)scaleUntil=Time.unscaledTime+.25f;lastScale=motion.targetScale;
            canvas.enabled=motion.manipulating;
            if(!canvas.enabled)return;
            icon.sprite=RerunPanelIcons.Get(Time.unscaledTime<scaleUntil?PanelIcon.ZoomIn:PanelIcon.Spatial);
            var head=Camera.main;if(head==null)return;canvas.transform.SetPositionAndRotation(motion.targetPosition,Quaternion.LookRotation(motion.targetPosition-head.transform.position,Vector3.up));
            var scale=transform.lossyScale;canvas.transform.localScale=new Vector3(.001f/Mathf.Max(.000001f,scale.x),.001f/Mathf.Max(.000001f,scale.y),.001f/Mathf.Max(.000001f,scale.z));
        }
    }
}
