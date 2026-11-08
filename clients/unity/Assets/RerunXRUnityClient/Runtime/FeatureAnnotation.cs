using System;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class FeatureAnnotation:MonoBehaviour
    {
        Camera head;RerunTheme theme;Func<Vector3> target,offset;float radius,age,exitAge;bool requested,started;
        LineRenderer shape,leader;Transform plate;RectTransform connection;float labelHeight;Canvas canvas;CanvasGroup group;Material material;
        Transform rectangleFrame;Rect rectangle;
        public void OutlineRectangle(Transform frame,Rect bounds){rectangleFrame=frame;rectangle=bounds;}
        readonly AnnotationPlacement placement=new AnnotationPlacement();
        public void Initialize(Camera camera,RerunTheme colors,string title,string description,Func<Vector3> position,float circleRadius,Func<Vector3> labelOffset){head=camera;theme=colors;target=position;offset=labelOffset;radius=circleRadius;
            material=new Material(Resources.Load<Shader>("TutorialLine"));shape=gameObject.AddComponent<LineRenderer>();shape.sharedMaterial=material;shape.useWorldSpace=true;shape.startWidth=shape.endWidth=.0025f;
            var line=new GameObject("Annotation leader");line.transform.SetParent(transform,false);leader=line.AddComponent<LineRenderer>();leader.sharedMaterial=material;leader.useWorldSpace=true;leader.positionCount=2;leader.startWidth=leader.endWidth=.003f;
            var label=new GameObject("Annotation label",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));label.transform.SetParent(transform,false);plate=label.transform;canvas=label.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=2001;group=label.GetComponent<CanvasGroup>();
            float height=string.IsNullOrEmpty(description)?64:142;labelHeight=height;RerunPanelChrome.Surface(plate,"Label background",new Rect(0,0,310,height),theme.panel,8);connection=RerunPanelChrome.Surface(plate,"Leader connection",new Rect(0,0,3,height),theme.tutorialAccent,0).rectTransform;
            var text=RerunPanelChrome.Label(plate,title,new Rect(14,height-54,282,46),theme,25);text.color=theme.tutorialAccent;
            if(!string.IsNullOrEmpty(description)){var body=RerunPanelChrome.Label(plate,description,new Rect(14,12,282,74),theme,20);body.fontStyle=FontStyle.Normal;}
            canvas.enabled=shape.enabled=leader.enabled=false;MenuOverlay.Apply(plate);
        }
        public void Show(){if(started)return;requested=started=true;age=exitAge=0;UiSound.Play();}
        public void Hide(){requested=false;}
        void LateUpdate()=>Advance(PresentationTime.DeltaTime);
        public void Advance(float dt){if(!started||head==null)return;age+=dt;if(!requested)exitAge+=dt;float shapeProgress=HighlightAnimation.Shape(age)*(requested?1:1-Mathf.SmoothStep(0,1,(exitAge-.3f)/.25f)),lineProgress=HighlightAnimation.Leader(age)*(requested?1:1-Mathf.SmoothStep(0,1,(exitAge-.15f)/.15f)),labelProgress=HighlightAnimation.Label(age)*(requested?1:1-Mathf.SmoothStep(0,1,exitAge/.15f));var point=target();var position=placement.Resolve(head,point+offset(),new Vector2(.28f,.12f),dt);plate.SetPositionAndRotation(position,AnnotationPlacement.Facing(head,position));float scale=.001f*Mathf.Clamp(Vector3.Distance(head.transform.position,position),.6f,2)/1.25f;plate.localScale=new Vector3(scale*Mathf.Max(.00001f,labelProgress),scale,scale);canvas.enabled=labelProgress>.001f;group.alpha=labelProgress;shape.enabled=shapeProgress>.001f;shape.positionCount=Mathf.Max(2,Mathf.CeilToInt(65*shapeProgress));shape.startColor=shape.endColor=theme.tutorialAccent;for(int i=0;i<shape.positionCount;i++){float a=i/64f*Mathf.PI*2;if(rectangleFrame!=null){float t=i/64f*4;int side=Mathf.Min(3,(int)t);var corners=new[]{new Vector3(rectangle.xMin,rectangle.yMin,0),new Vector3(rectangle.xMax,rectangle.yMin,0),new Vector3(rectangle.xMax,rectangle.yMax,0),new Vector3(rectangle.xMin,rectangle.yMax,0)};shape.SetPosition(i,rectangleFrame.TransformPoint(Vector3.Lerp(corners[side],corners[(side+1)%4],t-side)));}else shape.SetPosition(i,point+(head.transform.right*Mathf.Cos(a)+head.transform.up*Mathf.Sin(a))*radius);}leader.enabled=lineProgress>.001f;leader.startColor=leader.endColor=theme.tutorialAccent;leader.SetPosition(0,point);float edge=plate.InverseTransformPoint(point).x>155?310:0;connection.anchoredPosition=new Vector2(edge+(edge==0?1.5f:-1.5f),labelHeight/2);leader.SetPosition(1,Vector3.Lerp(point,plate.TransformPoint(new Vector3(edge,labelHeight/2,0)),lineProgress));}
        void OnDisable(){if(canvas!=null)canvas.enabled=false;if(shape!=null)shape.enabled=false;if(leader!=null)leader.enabled=false;}
        void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
