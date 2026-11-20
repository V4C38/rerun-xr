using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    /// <summary>Reusable, head-following narration with centred copy and up to two actions.</summary>
    public sealed class NarrativeScreen:MonoBehaviour
    {
        public static event Action<NarrativeScreen,long,string> PrimaryPresented;
        public static event Action<NarrativeScreen> Retired;
        public long NarrationRevision {get;private set;}
        bool primaryAnnounced,revealStarted,readingLaneChosen;int readingLane;float revealAge,hideAge=1;
        public bool NarrationComplete=>NarratorCoordinator.Active==null||NarratorCoordinator.Active.ScreenComplete(this,NarrationRevision);
        public string AuthoredLineId{get;private set;}
        public Vector3 NarrationAnchor=>TryReadingPosition(0,out var point)?point:transform.position;
        public bool TryReadingPosition(float progress,out Vector3 world)
        {
            world=transform.position;if(copy==null||head==null||!Visible||string.IsNullOrWhiteSpace(copy.text))return false;
            if(copy.havePropertiesChanged)copy.ForceMeshUpdate();var glyphs=copy.textBounds;var frame=copy.rectTransform;
            const float reserve=(NarratorOrbPresenter.MaximumVisualRadius+NarratorOrbPresenter.DecorativeMotionRadius)*1.35f+.03f;
            // Select a lane against the authored full-size layout, never the transient reveal scale.
            // Keep only its identity. Caching a world-sized clearance in local units during a
            // collapsed reveal magnifies that clearance by thousands when the screen opens.
            Vector3 Point(int lane,float t,bool authored)
            {
                Vector3 Map(Vector3 local)=>authored
                    ?motion.targetPosition+motion.targetRotation*((frame.localPosition+frame.localRotation*Vector3.Scale(frame.localScale,local))*motion.targetScale)
                    :frame.TransformPoint(local);
                var right=authored?motion.targetRotation*frame.localRotation*Vector3.right:frame.right;
                var up=authored?motion.targetRotation*frame.localRotation*Vector3.up:frame.up;
                float width=authored?Mathf.Abs(motion.targetScale*frame.localScale.x):frame.TransformVector(Vector3.right).magnitude;
                float half=Mathf.Min(glyphs.extents.x*width,.16f);
                if(lane<2)return Map(new Vector3(glyphs.center.x,lane==0?glyphs.max.y:glyphs.min.y,0))+up*(lane==0?reserve:-reserve)+right*Mathf.Lerp(-half,half,Mathf.Clamp01(t));
                return Map(new Vector3(lane==2?frame.rect.xMin:frame.rect.xMax,glyphs.center.y,0))+right*(lane==2?-reserve:reserve);
            }
            bool Fits(Vector3 point)
            {
                if(!float.IsFinite(point.sqrMagnitude))return false;
                var local=head.transform.InverseTransformPoint(point);
                // Test the actual endpoint, rather than a projected copy that conceals far anchors.
                if(local.z<=.25f||local.z>NarratorPlacement.ProjectionDepth*1.6f)return false;
                float radius=(NarratorOrbPresenter.MaximumVisualRadius+NarratorOrbPresenter.DecorativeMotionRadius)*1.35f;
                for(int eyeIndex=0;eyeIndex<(head.stereoEnabled?2:1);eyeIndex++){
                    var eye=!head.stereoEnabled?Camera.MonoOrStereoscopicEye.Mono:eyeIndex==0?Camera.MonoOrStereoscopicEye.Left:Camera.MonoOrStereoscopicEye.Right;
                    var center=head.WorldToViewportPoint(point,eye);var corner=head.WorldToViewportPoint(point+(head.transform.right+head.transform.up)*radius,eye);
                    float x=Mathf.Abs(corner.x-center.x),y=Mathf.Abs(corner.y-center.y);
                    if(center.z<.25f||center.x-x<.06f||center.x+x>.94f||center.y-y<.08f||center.y+y>.92f)return false;
                }return true;
            }
            Vector3 Fallback(float t)
            {
                var point=frame.TransformPoint(new Vector3(Mathf.Lerp(glyphs.min.x,glyphs.max.x,Mathf.Clamp01(t)),glyphs.max.y,0));
                var projected=head.WorldToViewportPoint(point);
                float clearance=head.WorldToViewportPoint(head.transform.position+head.transform.forward*NarratorPlacement.ProjectionDepth+head.transform.up*reserve).y-.5f;
                float x=float.IsFinite(projected.x)?Mathf.Clamp(projected.x,.18f,.82f):.5f;
                float y=float.IsFinite(projected.y)?Mathf.Clamp(projected.y+clearance,.18f,.80f):.6f;
                return head.ViewportToWorldPoint(new Vector3(x,y,NarratorPlacement.ProjectionDepth));
            }
            if(!readingLaneChosen){readingLane=4;for(int lane=0;lane<4;lane++)if(Fits(Point(lane,0,true))&&Fits(Point(lane,1,true))){readingLane=lane;break;}readingLaneChosen=true;}
            world=readingLane==4?Fallback(progress):Point(readingLane,progress,false);
            if(!Fits(world))world=Fallback(progress);
            return float.IsFinite(world.sqrMagnitude);
        }
        public void CollectNarrationProtectedUi(List<RectTransform> result){if(!Visible)return;if(copy!=null){if(copy.havePropertiesChanged)copy.ForceMeshUpdate();var bounds=copy.textBounds;copyProtection.localPosition=bounds.center;copyProtection.sizeDelta=new Vector2(bounds.size.x+12,bounds.size.y+12);result.Add(copyProtection);}if(bodyCopy!=null&&!string.IsNullOrEmpty(bodyCopy.text))result.Add(bodyCopy.rectTransform);if(primary!=null&&primary.gameObject.activeInHierarchy)result.Add(primary.rectTransform);if(secondary!=null&&secondary.gameObject.activeInHierarchy)result.Add(secondary.rectTransform);}
        RectTransform copyProtection;NarrativeAudio atmosphere;Camera head;RerunTheme theme;MotionSystem motion;Canvas canvas;CanvasGroup group;
        RawImage textBackdrop,illustration;float illustrationOpacity;bool illustrationRequested;TMP_Text copy,outgoing,bodyCopy,outgoingBody;RoundedPanelGraphic primary,secondary;Text primaryText,secondaryText;
        Action primaryAction,secondaryAction;Vector3 velocity;float copyAge;bool requested,heroLayout,bodyLayout;
        public Vector3 HeroPosition=>transform.TransformPoint(new Vector3(0,-220,45));
        public bool Visible=>requested||group!=null&&group.alpha>.001f;
        public bool Interactive=>requested&&canvas.enabled;
        public float ContentSeconds=>copyAge;
        public Camera View=>head;
        public string Text=>copy?.text??"";
        public Rect PrimaryRect=>new Rect(-110,heroLayout?-430:TwoActions?-180:bodyLayout?-230:-100,220,56);
        public Rect SecondaryRect=>new Rect(-232,-180,220,56);
        public bool TwoActions=>secondaryAction!=null;
        public void Initialize(Camera camera,RerunTheme colors){
            head=camera;theme=colors;atmosphere=gameObject.AddComponent<NarrativeAudio>();GetComponent<RectTransform>().sizeDelta=new Vector2(1000,1500);canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=1800;group=gameObject.AddComponent<CanvasGroup>();
            textBackdrop=NarrativeBackdrop.Create(transform,new Rect());var image=new GameObject("Example illustration",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));image.transform.SetParent(transform,false);illustration=image.GetComponent<RawImage>();illustration.raycastTarget=false;illustration.rectTransform.sizeDelta=new Vector2(480,280);illustration.rectTransform.anchoredPosition=new Vector2(0,-210);illustration.color=Color.clear;
            copy=StoryText();copyProtection=new GameObject("Narration glyph protection",typeof(RectTransform)).GetComponent<RectTransform>();copyProtection.SetParent(copy.transform,false);outgoing=StoryText();bodyCopy=StoryText();outgoingBody=StoryText();bodyCopy.fontSize=outgoingBody.fontSize=24;bodyCopy.color=outgoingBody.color=colors.text;
            primary=UiButton.Create(transform,"Narrative primary action",PrimaryRect,"",theme,out primaryText);secondary=UiButton.Create(transform,"Narrative secondary action",SecondaryRect,"",theme,out secondaryText);
            motion=gameObject.AddComponent<MotionSystem>();motion.theme=theme;motion.ConfigureChoreography(MotionRole.Workspace);motion.SetReducedMotion(true);var direction=Vector3.ProjectOnPlane(head.transform.forward,Vector3.up).normalized;var position=head.transform.position+direction*1.25f-Vector3.up*.03f;motion.SnapPose(position,Quaternion.LookRotation(direction),.001f);motion.HideImmediately();group.alpha=0;canvas.enabled=false;
        }
        TMP_Text StoryText(){var node=new GameObject("Narrative copy",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(transform,false);var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.fontSize=46;text.alignment=TextAlignmentOptions.Center;text.color=theme.tutorialAccent;text.raycastTarget=false;text.richText=false;text.textWrappingMode=TextWrappingModes.Normal;return text;}
        static void Place(Graphic graphic,Rect rect){graphic.rectTransform.anchoredPosition=rect.center;graphic.rectTransform.sizeDelta=rect.size;}
        public void ShowAuthored(string lineId,string action,Action onAction,string alternate=null,Action onAlternate=null,bool withHero=false,string body=null,string illustrationResource=null)
        {var line=AuthoredNarrationCatalogue.Current.Get(lineId);Show(line.Text,action,onAction,alternate,onAlternate,withHero,body,illustrationResource);AuthoredLineId=lineId;if(lineId=="tour.introduction"){copy.textWrappingMode=TextWrappingModes.NoWrap;copy.enableAutoSizing=false;copy.fontSize=46;copy.rectTransform.sizeDelta=new Vector2(1100,180);NarrativeBackdrop.Place(textBackdrop,new Rect(-620,-45,1240,190));}}
        public void Show(string text,string action,Action onAction,string alternate=null,Action onAlternate=null,bool withHero=false,string body=null,string illustrationResource=null){
            AuthoredLineId=null;readingLane=0;readingLaneChosen=false;revealStarted=false;revealAge=0;hideAge=0;Retired?.Invoke(this);NarrationRevision++;primaryAnnounced=false;
            atmosphere.Requested=true;UiSound.Play(true);outgoing.text=Visible?copy.text:"";outgoing.rectTransform.anchoredPosition=copy.rectTransform.anchoredPosition;outgoing.rectTransform.sizeDelta=copy.rectTransform.sizeDelta;outgoingBody.rectTransform.anchoredPosition=bodyCopy.rectTransform.anchoredPosition;outgoingBody.rectTransform.sizeDelta=bodyCopy.rectTransform.sizeDelta;copy.textWrappingMode=TextWrappingModes.Normal;copy.enableAutoSizing=false;copy.fontSize=46;copy.text=text;outgoingBody.text=Visible?bodyCopy.text:"";bodyCopy.text=body??"";bodyLayout=!string.IsNullOrEmpty(body);copyAge=0;illustrationRequested=!string.IsNullOrEmpty(illustrationResource);if(illustrationRequested){illustration.texture=Resources.Load<Texture2D>(illustrationResource);if(illustration.texture==null)throw new InvalidOperationException("Missing example illustration: "+illustrationResource);float ratio=illustration.texture.width/(float)illustration.texture.height;illustration.rectTransform.sizeDelta=ratio>480f/280?new Vector2(480,480/ratio):new Vector2(280*ratio,280);}heroLayout=withHero||illustrationRequested;primaryAction=onAction;secondaryAction=onAlternate;primaryText.text=action??"";secondaryText.text=alternate??"";
            var area=new Rect(-390,heroLayout?80:-40,780,180);NarrativeBackdrop.Place(textBackdrop,new Rect(area.center-new Vector2(470,95),new Vector2(940,190)));Place(copy,area);if(heroLayout)copy.rectTransform.anchoredPosition=new Vector2(0,310);textBackdrop.rectTransform.anchoredPosition=copy.rectTransform.anchoredPosition;copy.color=new Color(theme.tutorialAccent.r,theme.tutorialAccent.g,theme.tutorialAccent.b,0);var bodyArea=new Rect(-390,heroLayout?40:-145,780,100);Place(bodyCopy,bodyArea);var first=PrimaryRect;if(TwoActions)first.x=12;Place(primary,first);Place(primaryText,new Rect(first.x+12,first.y+2,first.width-24,first.height-4));Place(secondary,SecondaryRect);Place(secondaryText,new Rect(SecondaryRect.x+12,SecondaryRect.y+2,196,52));
            primary.gameObject.SetActive(onAction!=null);primaryText.gameObject.SetActive(onAction!=null);secondary.gameObject.SetActive(onAlternate!=null);secondaryText.gameObject.SetActive(onAlternate!=null);requested=true;motion.requested=true;canvas.enabled=true;
        }
        public void Hide(){hideAge=0;Retired?.Invoke(this);illustrationRequested=false;atmosphere.Requested=false;requested=false;motion.requested=false;}
        public void HideImmediately(){hideAge=1;Retired?.Invoke(this);illustrationRequested=false;illustrationOpacity=0;illustration.color=Color.clear;atmosphere.Requested=false;requested=false;motion.HideImmediately();group.alpha=0;canvas.enabled=false;foreach(var brush in GetComponentsInChildren<NarrativeBrushVolume>(true))brush.RefreshVisibility();}
        /// <summary>Reserved composition bounds, including copy and controls, in this screen's coordinates.</summary>
        public bool TryContentBounds(out Transform frame,out Rect bounds){
            frame=transform;bounds=default;if(!requested)return false;
            bool found=false;Rect result=default;
            void Include(RectTransform area){
                area.GetWorldCorners(compositionCorners);
                foreach(var corner in compositionCorners){var local=(Vector2)transform.InverseTransformPoint(corner);if(!found){result=new Rect(local,Vector2.zero);found=true;}else result=Rect.MinMaxRect(Mathf.Min(result.xMin,local.x),Mathf.Min(result.yMin,local.y),Mathf.Max(result.xMax,local.x),Mathf.Max(result.yMax,local.y));}
            }
            Include(copy.rectTransform);
            if(!string.IsNullOrEmpty(bodyCopy.text))Include(bodyCopy.rectTransform);
            if(primaryAction!=null)Include(primary.rectTransform);
            if(secondaryAction!=null)Include(secondary.rectTransform);
            if(illustrationRequested)Include(illustration.rectTransform);
            bounds=result;return found;
        }
        readonly Vector3[] compositionCorners=new Vector3[4];
        public bool TryPrimary(out Transform frame,out Rect bounds){frame=transform;bounds=PrimaryRect;if(TwoActions)bounds.x=12;return requested&&primaryAction!=null;}
        public bool TrySecondary(out Transform frame,out Rect bounds){frame=transform;bounds=SecondaryRect;return requested&&secondaryAction!=null;}
        public bool Raycast(Ray ray,out float distance){distance=float.PositiveInfinity;if(!Interactive)return false;if(TryPrimary(out var frame,out var bounds)&&OnboardingController.Hit(frame,bounds,ray,out var d))distance=d;if(TrySecondary(out frame,out bounds)&&OnboardingController.Hit(frame,bounds,ray,out d))distance=Mathf.Min(distance,d);return !float.IsPositiveInfinity(distance);}
        public bool Pointer(Ray ray,bool pressed){if(!Interactive)return false;bool first=TryPrimary(out var f,out var b)&&OnboardingController.Hit(f,b,ray,out _),second=TrySecondary(out f,out b)&&OnboardingController.Hit(f,b,ray,out _);primary.color=first?theme.hover:theme.title;secondary.color=second?theme.hover:theme.title;if(pressed&&(first||second))UiSound.Play();if(pressed){if(first)RequestPrimary();else if(second)secondaryAction?.Invoke();}return first||second;}
        void RequestPrimary(){if(!requested||primaryAction==null)return;NarratorCoordinator.Active?.InterruptScreen(this,NarrationRevision);primaryAction.Invoke();}
        /// <summary>The first actual PCM playback receipt starts the same visual reveal.</summary>
        public void BeginNarrationReveal(long revision){if(requested&&revision==NarrationRevision&&!revealStarted){revealStarted=true;revealAge=0;}}
        public bool RevealStarted=>revealStarted;
        static void RevealCharacters(TMP_Text text,float age,float disappear,float staggerDuration=.24f,float fadeDuration=.24f)
        {
            text.ForceMeshUpdate();int count=text.textInfo.characterCount;
            for(int i=0;i<count;i++){
                var character=text.textInfo.characterInfo[i];if(!character.isVisible)continue;
                float stagger=i*staggerDuration/Mathf.Max(1,count);
                float alpha=Mathf.SmoothStep(0,1,(age-stagger)/fadeDuration)*(1-Mathf.SmoothStep(0,1,(disappear-stagger*.35f)/.22f));
                var colors=text.textInfo.meshInfo[character.materialReferenceIndex].colors32;
                for(int j=0;j<4;j++)colors[character.vertexIndex+j].a=(byte)(255*alpha);
            }
            text.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32);
        }
