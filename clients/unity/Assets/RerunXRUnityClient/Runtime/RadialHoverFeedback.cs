using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Uniform whole-button hover fade. Existing input owners still decide hover eligibility.</summary>
    [DefaultExecutionOrder(1100)]
    public sealed class RadialHoverFeedback : MonoBehaviour
    {
        public RerunTheme Theme;
        RoundedPanelGraphic graphic;Material owned;Color idle,hoverTint;float amount;bool overlay,initialized;int overlayQueue=4000;
        public void Initialize(RerunTheme theme,Color baseColor,Color? tint=null){Theme=theme;hoverTint=tint??theme.hover;idle=baseColor;initialized=true;}
        public void UseOverlay(int queue=4000){overlay=true;overlayQueue=queue;if(owned!=null){owned.renderQueue=queue;owned.SetInt("unity_GUIZTestMode",8);}}
        void OnEnable(){ButtonActivationGuard.Bind(GetComponent<Graphic>());ResetFeedback();}
        void Start(){graphic=GetComponent<RoundedPanelGraphic>();if(Theme==null||graphic==null){enabled=false;return;}if(!initialized)idle=graphic.color==Theme.hover?Theme.title:graphic.color;owned=new Material(Resources.Load<Shader>("RadialHover"));graphic.material=owned;if(overlay)UseOverlay(overlayQueue);}
        void LateUpdate(){
            if(graphic==null||owned==null)return;
            bool hover=graphic.color==Theme.hover;
            if(!hover&&graphic.color!=idle)idle=graphic.color;
            amount=Mathf.MoveTowards(amount,hover?1:0,PresentationTime.DeltaTime/Mathf.Max(.001f,hover?Theme.hoverIn:Theme.hoverOut));
            owned.SetColor("_HoverColor",hoverTint);owned.SetFloat("_Reveal",amount);
            graphic.color=idle;
        }
        void ResetFeedback(){amount=0;if(owned!=null)owned.SetFloat("_Reveal",0);if(graphic!=null&&initialized)graphic.color=idle;}
        void OnDisable()=>ResetFeedback();
        void OnApplicationFocus(bool focused){if(!focused)ResetFeedback();}
        void OnApplicationPause(bool paused){if(paused)ResetFeedback();}
        void OnDestroy(){if(owned!=null){if(Application.isPlaying)Destroy(owned);else DestroyImmediate(owned);}}
    }
}
