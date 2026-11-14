using System;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Physical-size explicit confirmation controls and map-space destination feedback.</summary>
    public sealed class Go2NavigationPresentation:MonoBehaviour
    {
        static readonly Rect ConfirmRect=new Rect(-230,-65,220,60),CancelRect=new Rect(10,-65,220,60),StopRect=new Rect(-110,-65,220,60),LatchedStopRect=new Rect(-230,-65,140,60),ResumeRect=new Rect(-70,-65,300,60);
        RectTransform panel,confirmRoot,cancelRoot,stopRoot,resumeRoot;Canvas canvas;Text status,confirm,cancel,stop,resume;CanvasGroup resumeGroup;Camera head;RerunTheme theme;Go2DemoSession session;
        LineRenderer circle;LineRenderer[] stem;Material line;bool marker;Vector3 center,normal;float mapScale;bool frozen;
        public bool Captured{get;private set;}
        public string ServiceStatus{get;set;}
        public event Action ConfirmRequested,CancelRequested,StopRequested,ResumeRequested;
        public void Initialize(RerunTheme style,Camera camera,Go2DemoSession controls)
        {
            theme=style;head=camera;session=controls;var go=new GameObject("Go2 navigation confirmation",typeof(RectTransform),typeof(Canvas));go.transform.SetParent(transform,false);panel=go.GetComponent<RectTransform>();panel.sizeDelta=new Vector2(500,160);canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            RerunPanelChrome.Surface(panel,"Go2 controls hairline",new Rect(-252,-82,504,164),theme.stroke,theme.radiusPanel+2);
            RerunPanelChrome.Surface(panel,"Go2 destination controls",new Rect(-250,-80,500,160),theme.panel,theme.radiusPanel);
            status=RerunPanelChrome.Label(panel,"",new Rect(-230,5,460,65),theme,24);status.alignment=TextAnchor.MiddleCenter;status.resizeTextForBestFit=true;status.resizeTextMinSize=18;status.resizeTextMaxSize=24;status.gameObject.name="Go2 navigation status";
            confirmRoot=Button("Go2 Confirm control",ConfirmRect,UiLocalization.Text("Confirm"),out confirm);
            cancelRoot=Button("Go2 Cancel control",CancelRect,UiLocalization.Text("Cancel"),out cancel);
            stopRoot=Button("Go2 Stop control",StopRect,"STOP",out stop,true);
            resumeRoot=Button("Go2 Resume control",ResumeRect,UiLocalization.Text("Resume operation"),out resume);resumeGroup=resumeRoot.gameObject.AddComponent<CanvasGroup>();
            MenuOverlay.Apply(panel);
            line=new Material(Shader.Find("Sprites/Default"));circle=Line("Go2 destination circle");circle.loop=true;circle.positionCount=64;
            stem=new LineRenderer[10];for(int i=0;i<stem.Length;i++){stem[i]=Line("Go2 dotted stem");stem[i].positionCount=2;}
        }
        RectTransform Button(string name,Rect bounds,string caption,out Text label,bool danger=false)
        {
            var node=new GameObject(name,typeof(RectTransform));var root=node.GetComponent<RectTransform>();root.SetParent(panel,false);root.anchoredPosition=bounds.center;root.sizeDelta=bounds.size;
            var surface=UiButton.Create(root,name+" surface",new Rect(-bounds.width/2,-bounds.height/2,bounds.width,bounds.height),caption,theme,out label,fontSize:26);
            if(danger){surface.color=Color.Lerp(theme.title,theme.error,.35f);surface.GetComponent<RadialHoverFeedback>().Initialize(theme,surface.color);}
            label.color=theme.textStrong;ControlHover.Bind(surface,theme);return root;
        }
        LineRenderer Line(string name){var go=new GameObject(name);go.transform.SetParent(transform,false);var result=go.AddComponent<LineRenderer>();result.sharedMaterial=line;result.useWorldSpace=true;result.startColor=result.endColor=theme.selection;result.numCapVertices=3;result.enabled=false;return result;}
        public void PresentMarker(Vector3 world,Vector3 up,float scale,bool isFrozen){marker=true;center=world;normal=up.normalized;mapScale=Mathf.Max(.0001f,scale);frozen=isFrozen;}
        public void ClearMarker(){marker=false;}
        void LateUpdate()
        {
            if(session==null)return;bool candidate=session.Phase==Go2CandidatePhase.Frozen;bool checking=session.Phase==Go2CandidatePhase.Checking;
            canvas.enabled=session.Enabled;status.text=candidate&&session.CanPlan?UiLocalization.Text("Confirm destination")+" · "+Mathf.CeilToInt((float)session.RemainingSeconds)+" s":Go2DemoStatusCopy.Message(session.Reason)+(session.Phase==Go2CandidatePhase.None&&!session.TerminalFeedbackVisible&&!string.IsNullOrEmpty(ServiceStatus)?" · "+ServiceStatus:"");
            confirmRoot.gameObject.SetActive(candidate&&session.CanPlan);cancelRoot.gameObject.SetActive(candidate||checking);stopRoot.gameObject.SetActive(!candidate&&!checking);
            bool showResume=session.SafetySupported&&session.SafetyStopped&&!candidate&&!checking;resumeRoot.gameObject.SetActive(showResume);resumeGroup.alpha=session.CanResume?1:.45f;
            var stopBounds=showResume?LatchedStopRect:StopRect;stopRoot.anchoredPosition=stopBounds.center;stopRoot.sizeDelta=stopBounds.size;
            var stopSurface=stopRoot.GetComponentInChildren<RoundedPanelGraphic>(true).rectTransform;stopSurface.sizeDelta=stopBounds.size;stop.rectTransform.sizeDelta=new Vector2(stopBounds.width-24,stop.rectTransform.sizeDelta.y);
            panel.transform.position=marker&&frozen?center+Vector3.up*.16f:head.transform.position+head.transform.forward*.65f-head.transform.up*.24f;
            panel.transform.rotation=Quaternion.LookRotation(panel.transform.position-head.transform.position,Vector3.up);panel.transform.localScale=Vector3.one*.0009f;
            circle.enabled=marker&&session.Enabled;foreach(var segment in stem)segment.enabled=marker&&session.Enabled;
            if(!marker)return;var tangent=Vector3.Cross(normal,Mathf.Abs(normal.y)>.9f?Vector3.right:Vector3.up).normalized;var bitangent=Vector3.Cross(normal,tangent);float radius=.1f*mapScale;float width=Mathf.Max(.0007f,.006f*mapScale);circle.startWidth=circle.endWidth=width;
            for(int i=0;i<64;i++){float a=i*Mathf.PI*2/64;circle.SetPosition(i,center+normal*.003f*mapScale+(tangent*Mathf.Cos(a)+bitangent*Mathf.Sin(a))*radius);}
            float height=Mathf.Max(.07f,.3f*mapScale);for(int i=0;i<stem.Length;i++){stem[i].startWidth=stem[i].endWidth=width*.65f;stem[i].SetPosition(0,center+Vector3.up*(height*i/stem.Length));stem[i].SetPosition(1,center+Vector3.up*(height*(i+.5f)/stem.Length));}
        }
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return canvas!=null&&canvas.enabled&&new Plane(panel.forward,panel.position).Raycast(ray,out distance)&&distance>=0&&distance<=3&&new Rect(-250,-80,500,160).Contains((Vector2)panel.InverseTransformPoint(ray.GetPoint(distance)));}
        public Transform ContactFrame(Ray ray)=>RaycastDistance(ray,out _)?panel:null;
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;if(canvas==null||!canvas.enabled)return false;var local=(Vector2)panel.InverseTransformPoint(tip);if(!new Rect(-250,-80,500,160).Contains(local))return false;distance=Mathf.Abs(Vector3.Dot(tip-panel.position,panel.forward));if(distance>.012f)return false;ray=new Ray(tip-panel.forward*.1f,panel.forward);return true;}
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            if(!held){Captured=false;return;}if(Captured||!pressed||!RaycastDistance(ray,out var d))return;var local=(Vector2)panel.InverseTransformPoint(ray.GetPoint(d));Captured=true;
            if(session.Phase==Go2CandidatePhase.Frozen&&session.CanPlan&&ConfirmRect.Contains(local))ConfirmRequested?.Invoke();else if((session.Phase==Go2CandidatePhase.Frozen||session.Phase==Go2CandidatePhase.Checking)&&CancelRect.Contains(local))CancelRequested?.Invoke();else if(session.Phase!=Go2CandidatePhase.Frozen&&session.Phase!=Go2CandidatePhase.Checking){if(session.SafetyStopped&&ResumeRect.Contains(local)){if(session.CanResume)ResumeRequested?.Invoke();}else if((session.SafetyStopped?LatchedStopRect:StopRect).Contains(local))StopRequested?.Invoke();}
        }
        public void Release(){Captured=false;}
        void OnDisable(){Release();if(canvas!=null)canvas.enabled=false;if(circle!=null)circle.enabled=false;if(stem!=null)foreach(var segment in stem)segment.enabled=false;}
        void OnDestroy(){if(line!=null){if(Application.isPlaying)Destroy(line);else DestroyImmediate(line);}}
    }
}