#if UNITY_EDITOR
        const float EditorTypewriterStagger = 1.04f;
        float? editorTypewriterAge;
        float editorHeadlineOpacity = 1;

        public void ConfigureEditorHeadline(float fontSize, float verticalPosition)
        {
            copy.fontSize = fontSize;
            copy.textWrappingMode = TextWrappingModes.NoWrap;
            copy.rectTransform.anchoredPosition = new Vector2(0, verticalPosition);
            textBackdrop.rectTransform.anchoredPosition = copy.rectTransform.anchoredPosition;
        }

        public void SetEditorBackdropOpacity(float opacity)
        {
            if (!textBackdrop.TryGetComponent<CanvasGroup>(out var backdropGroup))
                backdropGroup = textBackdrop.gameObject.AddComponent<CanvasGroup>();
            backdropGroup.alpha = opacity;
        }

        void SetEditorVisibleCharacters(float age)
        {
            copy.maxVisibleCharacters = Mathf.FloorToInt(Mathf.Clamp01(age / EditorTypewriterStagger) * copy.text.Length);
        }

        public void ApplyEditorTypewriter(float age, float opacity = 1)
        {
            editorTypewriterAge = age;
            editorHeadlineOpacity = opacity;
            group.alpha = opacity;
            copy.color = Color.white;
            SetEditorVisibleCharacters(age);
        }
