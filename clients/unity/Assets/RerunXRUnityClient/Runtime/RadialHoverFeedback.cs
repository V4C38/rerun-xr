using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Fast gaze-origin color spread. Existing input owners still decide hover eligibility.</summary>
    [DefaultExecutionOrder(1100)]
    public sealed class RadialHoverFeedback : MonoBehaviour
    {
        public RerunTheme Theme;
        TimelinePointerInput router;
        RoundedPanelGraphic graphic;Material owned;Color idle,hoverTint;Vector2 origin=new Vector2(.5f,.5f);float amount;bool wasHover,overlay,initialized;int overlayQueue=4000;
        public void Initialize(RerunTheme theme,Color baseColor,Color? tint=null){Theme=theme;hoverTint=tint??theme.hover;idle=baseColor;initialized=true;}
        public void UseOverlay(int queue=4000){overlay=true;overlayQueue=queue;if(owned!=null){owned.renderQueue=queue;owned.SetInt("unity_GUIZTestMode",8);}}
        void OnEnable(){ButtonActivationGuard.Bind(GetComponent<Graphic>());}
        void Start(){router=FindFirstObjectByType<TimelinePointerInput>();graphic=GetComponent<RoundedPanelGraphic>();if(Theme==null||graphic==null){enabled=false;return;}if(!initialized)idle=graphic.color==Theme.hover?Theme.title:graphic.color;owned=new Material(Resources.Load<Shader>("RadialHover"));graphic.material=owned;if(overlay)UseOverlay(overlayQueue);}
        void LateUpdate(){
            if(graphic==null||owned==null)return;
            bool hover=graphic.color==Theme.hover;
            if(hover&&!wasHover){if(router!=null&&new Plane(transform.forward,transform.position).Raycast(router.LastRay,out var d)){Vector2 p=transform.InverseTransformPoint(router.LastRay.GetPoint(d));Rect r=graphic.rectTransform.rect;origin=new Vector2(Mathf.InverseLerp(r.xMin,r.xMax,p.x),Mathf.InverseLerp(r.yMin,r.yMax,p.y));}}
            if(!hover&&graphic.color!=idle)idle=graphic.color;
            amount=Mathf.MoveTowards(amount,hover?1:0,PresentationTime.DeltaTime/(hover?Theme.hoverIn:Theme.hoverOut));wasHover=hover;
            owned.SetColor("_HoverColor",hoverTint);owned.SetVector("_Origin",origin);owned.SetFloat("_Reveal",amount);owned.SetFloat("_Aspect",graphic.rectTransform.rect.width/Mathf.Max(1,graphic.rectTransform.rect.height));
            graphic.color=idle;
        }
        void OnDestroy(){if(owned!=null)Destroy(owned);}
    }
}
