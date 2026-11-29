using System;
using TMPro;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>One measured, gravity-upright status/transcript stack below the narrator.</summary>
    public sealed class NarratorCaptionPresenter : IDisposable
    {
        public const float SphereGap=.018f;
        const float UnitsToMetres=.0006f,ReferenceDistance=1.25f;
        const float MaximumWidth=600,MinimumWidth=140,MinimumFrameWidth=220;
        const float PaddingX=18,PaddingY=11,RowGap=7,ViewportMargin=.045f;
        readonly RectTransform root;
        readonly RoundedPanelGraphic background;
        readonly TMP_Text copy,status;
        readonly Vector3[] corners=new Vector3[4];
        static readonly Camera.MonoOrStereoscopicEye[] MonoEye={Camera.MonoOrStereoscopicEye.Mono},StereoEyes={Camera.MonoOrStereoscopicEye.Left,Camera.MonoOrStereoscopicEye.Right};
        string measuredStatus,measuredCopy,laidOutStatus,laidOutCopy;float preferredWidth,laidOutWidth=-1;
        public RectTransform VisibleFrame=>root!=null&&root.gameObject.activeInHierarchy?root:null;
        public bool TranscriptVisible=>root!=null&&root.gameObject.activeInHierarchy&&copy.isActiveAndEnabled&&!string.IsNullOrWhiteSpace(copy.text);
        public bool StatusVisible=>root!=null&&root.gameObject.activeInHierarchy&&status.isActiveAndEnabled&&!string.IsNullOrWhiteSpace(status.text);
        public int TranscriptLineLimit=>copy.maxVisibleLines;
        public Vector3 RequestedAnchor{get;private set;}
        public Vector3 PresentedAnchor=>root!=null?root.position:RequestedAnchor;
        public bool ViewportConstrained{get;private set;}
        public bool ReserveSkipSlot{get;set;}
        public Vector2 ReservedWorldSize=>new Vector2(MaximumWidth*UnitsToMetres,(PaddingY*2+MaximumTextHeight(status)+RowGap+MaximumTextHeight(copy))*UnitsToMetres);
        public Vector2 WorldSize=>root!=null?Vector2.Scale(root.rect.size,new Vector2(Mathf.Abs(root.lossyScale.x),Mathf.Abs(root.lossyScale.y))):Vector2.zero;
        float statusUntil,until,worldUnit=UnitsToMetres,currentSphereRadius;Vector3 sphereCentre;
        public NarratorCaptionPresenter(Transform parent)
        {
            var node=new GameObject("Assistant captions",typeof(RectTransform),typeof(Canvas));node.transform.SetParent(parent,false);root=node.GetComponent<RectTransform>();root.pivot=new Vector2(.5f,1);root.localScale=Vector3.one*UnitsToMetres;
            var canvas=node.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=2010;
            background=RerunPanelChrome.Surface(root,"Caption background",new Rect(0,0,1,1),new Color(.018f,.024f,.032f,.86f),9);background.raycastTarget=false;
            status=MakeText("Assistant status",22,new Color(.77f,.83f,.88f));
            copy=MakeText("Assistant caption text",27,Color.white);
            // Caption geometry and text share the same overlay policy; an unrelated
            // menu or data surface must never hide the words inside this stack.
            MenuOverlay.Apply(root);
            node.SetActive(false);
        }
        TMP_Text MakeText(string name,float size,Color color)
        {
            var node=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));node.transform.SetParent(root,false);
            var text=node.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.fontSize=size;text.alignment=TextAlignmentOptions.Center;text.color=color;text.richText=false;text.raycastTarget=false;text.enableAutoSizing=false;text.textWrappingMode=TextWrappingModes.Normal;text.overflowMode=TextOverflowModes.Ellipsis;text.maxVisibleLines=2;text.margin=Vector4.zero;
            return text;
        }
        public void Show(string text,float seconds)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            status.text=Bounded(text,180);statusUntil=Time.unscaledTime+Mathf.Clamp(seconds,1,120);root.gameObject.SetActive(true);
        }
        public void ShowTranscript(string text,float seconds=120)
        {
            copy.text=Bounded(text,720);until=Time.unscaledTime+Mathf.Clamp(seconds,1,120);root.gameObject.SetActive(!string.IsNullOrEmpty(copy.text)||!string.IsNullOrEmpty(status.text));
        }
        static string Bounded(string text,int limit)
        {
            if(string.IsNullOrWhiteSpace(text))return "";
            text=text.Trim();if(text.Length<=limit)return text;
            int end=limit-1;if(end>0&&char.IsHighSurrogate(text[end-1]))end--;
            return text.Substring(0,end)+"…";
        }
        public void Clear(){until=statusUntil=0;copy.text=status.text="";if(root!=null)root.gameObject.SetActive(false);}
        public void Advance(Camera camera,bool speechPlaying,Vector3? spherePosition=null,float sphereRadius=NarratorOrbPresenter.MaximumVisualRadius)
        {
            if(root==null||camera==null||!root.gameObject.activeSelf)return;
            if(Time.unscaledTime>statusUntil)status.text="";
            if(Time.unscaledTime>until&&!speechPlaying)copy.text="";
            if(string.IsNullOrEmpty(status.text)&&string.IsNullOrEmpty(copy.text)){root.gameObject.SetActive(false);return;}
            var head=camera.transform;var sphere=spherePosition??head.position+head.forward*ReferenceDistance;
            sphereCentre=sphere;currentSphereRadius=Mathf.Max(0,sphereRadius);
            RequestedAnchor=sphere-Vector3.up*(ReserveSkipSlot?OnboardingController.SkipCaptionTopOffset:currentSphereRadius+SphereGap);ViewportConstrained=false;
            worldUnit=UnitsToMetres;
            Face(camera,RequestedAnchor);SetWorldScale();
            if(measuredStatus!=status.text||measuredCopy!=copy.text){measuredStatus=status.text;measuredCopy=copy.text;preferredWidth=Mathf.Clamp(Mathf.Max(PreferredWidth(status),PreferredWidth(copy))+PaddingX*2,MinimumWidth,MaximumWidth);}
            float width=preferredWidth;
            Layout(width);
            // Wrap within the visible width where possible, but never translate
            // this world attachment in response to head pose or viewport edges.
            float fitted=WidthWithinFrame(camera,width);
            if(fitted<width-.1f){Layout(fitted);ViewportConstrained=true;}
        }
        void Layout(float width)
        {
            if(laidOutStatus==status.text&&laidOutCopy==copy.text&&Mathf.Abs(laidOutWidth-width)<.01f)return;
            laidOutStatus=status.text;laidOutCopy=copy.text;laidOutWidth=width;
            bool haveStatus=!string.IsNullOrEmpty(status.text),haveCopy=!string.IsNullOrEmpty(copy.text);
            status.gameObject.SetActive(haveStatus);copy.gameObject.SetActive(haveCopy);
            float contentWidth=width-PaddingX*2,statusHeight=haveStatus?TextHeight(status,contentWidth):0,copyHeight=haveCopy?TextHeight(copy,contentWidth):0;
            float gap=haveStatus&&haveCopy?RowGap:0,height=PaddingY*2+statusHeight+gap+copyHeight;
            root.sizeDelta=new Vector2(width,height);SetRect(background.rectTransform,width,height,0);
            if(haveStatus)SetRect(status.rectTransform,contentWidth,statusHeight,-PaddingY);
            if(haveCopy)SetRect(copy.rectTransform,contentWidth,copyHeight,-PaddingY-statusHeight-gap);
        }
        static float PreferredWidth(TMP_Text text)=>string.IsNullOrEmpty(text.text)?0:text.GetPreferredValues(text.text,100000,100000).x;
        static float MaximumTextHeight(TMP_Text text)
        {
            float line=text.fontSize*1.45f;
            if(text.font!=null&&text.font.faceInfo.pointSize>0)line=Mathf.Max(line,text.font.faceInfo.lineHeight/text.font.faceInfo.pointSize*text.fontSize);
            return line*2+4;
        }
        static float TextHeight(TMP_Text text,float width)
        {
            float line=text.fontSize*1.24f;
            if(text.font!=null&&text.font.faceInfo.pointSize>0)line=Mathf.Max(line,text.font.faceInfo.lineHeight/text.font.faceInfo.pointSize*text.fontSize);
            return Mathf.Clamp(Mathf.Ceil(text.GetPreferredValues(text.text,width,100000).y)+4,line,line*2+4);
        }
        static void SetRect(RectTransform rect,float width,float height,float y)
        {
            rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);rect.pivot=new Vector2(.5f,1);rect.anchoredPosition=new Vector2(0,y);rect.sizeDelta=new Vector2(width,height);
        }
        void Face(Camera camera,Vector3 position)
        {
            if(ReserveSkipSlot)position.y=Mathf.Min(position.y,sphereCentre.y-OnboardingController.SkipCaptionTopOffset);
            root.SetPositionAndRotation(position,UiSurfaceOrientation.Facing(position-camera.transform.position,root.rotation));
        }
        void SetWorldScale()
        {
            var scale=root.parent!=null?root.parent.lossyScale:Vector3.one;
            root.localScale=new Vector3(worldUnit/Mathf.Max(.000001f,Mathf.Abs(scale.x)),worldUnit/Mathf.Max(.000001f,Mathf.Abs(scale.y)),worldUnit/Mathf.Max(.000001f,Mathf.Abs(scale.z)));
        }
        float WidthWithinFrame(Camera camera,float width)
        {
            float result=width;root.GetWorldCorners(corners);
            foreach(var eye in Eyes(camera)){
                var anchor=camera.WorldToViewportPoint(root.position,eye);if(anchor.z<=camera.nearClipPlane)continue;
                float room=Mathf.Min(anchor.x-ViewportMargin,1-ViewportMargin-anchor.x),half=0;
                foreach(var corner in corners){var point=camera.WorldToViewportPoint(corner,eye);half=Mathf.Max(half,Mathf.Abs(point.x-anchor.x));}
                if(half>0&&room<half)result=Mathf.Min(result,width*Mathf.Max(0,room)/half);
            }
            return Mathf.Clamp(result,Mathf.Min(width,MinimumFrameWidth),width);
        }
        static Camera.MonoOrStereoscopicEye[] Eyes(Camera camera)=>camera.stereoEnabled?StereoEyes:MonoEye;
        public void Dispose(){if(root==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(root.gameObject);else UnityEngine.Object.DestroyImmediate(root.gameObject);}
    }
}