#endif
        void OnEnable(){UiLocalization.Changed+=RefreshLanguage;}
        void RefreshLanguage(){if(AuthoredLineId==null||!requested)return;readingLaneChosen=false;copy.text=AuthoredNarrationCatalogue.Current.Get(AuthoredLineId).Text;Retired?.Invoke(this);NarrationRevision++;primaryAnnounced=false;revealStarted=false;revealAge=0;}
        void OnDisable(){UiLocalization.Changed-=RefreshLanguage;Retired?.Invoke(this);}
        void LateUpdate()
        {
            if(head==null)return;
            if(requested&&!primaryAnnounced){primaryAnnounced=true;if(!string.IsNullOrWhiteSpace(copy.text))PrimaryPresented?.Invoke(this,NarrationRevision,copy.text);}
            if(requested&&!revealStarted&&NarratorCoordinator.Active==null)BeginNarrationReveal(NarrationRevision);
            float dt=PresentationTime.DeltaTime;copyAge+=dt;if(revealStarted)revealAge+=dt;if(!requested)hideAge+=dt;
            illustrationOpacity=Mathf.MoveTowards(illustrationOpacity,illustrationRequested?1:0,dt/.6f);illustration.color=new Color(1,1,1,illustrationOpacity);
            var direction=Vector3.ProjectOnPlane(head.transform.forward,Vector3.up).normalized;if(direction.sqrMagnitude<.01f)direction=Vector3.forward;
            var target=head.transform.position+direction*1.25f-Vector3.up*.03f;
            var position=Vector3.SmoothDamp(motion.targetPosition,target,ref velocity,.8f);
            var rotation=Quaternion.Slerp(motion.targetRotation,Quaternion.LookRotation(direction),1-Mathf.Exp(-dt/.8f));motion.SetFullPose(position,rotation,.001f);
            group.alpha=requested?1:1-Mathf.SmoothStep(0,1,hideAge/.34f);
            var c=theme.tutorialAccent;c.a=revealStarted?1:0;copy.color=c;
#if UNITY_EDITOR
            if (editorTypewriterAge.HasValue)
            {
                if (requested) group.alpha = editorHeadlineOpacity;
                copy.color = Color.white;
                SetEditorVisibleCharacters(editorTypewriterAge.Value);
            }
            else
#endif
                RevealCharacters(copy,revealStarted?revealAge:-1,requested?-1:hideAge);
            var bodyColor=theme.text;bodyColor.a=revealStarted?Mathf.SmoothStep(0,1,revealAge/.35f):0;bodyCopy.color=bodyColor;
            c.a=1-Mathf.SmoothStep(0,1,copyAge/.28f);outgoing.color=c;bodyColor.a=c.a;outgoingBody.color=bodyColor;
            canvas.enabled=Visible;NarrativeBackdropFeature.SetLayer(transform);MenuOverlay.Apply(transform);
        }
    }
}
