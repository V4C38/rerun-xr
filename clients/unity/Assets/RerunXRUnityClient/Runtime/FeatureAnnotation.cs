using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    public sealed class FeatureAnnotation:MonoBehaviour
    {
        public static event Action<FeatureAnnotation> LabelPresented;
        public static event Action<FeatureAnnotation> Retired;
        public string Title {get;private set;}
        public bool NarrateOnPresentation {get;set;}=true;
        public float VisualScale {get;set;}=1;
        public float MaximumLeaderWorldLength {get;set;}=float.PositiveInfinity;
        public Func<bool> VisibilityConstraint {get;set;}
        public Camera View=>head;
        public bool IsPresented=>requested&&canvas!=null&&canvas.enabled&&group.alpha>=.99f&&shape.enabled&&leader.enabled&&age>=HighlightAnimation.EntranceSeconds;
        public RectTransform LabelRect=>labelBounds;
        public Vector3 NarrationAnchor=>labelBounds!=null?labelBounds.position:plate!=null?plate.position:target!=null?target():transform.position;
        static readonly HashSet<FeatureAnnotation> pinLabels=new HashSet<FeatureAnnotation>();
        RectTransform pinRect;UnityEngine.UI.Text pinCaption;PinGraphic pinIcon;Func<bool> pinned;Action togglePin;
        public void ConfigurePin(Func<bool> value,Action toggle){
            pinned=value;togglePin=toggle;
            var button=ControlHover.Bind(UiButton.Create(plate,"Pin subject",new Rect(204,8,98,48),"PIN",theme,out pinCaption,true,20),theme);
            var iconNode=new GameObject("Pin icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(PinGraphic));iconNode.transform.SetParent(button.transform,false);pinIcon=iconNode.GetComponent<PinGraphic>();pinIcon.raycastTarget=false;pinIcon.color=theme.text;var iconRect=iconNode.GetComponent<RectTransform>();iconRect.sizeDelta=Vector2.one*30;iconRect.anchoredPosition=new Vector2(-29,0);
            pinRect=button.rectTransform;titleText.enableAutoSizing=true;titleText.fontSizeMin=18;titleText.fontSizeMax=25;titleText.rectTransform.sizeDelta=new Vector2(180,46);titleText.rectTransform.anchoredPosition=new Vector2(104,labelHeight-31);pinLabels.Add(this);MenuOverlay.Apply(plate);
        }
        public static IEnumerable<RectTransform> VisiblePinButtons {
            get {foreach(var label in pinLabels)if(label!=null&&label.pinRect!=null&&label.gameObject.activeInHierarchy&&label.requested&&label.canvas!=null&&label.canvas.enabled&&label.group.alpha>=.99f)yield return label.pinRect;}
        }
        public static bool TryPinHit(Ray ray,out FeatureAnnotation annotation,out float distance){
            annotation=null;distance=float.PositiveInfinity;
            foreach(var label in pinLabels){
                if(label==null||label.pinRect==null||!label.gameObject.activeInHierarchy||!label.requested||label.canvas==null||!label.canvas.enabled||label.group.alpha<.99f)continue;
                var rect=label.pinRect;
                if(new Plane(rect.forward,rect.position).Raycast(ray,out var hit)&&hit>=0&&hit<distance&&rect.rect.Contains((Vector2)rect.InverseTransformPoint(ray.GetPoint(hit)))){annotation=label;distance=hit;}
            }
            return annotation!=null;
        }
        public void ActivatePin()=>togglePin?.Invoke();
        bool labelAnnounced;
        public void CollectNarrationProtectedUi(List<RectTransform> result){if(requested&&canvas!=null&&canvas.enabled&&labelBounds is RectTransform rect)result.Add(rect);}
        Camera head;RerunTheme theme;Func<Vector3> target,offset;float radius,age,exitAge;bool requested,started;Color accent;TMP_Text titleText;
        public void SetAccent(Color color){accent=color;if(titleText!=null)titleText.color=color;if(connection!=null)connection.GetComponent<Graphic>().color=color;}
        LineRenderer shape,leader;Transform plate;RectTransform connection;float labelHeight;Canvas canvas;CanvasGroup group;Material material;
        RectTransform labelBounds;
        Transform rectangleFrame;Rect rectangle;
        public void OutlineRectangle(Transform frame,Rect bounds){rectangleFrame=frame;rectangle=bounds;}
        bool attachmentPlaced;Vector3 labelLocalOffset;
        public void Initialize(Camera camera,RerunTheme colors,string title,string description,Func<Vector3> position,float circleRadius,Func<Vector3> labelOffset){Title=title;head=camera;theme=colors;target=position;offset=labelOffset;radius=circleRadius;
            material=new Material(Resources.Load<Shader>("TutorialLine"));shape=gameObject.AddComponent<LineRenderer>();shape.sharedMaterial=material;shape.useWorldSpace=true;shape.startWidth=shape.endWidth=.0025f;
            var line=new GameObject("Annotation leader");line.transform.SetParent(transform,false);leader=line.AddComponent<LineRenderer>();leader.sharedMaterial=material;leader.useWorldSpace=true;leader.positionCount=2;leader.startWidth=leader.endWidth=.003f;
            var label=new GameObject("Annotation label",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));label.transform.SetParent(transform,false);plate=label.transform;canvas=label.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=2001;group=label.GetComponent<CanvasGroup>();
            float height=string.IsNullOrEmpty(description)?64:142;labelHeight=height;RerunPanelChrome.Surface(plate,"Label background",new Rect(0,0,310,height),theme.panel,8);connection=RerunPanelChrome.Surface(plate,"Leader connection",new Rect(0,0,3,height),theme.tutorialAccent,0).rectTransform;
            titleText=AnnotationText(title,new Rect(14,height-54,282,46),25);SetAccent(theme.tutorialAccent);
            if(!string.IsNullOrEmpty(description))AnnotationText(description,new Rect(14,12,282,74),20);
            var boundsNode=new GameObject("Annotation readable bounds",typeof(RectTransform));boundsNode.transform.SetParent(plate,false);labelBounds=boundsNode.GetComponent<RectTransform>();labelBounds.anchoredPosition=new Vector2(155,height/2);labelBounds.sizeDelta=new Vector2(310,height);
            canvas.enabled=shape.enabled=leader.enabled=false;MenuOverlay.Apply(plate);
        }
        TMP_Text AnnotationText(string value,Rect bounds,float size){var node=new GameObject("Annotation text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(plate,false);var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.text=value;text.fontSize=size;text.color=theme.text;text.alignment=TextAlignmentOptions.MidlineLeft;text.richText=false;text.raycastTarget=false;text.textWrappingMode=TextWrappingModes.Normal;text.rectTransform.anchoredPosition=bounds.center;text.rectTransform.sizeDelta=bounds.size;return text;}
        public void Show(){if(started)return;requested=started=true;age=exitAge=0;UiSound.Play();}
        public void Hide(){requested=false;Retired?.Invoke(this);}
        void LateUpdate()=>Advance(PresentationTime.DeltaTime);
        void OnEnable(){Application.onBeforeRender+=BeforeRender;}
        [BeforeRenderOrder(1100)]void BeforeRender()=>ComposePresentation();
        Vector3 LabelPosition(Vector3 point)
        {
            var frame=rectangleFrame!=null?rectangleFrame:transform.parent;
            if(!attachmentPlaced){var delta=AnnotationPlacement.InFrontOf(head,point,point+offset())-point;labelLocalOffset=frame!=null?frame.InverseTransformVector(delta):delta;attachmentPlaced=true;}
            return point+(frame!=null?frame.TransformVector(labelLocalOffset):labelLocalOffset);
        }
        public void Advance(float dt)
        {
            if(!started||head==null)return;
            if(pinIcon!=null)pinIcon.color=pinned?.Invoke()==true?theme.selection:theme.text;
            if(VisibilityConstraint!=null&&!VisibilityConstraint()){canvas.enabled=shape.enabled=leader.enabled=false;return;}
            age+=dt;if(!requested)exitAge+=dt;
            ComposePresentation();
            if(requested&&!labelAnnounced&&age>=HighlightAnimation.EntranceSeconds){labelAnnounced=true;if(!string.IsNullOrWhiteSpace(Title))LabelPresented?.Invoke(this);}
        }
        void ComposePresentation(){if(!started||head==null)return;if(VisibilityConstraint!=null&&!VisibilityConstraint()){canvas.enabled=shape.enabled=leader.enabled=false;return;}float shapeProgress=HighlightAnimation.Shape(age)*(requested?1:1-Mathf.SmoothStep(0,1,(exitAge-.3f)/.25f)),lineProgress=HighlightAnimation.Leader(age)*(requested?1:1-Mathf.SmoothStep(0,1,(exitAge-.15f)/.15f)),labelProgress=HighlightAnimation.Label(age)*(requested?1:1-Mathf.SmoothStep(0,1,exitAge/.15f));var point=target();if(!float.IsPositiveInfinity(MaximumLeaderWorldLength)&&head.WorldToViewportPoint(point).z<=head.nearClipPlane+MaximumLeaderWorldLength){canvas.enabled=shape.enabled=leader.enabled=false;return;}var position=LabelPosition(point);plate.SetPositionAndRotation(position,AnnotationPlacement.Facing(head,position));float scale=.001f*Mathf.Clamp(Vector3.Distance(head.transform.position,position),.6f,2)/1.25f*Mathf.Clamp(VisualScale,.5f,1.5f);plate.localScale=new Vector3(scale*Mathf.Max(.00001f,labelProgress),scale,scale);canvas.enabled=labelProgress>.001f;group.alpha=labelProgress;shape.enabled=shapeProgress>.001f;shape.positionCount=Mathf.Max(2,Mathf.CeilToInt(65*shapeProgress));shape.startColor=shape.endColor=accent;for(int i=0;i<shape.positionCount;i++){float a=i/64f*Mathf.PI*2;if(rectangleFrame!=null){float t=i/64f*4;int side=Mathf.Min(3,(int)t);var corners=new[]{new Vector3(rectangle.xMin,rectangle.yMin,0),new Vector3(rectangle.xMax,rectangle.yMin,0),new Vector3(rectangle.xMax,rectangle.yMax,0),new Vector3(rectangle.xMin,rectangle.yMax,0)};shape.SetPosition(i,rectangleFrame.TransformPoint(Vector3.Lerp(corners[side],corners[(side+1)%4],t-side)));}else shape.SetPosition(i,point+(head.transform.right*Mathf.Cos(a)+head.transform.up*Mathf.Sin(a))*radius);}leader.enabled=lineProgress>.001f;leader.startColor=leader.endColor=accent;leader.SetPosition(0,point);float compactEdge=-1;if(!float.IsPositiveInfinity(MaximumLeaderWorldLength)){
                // Keep the entire connection in world metres after viewport placement and plate scale.
                // Orient toward the source, then translate the complete label so its visible edge stays connected.
                plate.rotation=AnnotationPlacement.Facing(head,point);
                compactEdge=plate.InverseTransformPoint(point).x>155?310:0;
                var endpoint=plate.TransformPoint(new Vector3(compactEdge,labelHeight/2,0));
                plate.position+=point+Vector3.ClampMagnitude(endpoint-point,Mathf.Max(0,MaximumLeaderWorldLength))-endpoint;
            }
            float edge=compactEdge>=0?compactEdge:plate.InverseTransformPoint(point).x>155?310:0;connection.anchoredPosition=new Vector2(edge+(edge==0?1.5f:-1.5f),labelHeight/2);leader.SetPosition(1,Vector3.Lerp(point,plate.TransformPoint(new Vector3(edge,labelHeight/2,0)),lineProgress));}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;Retired?.Invoke(this);if(canvas!=null)canvas.enabled=false;if(shape!=null)shape.enabled=false;if(leader!=null)leader.enabled=false;}
        void OnDestroy(){pinLabels.Remove(this);if(material!=null)Destroy(material);}
    }
}
