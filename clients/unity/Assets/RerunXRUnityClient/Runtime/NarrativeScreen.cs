using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    /// <summary>Reusable, head-following narration with centred copy and up to two actions.</summary>
    public sealed class NarrativeScreen:MonoBehaviour
    {
        Camera head;RerunTheme theme;MotionSystem motion;Canvas canvas;CanvasGroup group;
        RawImage textBackdrop,actionBackdrop;TMP_Text copy,outgoing;RoundedPanelGraphic primary,secondary;Text primaryText,secondaryText;
        Action primaryAction,secondaryAction;Vector3 velocity;float copyAge;bool requested,heroLayout;
        public Vector3 HeroPosition=>transform.position+Vector3.down*.32f+transform.forward*.05f;
        public bool Visible=>requested||group!=null&&group.alpha>.001f;
        public bool Interactive=>requested&&group.alpha>.99f&&copyAge>=.8f;
        public float ContentSeconds=>copyAge;
        public string Text=>copy?.text??"";
        public Rect PrimaryRect=>new Rect(-110,heroLayout?-430:TwoActions?-180:-100,220,56);
        public Rect SecondaryRect=>new Rect(-232,-180,220,56);
        public bool TwoActions=>secondaryAction!=null;
        public void Initialize(Camera camera,RerunTheme colors){
            head=camera;theme=colors;GetComponent<RectTransform>().sizeDelta=new Vector2(1000,1500);canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=1800;group=gameObject.AddComponent<CanvasGroup>();
            textBackdrop=NarrativeBackdrop.Create(transform,new Rect());actionBackdrop=NarrativeBackdrop.Create(transform,new Rect());copy=StoryText();outgoing=StoryText();
            primary=UiButton.Create(transform,"Narrative primary action",PrimaryRect,"",theme,out primaryText);secondary=UiButton.Create(transform,"Narrative secondary action",SecondaryRect,"",theme,out secondaryText);
            motion=gameObject.AddComponent<MotionSystem>();motion.theme=theme;motion.ConfigureChoreography(MotionRole.Workspace);motion.SetReducedMotion(true);var direction=Vector3.ProjectOnPlane(head.transform.forward,Vector3.up).normalized;var position=head.transform.position+direction*.85f-Vector3.up*.03f;motion.SnapPose(position,Quaternion.LookRotation(direction),.001f);motion.HideImmediately();canvas.enabled=false;
        }
        TMP_Text StoryText(){var node=new GameObject("Narrative copy",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(transform,false);var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.fontSize=42;text.alignment=TextAlignmentOptions.Center;text.color=theme.tutorialAccent;text.raycastTarget=false;text.richText=false;text.textWrappingMode=TextWrappingModes.Normal;return text;}
        static void Place(Graphic graphic,Rect rect){graphic.rectTransform.anchoredPosition=rect.center;graphic.rectTransform.sizeDelta=rect.size;}
        public void Show(string text,string action,Action onAction,string alternate=null,Action onAlternate=null,bool withHero=false){
            UiSound.Play(true);outgoing.text=Visible?copy.text:"";copy.text=text;copyAge=0;heroLayout=withHero;primaryAction=onAction;secondaryAction=onAlternate;primaryText.text=action??"";secondaryText.text=alternate??"";
            var area=new Rect(-390,withHero?80:-40,780,180);NarrativeBackdrop.Place(textBackdrop,new Rect(area.center-new Vector2(470,95),new Vector2(940,190)));Place(copy,area);Place(outgoing,area);var first=PrimaryRect;if(TwoActions)first.x=12;NarrativeBackdrop.Place(actionBackdrop,new Rect(new Vector2(TwoActions?0:first.center.x,first.center.y)-new Vector2(TwoActions?320:220,60),new Vector2(TwoActions?640:440,120)));actionBackdrop.gameObject.SetActive(onAction!=null||onAlternate!=null);Place(primary,first);Place(primaryText,new Rect(first.x+12,first.y+2,first.width-24,first.height-4));Place(secondary,SecondaryRect);Place(secondaryText,new Rect(SecondaryRect.x+12,SecondaryRect.y+2,196,52));
            primary.gameObject.SetActive(onAction!=null);primaryText.gameObject.SetActive(onAction!=null);secondary.gameObject.SetActive(onAlternate!=null);secondaryText.gameObject.SetActive(onAlternate!=null);requested=true;motion.requested=true;canvas.enabled=true;
        }
        public void Hide(){requested=false;motion.requested=false;}
        public void HideImmediately(){requested=false;motion.HideImmediately();group.alpha=0;canvas.enabled=false;}
        public bool TryPrimary(out Transform frame,out Rect bounds){frame=transform;bounds=PrimaryRect;if(TwoActions)bounds.x=12;return requested&&primaryAction!=null;}
        public bool TrySecondary(out Transform frame,out Rect bounds){frame=transform;bounds=SecondaryRect;return requested&&secondaryAction!=null;}
        public bool Raycast(Ray ray,out float distance){distance=float.PositiveInfinity;if(!Interactive)return false;if(TryPrimary(out var frame,out var bounds)&&OnboardingController.Hit(frame,bounds,ray,out var d))distance=d;if(TrySecondary(out frame,out bounds)&&OnboardingController.Hit(frame,bounds,ray,out d))distance=Mathf.Min(distance,d);return !float.IsPositiveInfinity(distance);}
        public bool Pointer(Ray ray,bool pressed){if(!Interactive)return false;bool first=TryPrimary(out var f,out var b)&&OnboardingController.Hit(f,b,ray,out _),second=TrySecondary(out f,out b)&&OnboardingController.Hit(f,b,ray,out _);primary.color=first?theme.hover:theme.title;secondary.color=second?theme.hover:theme.title;if(pressed&&(first||second))UiSound.Play();if(pressed){if(first)primaryAction?.Invoke();else if(second)secondaryAction?.Invoke();}return first||second;}
        void LateUpdate(){if(head==null)return;float dt=PresentationTime.DeltaTime;copyAge+=dt;var direction=Vector3.ProjectOnPlane(head.transform.forward,Vector3.up).normalized;if(direction.sqrMagnitude<.01f)direction=Vector3.forward;var target=head.transform.position+direction*.85f-Vector3.up*.03f;var position=Vector3.SmoothDamp(motion.targetPosition,target,ref velocity,.3f);var rotation=Quaternion.Slerp(motion.targetRotation,Quaternion.LookRotation(direction),1-Mathf.Exp(-dt/.3f));motion.SetFullPose(position,rotation,.001f);group.alpha=motion.Opacity;var c=theme.tutorialAccent;c.a=Mathf.SmoothStep(0,1,(copyAge-.15f)/.35f);copy.color=c;c.a=1-Mathf.Clamp01(copyAge/.25f);outgoing.color=c;canvas.enabled=Visible;MenuOverlay.Apply(transform);}
    }
}
