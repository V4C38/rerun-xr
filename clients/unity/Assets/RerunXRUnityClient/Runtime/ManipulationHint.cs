using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class ManipulationHint : MonoBehaviour
    {
        MotionSystem motion;Canvas canvas;Image icon;Text hint;RoundedPanelGraphic background;float lastScale,scaleUntil;
        void Start()
        {
            motion=GetComponent<MotionSystem>();if(motion==null)return;
            var root=new GameObject("Manipulation pivot",typeof(RectTransform),typeof(Canvas));root.transform.SetParent(transform,false);canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;root.transform.localScale=Vector3.one*.001f;
            background=RerunPanelChrome.Surface(root.transform,"Pivot hint",new Rect(-32,-16,64,32),new Color(.08f,.08f,.1f,.95f),16);
            icon=RerunPanelChrome.Icon(root.transform,PanelIcon.Spatial,new Rect(-10,-10,20,20),Color.white);lastScale=motion.targetScale;hint=RerunPanelChrome.Label(root.transform,"",new Rect(24,-16,200,32),motion.theme,16);
        }
        void LateUpdate()
        {
            if(canvas==null||motion==null)return;
            if(Mathf.Abs(motion.targetScale-lastScale)>.000001f)scaleUntil=Time.unscaledTime+.25f;lastScale=motion.targetScale;
            canvas.enabled=motion.manipulating;
            if(!canvas.enabled)return;
            var message=GetComponent<WorkspaceManipulator>()?.GestureHint;hint.text=message??"";hint.gameObject.SetActive(message!=null);background.rectTransform.sizeDelta=message!=null?new Vector2(264,40):new Vector2(64,32);background.rectTransform.anchoredPosition=message!=null?new Vector2(100,0):Vector2.zero;
            icon.sprite=RerunPanelIcons.Get(Time.unscaledTime<scaleUntil?PanelIcon.ZoomIn:PanelIcon.Spatial);
            var head=Camera.main;if(head==null)return;canvas.transform.SetPositionAndRotation(motion.targetPosition,UiSurfaceOrientation.Facing(motion.targetPosition-head.transform.position,canvas.transform.rotation));
            var scale=transform.lossyScale;canvas.transform.localScale=new Vector3(.001f/Mathf.Max(.000001f,scale.x),.001f/Mathf.Max(.000001f,scale.y),.001f/Mathf.Max(.000001f,scale.z));
        }
    }
}
