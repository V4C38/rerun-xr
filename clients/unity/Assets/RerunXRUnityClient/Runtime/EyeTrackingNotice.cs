using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class EyeTrackingNotice:MonoBehaviour
    {
        Material material;Canvas canvas;CanvasGroup fade;Transform plate;TimelinePointerInput input;float lost,found,alpha;
        void Start()
        {
            input=GetComponent<TimelinePointerInput>();var go=new GameObject("Tracking notification",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));plate=go.transform;canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;fade=go.GetComponent<CanvasGroup>();
            var theme=input.presenter.theme;go.GetComponent<RectTransform>().sizeDelta=new Vector2(300,65);plate.localScale=Vector3.one*.001f;
            RerunPanelChrome.Surface(plate,"Notification",new Rect(-150,-32.5f,300,65),new Color(.125f,.125f,.133f,.94f),32.5f);
            var text=RerunPanelChrome.Label(plate,UiLocalization.Text("Eye tracking unavailable"),new Rect(-87,-24,220,48),theme,17);text.color=Color.white;
            var glyph=new GameObject("Crossed eye",typeof(RectTransform),typeof(CanvasRenderer),typeof(CrossedEyeGraphic));glyph.transform.SetParent(plate,false);glyph.GetComponent<RectTransform>().anchoredPosition=new Vector2(-116,0);glyph.GetComponent<RectTransform>().sizeDelta=Vector2.one*28;glyph.GetComponent<CrossedEyeGraphic>().color=Color.white;canvas.overrideSorting=true;canvas.sortingOrder=1000;material=new Material(Resources.Load<Shader>("XRHands/NotificationOverlay"));foreach(var graphic in go.GetComponentsInChildren<Graphic>()){graphic.material=material;graphic.raycastTarget=false;}canvas.enabled=false;
        }
        void LateUpdate()
        {
            if(input?.presenter?.view==null||canvas==null)return;if(input.presenter.Onboarding?.Step==TutorialStep.Boot){canvas.enabled=false;return;}float dt=PresentationTime.DeltaTime;if(Application.isEditor||!UnityEngine.XR.XRSettings.isDeviceActive){canvas.enabled=false;return;}input.EyeRay(out _);
            if(input.GazeAvailable){found+=dt;lost=0;}else{lost+=dt;found=0;}
            bool show=!input.EyeTrackingInitializing&&(lost>2f||(alpha>0&&found<.2f));alpha=Mathf.MoveTowards(alpha,show?1:0,dt/(show?.12f:.18f));canvas.enabled=alpha>0;fade.alpha=alpha;
            var head=input.presenter.view;PoseFor(head,0,out var target,out var q);var t=1-Mathf.Exp(-12*dt);plate.position=Vector3.Lerp(plate.position,target,t);plate.rotation=Quaternion.Slerp(plate.rotation,q,t);var level=plate.eulerAngles;level.z=0;plate.rotation=Quaternion.Euler(level);
        }
        public static void PoseFor(Camera head,float offset,out Vector3 position,out Quaternion rotation){var angles=head.transform.eulerAngles;angles.z=0;var orientation=Quaternion.Euler(angles);position=head.transform.position+orientation*new Vector3(0,-.9f*.45f/Mathf.Max(.1f,head.projectionMatrix.m11)+offset,.9f);angles.x-=12;rotation=Quaternion.Euler(angles);}
        void OnDestroy(){if(plate!=null)Destroy(plate.gameObject);if(material!=null)Destroy(material);}
    }
    public sealed class CrossedEyeGraphic:MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();void Line(Vector2 a,Vector2 b){var n=new Vector2(-(b-a).y,(b-a).x).normalized;int i=mesh.currentVertCount;mesh.AddVert(a+n,color,Vector2.zero);mesh.AddVert(b+n,color,Vector2.zero);mesh.AddVert(b-n,color,Vector2.zero);mesh.AddVert(a-n,color,Vector2.zero);mesh.AddTriangle(i,i+1,i+2);mesh.AddTriangle(i,i+2,i+3);}
            for(int i=0;i<32;i++){float a=i*Mathf.PI/16,b=(i+1)*Mathf.PI/16;Line(new Vector2(Mathf.Cos(a)*12,Mathf.Sin(a)*7),new Vector2(Mathf.Cos(b)*12,Mathf.Sin(b)*7));}Line(new Vector2(-12,12),new Vector2(12,-12));raycastTarget=false;
        }
    }
}
