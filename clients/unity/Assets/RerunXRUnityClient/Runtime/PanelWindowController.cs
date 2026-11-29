using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Common chrome, independent of recorded contents and their canvas lifetime.</summary>
    [DefaultExecutionOrder(900)]
    public sealed class PanelWindowController : MonoBehaviour
    {
        public enum Handle {None,Move,ResizeLeft,ResizeRight,Minimize,Close,Restore,Primary,Pin,Back}
        readonly float[] hoverStrengths = new float[(int)Handle.Back + 1];
        static readonly List<PanelWindowController> windows=new List<PanelWindowController>();
        public static IReadOnlyList<PanelWindowController> Windows=>windows;
        public enum WindowChange { Closed,Opened,Minimized,Removed }
        public static event Action<PanelWindowController,WindowChange> Changed;
        RerunPanelChrome chrome;RerunTheme theme;PanelGrabAnchor anchor;
        Transform target;Canvas targetCanvas,windowCanvas;GameObject widgets;
        RoundedPanelGraphic leftVertical,rightVertical;
        RoundedPanelGraphic drag,left,right,minimize,close,collapsed,primary,pin,back;
        Text collapsedTitle,minimizeLabel,primaryLabel,backLabel;CameraActionGraphic cameraIcon;
        Action customClose,primaryAction,backAction;Func<bool> primaryEnabled;
        PanelReveal controlsReveal;
        Vector3 minimizedPosition;Quaternion minimizedRotation;float minimizedScale;
        float hoverUntil,hoverAlpha;int hoverFrame=-1;
        public float ControlsOpacity=>hoverAlpha;
        public void EvaluateHoverAt(float now,float deltaTime){hoverAlpha=Mathf.MoveTowards(hoverAlpha,Minimized||Captured||TutorialEmphasis||now<hoverUntil?1:0,deltaTime/(now<hoverUntil||Captured||TutorialEmphasis?.12f:.18f));}
        public bool TutorialEmphasis;
        bool sourceVisible=true,sourceContentVisible=true,renderContentAllowed=true,standalone,hovered;
        public bool SourceContentVisible=>sourceContentVisible;
        public void SetSourceContentVisible(bool value){sourceContentVisible=value;if(!value){Release();if(anchor?.Driver!=null)anchor.Driver.requested=false;}}
        Handle capture;
        public bool Closed {get;private set;}
        public bool Minimized {get;private set;}
        public bool Captured=>capture!=Handle.None;
        public bool Standalone=>standalone;
        // Actual control canvas/fade state decides depth coverage, including a
        // minimized strip or the final frames of a closing animation.
        internal bool DepthControlsVisible=>isActiveAndEnabled&&!standalone&&anchor?.Workspace!=null&&target!=null&&target.gameObject.activeInHierarchy&&renderContentAllowed&&widgets!=null&&widgets.activeInHierarchy;
        public bool ContentInteractive=>Available&&!Closed&&!Minimized&&(!Application.isPlaying||anchor?.Driver==null||anchor.Driver.Interactive);
        public string Title=>chrome?.Title?.text??name;
        public Transform Target=>target;
        public Transform ControlFrame=>widgets==null?null:widgets.transform;
        public float FooterHeight;
        public bool CanClose=true,CanMinimize=true;public Action<Vector2> ResizeContent;Matrix4x4 resizeWorldToLocal,resizeLocalToWorld;Plane contentResizePlane;Vector2 contentResizeStart;float contentResizeSide;
        public Rect MoveRect {get;private set;}
        public Rect LeftResizeRect {get;private set;}
        public Rect RightResizeRect {get;private set;}
        public Rect MinimizeRect {get;private set;}
        public Rect CloseRect {get;private set;}
        public Rect RestoreRect {get;private set;}
        public Rect PrimaryRect {get;private set;}
        public Rect BackRect {get;private set;}
        public void SetBackAction(Action action){backAction=action;}
        public Rect PinRect {get;private set;}
        bool PermanentTimeline=>target!=null&&target.GetComponent<TimelinePanel>()!=null;
        bool Available=>target!=null&&target.gameObject.activeInHierarchy&&sourceVisible&&sourceContentVisible&&renderContentAllowed&&(standalone||anchor?.Workspace!=null&&anchor.Workspace.requested&&anchor.Workspace.ContentReady&&!anchor.Workspace.MenuSuspended&&anchor.Workspace.MenuVisibility>=.999f);
        public static PanelWindowController Attach(RerunPanelChrome chrome,RerunTheme theme)
        {
            var value=chrome.GetComponent<PanelWindowController>();if(value==null)value=chrome.gameObject.AddComponent<PanelWindowController>();
            value.chrome=chrome;value.theme=theme;value.target=chrome.transform;value.targetCanvas=chrome.GetComponent<Canvas>();
            if(!windows.Contains(value))windows.Add(value);if(value.widgets==null)value.Build();value.Bind(chrome.GetComponent<PanelGrabAnchor>());return value;
        }
        void OnEnable(){if(!windows.Contains(this))windows.Add(this);if(widgets!=null)widgets.SetActive(true);Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;Release();if(widgets!=null)widgets.SetActive(false);}
        void OnDestroy(){windows.Remove(this);if(widgets!=null){if(Application.isPlaying)Destroy(widgets);else DestroyImmediate(widgets);}Changed?.Invoke(this,WindowChange.Removed);}
        public void Bind(PanelGrabAnchor value){if(value!=null)anchor=value;}
        public void BindStandalone(Transform owner,Camera head,string identity,Action onClose)
        {
            target=owner;targetCanvas=owner.GetComponent<Canvas>();standalone=true;customClose=onClose;
            anchor=owner.GetComponent<PanelGrabAnchor>();if(anchor==null)anchor=owner.gameObject.AddComponent<PanelGrabAnchor>();
            anchor.ConfigureStandalone(theme,head);anchor.SetPersistenceIdentity("application",identity);sourceVisible=true;Open();
        }
        public void SetPrimaryAction(string label,Action action,Func<bool> enabled)
        {bool camera=label=="Camera";primaryLabel.text=camera?"":label;cameraIcon.gameObject.SetActive(camera);primaryAction=action;primaryEnabled=enabled;}
        public void SetSourceVisible(bool visible){sourceVisible=visible;}
        void Build()
        {
            widgets=new GameObject("Window controls",typeof(RectTransform),typeof(Canvas));controlsReveal=PanelReveal.Ensure(widgets);windowCanvas=widgets.GetComponent<Canvas>();windowCanvas.renderMode=RenderMode.WorldSpace;
            back=RerunPanelChrome.Surface(widgets.transform,"Back",new Rect(),theme.title,theme.radiusChip);
            backLabel=RerunPanelChrome.Label(back.transform,UiLocalization.Text("‹ Back"),new Rect(-70,-25,140,50),theme,RerunTheme.DefaultBodyTextSize);backLabel.alignment=TextAnchor.MiddleCenter;
            drag=RerunPanelChrome.Surface(widgets.transform,"Move panel",new Rect(),theme.textSubdued,5);
            left=RerunPanelChrome.Surface(widgets.transform,"Resize left corner",new Rect(),theme.title,12);
            right=RerunPanelChrome.Surface(widgets.transform,"Resize right corner",new Rect(),theme.title,12);
            leftVertical=RerunPanelChrome.Surface(widgets.transform,"Left corner upright",new Rect(),theme.textSubdued,5);
            rightVertical=RerunPanelChrome.Surface(widgets.transform,"Right corner upright",new Rect(),theme.textSubdued,5);
            minimize=RerunPanelChrome.Surface(widgets.transform,"Minimize panel",new Rect(),theme.title,theme.radiusChip);
            close=RerunPanelChrome.Surface(widgets.transform,"Close panel",new Rect(),theme.title,theme.radiusChip);
            pin=RerunPanelChrome.Surface(widgets.transform,"Pin to default",new Rect(),theme.title,theme.radiusChip);
            var pinIcon=new GameObject("Pin icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(PinGraphic));pinIcon.transform.SetParent(pin.transform,false);pinIcon.GetComponent<RectTransform>().sizeDelta=Vector2.one*30;pinIcon.GetComponent<PinGraphic>().color=theme.text;
            primary=RerunPanelChrome.Surface(widgets.transform,"Panel action",new Rect(),theme.title,theme.radiusChip);
            primaryLabel=RerunPanelChrome.Label(primary.transform,"",new Rect(-30,-30,60,60),theme,16);primaryLabel.alignment=TextAnchor.MiddleCenter;
            var iconObject=new GameObject("Camera icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(CameraActionGraphic));iconObject.transform.SetParent(primary.transform,false);
            cameraIcon=iconObject.GetComponent<CameraActionGraphic>();cameraIcon.color=theme.text;cameraIcon.raycastTarget=false;cameraIcon.rectTransform.sizeDelta=new Vector2(30,30);cameraIcon.gameObject.SetActive(false);
            foreach(var control in new[]{back,minimize,close,pin,primary,left,right,drag,leftVertical,rightVertical}){control.gameObject.AddComponent<RadialHoverFeedback>().Initialize(theme,control.color,control==left||control==right||control==drag||control==leftVertical||control==rightVertical?(Color?)theme.controlHover:null);VolumePanelDepth.RegisterWorldControl(control,this);}
            collapsed=RerunPanelChrome.Surface(widgets.transform,"Minimized panel",new Rect(),theme.panel,theme.radiusPanel);VolumePanelDepth.RegisterWorldControl(collapsed,this);
            // The admission owner uses the same logical Hit as Pointer, including action padding.
            BindActionAdmission(back,Handle.Back);BindActionAdmission(minimize,Handle.Minimize);BindActionAdmission(close,Handle.Close);
            BindActionAdmission(pin,Handle.Pin);BindActionAdmission(primary,Handle.Primary);BindActionAdmission(collapsed,Handle.Restore);
            collapsedTitle=RerunPanelChrome.Label(widgets.transform,"",new Rect(),theme,18);
            minimizeLabel=RerunPanelChrome.Label(minimize.transform,"−",new Rect(-25,-25,50,50),theme,26);minimizeLabel.alignment=TextAnchor.MiddleCenter;
            var closeLabel=RerunPanelChrome.Label(close.transform,"×",new Rect(-25,-25,50,50),theme,26);closeLabel.alignment=TextAnchor.MiddleCenter;
        }
        void BindActionAdmission(Graphic graphic,Handle action){ButtonActivationGuard.Bind(graphic,ray=>Hit(ray,out var hit,out var distance)&&hit==action?distance:float.PositiveInfinity);}
        void SetAction(Graphic graphic,Rect hit){float inset=Mathf.Min(Mathf.Min(hit.width,hit.height)*.15f,.004f/Mathf.Max(.000001f,target.lossyScale.x));Set(graphic,new Rect(hit.x+inset,hit.y+inset,hit.width-2*inset,hit.height-2*inset));}
        void Layout()
        {
            var size=chrome.PanelSize;float half=Minimized?Mathf.Max(180,Mathf.Min(260,size.x*.5f)):size.x*.5f;
            float bottom=Minimized?-30:-size.y*.5f,top=Minimized?30:size.y*.5f;
            var view=anchor?.HeadView??Camera.main;float distanceScale=Mathf.Clamp(view!=null?Vector3.Distance(view.transform.position,target.position)/.7f:1,1,theme.controlDistanceMaximum);
            float hit=.0375f*distanceScale/Mathf.Max(.000001f,target.lossyScale.x),gap=.006f/Mathf.Max(.000001f,target.lossyScale.x);
            bool showClose=!PermanentTimeline&&CanClose,showMinimize=!PermanentTimeline&&CanMinimize;
            float rightActions=1+(showClose?1:0)+(showMinimize?1:0)+(primaryAction!=null?1:0);
            float actionUnits=rightActions+(backAction!=null?2.5f:0);float fit=Mathf.Min(1,half*2/(actionUnits*hit+Mathf.Ceil(actionUnits)*gap));hit*=fit;gap*=fit;
            float handleHit=Mathf.Max(theme.minimumControlSize,.022f/Mathf.Max(.000001f,target.lossyScale.x));
            MoveRect=new Rect(-120,bottom-FooterHeight-handleHit-8,240,handleHit);
            LeftResizeRect=new Rect(-half-hit*.5f,bottom-hit*.5f,hit,hit);
            RightResizeRect=new Rect(half-hit*.5f,bottom-hit*.5f,hit,hit);
            int actionSlot=0;
            Rect NextAction(){actionSlot++;return new Rect(half-actionSlot*hit-(actionSlot-1)*gap,top+gap,hit,hit);}
            CloseRect=showClose?NextAction():Rect.zero;MinimizeRect=showMinimize?NextAction():Rect.zero;
            foreach(var button in new[]{close,minimize,pin,primary})if(button!=null)foreach(Transform child in button.transform)child.localScale=Vector3.one*(hit*.45f/26);
            float backRight=Mathf.Min(-half+hit*2.5f,half-rightActions*(hit+gap));
            backLabel.rectTransform.localScale=Vector3.one*(hit/60f);
            BackRect=new Rect(backRight-hit*2.5f,top+gap,hit*2.5f,hit);SetAction(back,BackRect);back.gameObject.SetActive(!Minimized&&backAction!=null);
            RestoreRect=new Rect(-half,-30,half*2,60);
            PinRect=NextAction();SetAction(pin,PinRect);close.gameObject.SetActive(showClose);minimize.gameObject.SetActive(showMinimize);
            PrimaryRect=primaryAction!=null?NextAction():Rect.zero;SetAction(primary,PrimaryRect);primary.gameObject.SetActive(!Minimized&&primaryAction!=null&&(primaryEnabled?.Invoke()??true));
            float length=56,thickness=theme.controlStrokeWidth/Mathf.Max(.000001f,target.lossyScale.x);
            float cornerGap=.008f/Mathf.Max(.000001f,target.lossyScale.x);float cornerX=half+cornerGap,cornerY=bottom-cornerGap;
            Set(drag,new Rect(MoveRect.x+36,MoveRect.center.y-thickness/2,168,thickness));
            Set(left,new Rect(-cornerX-thickness/2,cornerY-thickness/2,length+thickness/2,thickness));Set(right,new Rect(cornerX-length,cornerY-thickness/2,length+thickness/2,thickness));
            Set(leftVertical,new Rect(-cornerX-thickness/2,cornerY,thickness,length));Set(rightVertical,new Rect(cornerX-thickness/2,cornerY,thickness,length));
            LeftResizeRect=new Rect(-cornerX-handleHit/2,cornerY-handleHit/2,Mathf.Max(handleHit,length+15),Mathf.Max(handleHit,length+15));
            RightResizeRect=new Rect(cornerX-Mathf.Max(handleHit,length+15)+handleHit/2,cornerY-handleHit/2,Mathf.Max(handleHit,length+15),Mathf.Max(handleHit,length+15));SetAction(minimize,MinimizeRect);SetAction(close,CloseRect);Set(collapsed,RestoreRect);
            collapsed.gameObject.SetActive(Minimized);collapsedTitle.gameObject.SetActive(Minimized);collapsedTitle.text=Title;
            collapsedTitle.rectTransform.anchoredPosition=RestoreRect.center;collapsedTitle.rectTransform.sizeDelta=new Vector2(RestoreRect.width-32,60);
            leftVertical.gameObject.SetActive(!Minimized);rightVertical.gameObject.SetActive(!Minimized);leftVertical.color=left.color;rightVertical.color=right.color;
            left.gameObject.SetActive(!Minimized);right.gameObject.SetActive(!Minimized);minimizeLabel.text=Minimized?"+":"−";
        }
        static void Set(Graphic graphic,Rect rect){graphic.rectTransform.anchoredPosition=rect.center;graphic.rectTransform.sizeDelta=rect.size;}
        void LateUpdate(){Refresh();}
        [BeforeRenderOrder(1000)]void BeforeRender(){Refresh();}
        void Refresh()
        {
            if(chrome==null||widgets==null||target==null)return;
            if(anchor==null)anchor=target.GetComponent<PanelGrabAnchor>();
            if(standalone)MenuOverlay.Apply(widgets.transform);
            Layout();widgets.transform.SetPositionAndRotation(target.position,target.rotation);float fullScale=Mathf.Max(.000001f,anchor?.Driver?.PresentedScale??target.lossyScale.x);widgets.transform.localScale=Vector3.one*fullScale;
            var top=target.TransformPoint(new Vector3(0,chrome.PanelSize.y*.5f,0));widgets.transform.position=top-target.up*(chrome.PanelSize.y*.5f*fullScale);
            bool show=Available&&!Closed;
            var driver=anchor?.Driver;
            // The body driver also owns its chrome throughout an exit. Switching to
            // a second reveal on close produces a scale/position jump mid-animation.
            if(driver!=null&&Minimized){
                // The minimized strip is a stable window state, independent of
                // the body finishing its exit beneath it.
                widgets.transform.SetPositionAndRotation(minimizedPosition,minimizedRotation);widgets.transform.localScale=Vector3.one*minimizedScale;
                widgets.GetComponent<CanvasGroup>().alpha=1;windowCanvas.enabled=show;
            }else if(driver!=null){
                widgets.transform.SetPositionAndRotation(top-target.up*(chrome.PanelSize.y*.5f*fullScale),target.rotation);
                widgets.transform.localScale=Vector3.one*fullScale;
                PanelReveal.ApplyProgress(widgets.transform,chrome.PanelSize.y,driver.RevealPhase);
                windowCanvas.enabled=renderContentAllowed&&target.gameObject.activeInHierarchy&&driver.Visibility!=WorkspaceVisibility.Hidden&&(sourceVisible||driver.Visibility==WorkspaceVisibility.Closing);
            }else{
                controlsReveal.SetVisible(show);controlsReveal.Apply(Minimized?60:chrome.PanelSize.y,Application.isPlaying?PresentationTime.DeltaTime:RerunTheme.PanelRevealSeconds);
                windowCanvas.enabled=show||controlsReveal.Progress>0;
            }
            if(hoverFrame!=Time.frameCount){hoverFrame=Time.frameCount;if(Application.isPlaying)EvaluateHoverAt(PresentationTime.Now,PresentationTime.DeltaTime);else hoverAlpha=1;}
            var hoverGroup=widgets.GetComponent<CanvasGroup>();if(hoverGroup!=null)hoverGroup.alpha*=hoverAlpha;
            RefreshContentCanvas(driver);
            if(!show&&Captured)Release();
        }
        public bool RaycastDistance(Ray ray,out float distance)=>Hit(ray,out _,out distance);
        public bool Hit(Ray ray,out Handle handle,out float distance)
        {
            handle=Handle.None;distance=0;
            if(!Available||Closed||Application.isPlaying&&!Minimized&&anchor?.Driver!=null&&!anchor.Driver.Interactive||widgets==null||!new Plane(widgets.transform.forward,widgets.transform.position).Raycast(ray,out distance)||distance<0||distance>5)return false;
            Layout();var p=(Vector2)widgets.transform.InverseTransformPoint(ray.GetPoint(distance));
            if(!Minimized&&backAction!=null&&BackRect.Contains(p))handle=Handle.Back;else if(!Minimized&&primaryAction!=null&&(primaryEnabled?.Invoke()??true)&&PrimaryRect.Contains(p))handle=Handle.Primary;else if(PinRect.Contains(p))handle=Handle.Pin;else if(!PermanentTimeline&&CanClose&&CloseRect.Contains(p))handle=Handle.Close;else if(!PermanentTimeline&&CanMinimize&&MinimizeRect.Contains(p))handle=Handle.Minimize;
            else if(MoveRect.Contains(p))handle=Handle.Move;
            else if(!Minimized&&LeftResizeRect.Contains(p))handle=Handle.ResizeLeft;
            else if(!Minimized&&RightResizeRect.Contains(p))handle=Handle.ResizeRight;
            else if(Minimized&&RestoreRect.Contains(p))handle=Handle.Restore;
            return handle!=Handle.None;
        }
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=Hit(ray,out var handle,out var distance);hovered=hit;
            if(pressed&&hit)
            {
                if(handle==Handle.Back){backAction?.Invoke();return true;}
                if(handle==Handle.Pin){anchor?.PinToDefault();return true;}
                if(handle==Handle.Primary){primaryAction?.Invoke();return true;}
                if(handle==Handle.Close){Close();return true;}
                if(handle==Handle.Minimize||handle==Handle.Restore){ToggleMinimized();return true;}
                if(anchor==null)return true;
                capture=handle;
                if(handle==Handle.Move)anchor.BeginGrab(ray,distance);
                else
                {
                    var size=chrome.PanelSize;float side=handle==Handle.ResizeLeft?-1:1;
                    var corner=target.TransformPoint(new Vector3(side*size.x*.5f,-size.y*.5f,0));
                    var opposite=target.TransformPoint(new Vector3(-side*size.x*.5f,size.y*.5f,0));
                    if(ResizeContent!=null){resizeWorldToLocal=target.worldToLocalMatrix;resizeLocalToWorld=target.localToWorldMatrix;contentResizePlane=new Plane(target.forward,target.position);contentResizeStart=size;contentResizeSide=side;anchor.BeginContentResize(corner);}else anchor.BeginResize(ray,opposite,corner);
                }
            }
            if(Captured){if(held){if(ResizeContent!=null&&(capture==Handle.ResizeLeft||capture==Handle.ResizeRight)){
                if(contentResizePlane.Raycast(ray,out var depth)){var point=resizeWorldToLocal.MultiplyPoint3x4(ray.GetPoint(depth));var opposite=new Vector2(-contentResizeSide*contentResizeStart.x/2,contentResizeStart.y/2);var wanted=new Vector2(contentResizeSide*(point.x-opposite.x),opposite.y-point.y);ResizeContent(wanted);var actual=chrome.PanelSize;var center=new Vector3(opposite.x+contentResizeSide*actual.x/2,opposite.y-actual.y/2,0);anchor.MoveContentTo(resizeLocalToWorld.MultiplyPoint3x4(center));}
            }else anchor?.UpdateGrab(ray);}else Release();}
            back.color=handle==Handle.Back?theme.hover:theme.title;pin.color=handle==Handle.Pin?theme.hover:theme.title;close.color=handle==Handle.Close?theme.hover:theme.title;minimize.color=handle==Handle.Minimize?theme.hover:theme.title;primary.color=handle==Handle.Primary?theme.hover:theme.title;
            drag.color=handle==Handle.Move?theme.hover:theme.textSubdued;left.color=handle==Handle.ResizeLeft?theme.hover:theme.textSubdued;right.color=handle==Handle.ResizeRight?theme.hover:theme.textSubdued;
            return hit||Captured;
        }
        public void AdjustDepth(float delta){if(capture==Handle.Move)anchor?.AdjustDepth(delta);}
        public void Release(){capture=Handle.None;anchor?.EndGrab();hovered=false;}
        public void ToggleMinimized(){if(!CanMinimize)return;Release();if(!Minimized&&widgets!=null){minimizedScale=Mathf.Max(.000001f,anchor?.Driver?.PresentedScale??target.lossyScale.x);minimizedRotation=target.rotation;minimizedPosition=target.TransformPoint(Vector3.up*(chrome.PanelSize.y*.5f))-target.up*(30*minimizedScale);}Minimized=!Minimized;if(anchor?.Driver!=null)anchor.Driver.requested=!Minimized&&sourceContentVisible;if(standalone&&!Minimized&&targetCanvas!=null)targetCanvas.enabled=true;Refresh();Changed?.Invoke(this,WindowChange.Minimized);}
        public void Close(){if(!CanClose)return;Release();Closed=true;if(anchor?.Driver!=null)anchor.Driver.requested=false;Refresh();customClose?.Invoke();Changed?.Invoke(this,WindowChange.Closed);}
        // A real source transition clears session-owned window state. Admission
        // and visual lifetime remain with the existing presenter/motion owners.
        public void ResetForSource(){Release();Closed=false;Minimized=false;sourceVisible=sourceContentVisible=true;}
        public void Open(){anchor?.ResetFacing();Closed=false;Minimized=false;if(anchor?.Driver!=null)anchor.Driver.requested=sourceContentVisible;if(target!=null)target.gameObject.SetActive(true);if(standalone&&targetCanvas!=null)targetCanvas.enabled=true;Refresh();Changed?.Invoke(this,WindowChange.Opened);}
        // Producers set their render constraint here; this controller owns the
        // managed canvas lifetime through the final closing animation frame.
        public static void PresentCanvas(Canvas canvas,MotionSystem driver,bool renderAllowed=true){
            if(canvas==null)return;
            var window=canvas.GetComponent<PanelWindowController>();
            if(window!=null&&!window.Standalone){window.renderContentAllowed=renderAllowed;window.RefreshContentCanvas(driver);}
            else canvas.enabled=renderAllowed&&driver!=null&&driver.Visibility!=WorkspaceVisibility.Hidden;
        }
        void RefreshContentCanvas(MotionSystem driver){
            if(targetCanvas==null||standalone)return;
            targetCanvas.enabled=renderContentAllowed&&target.gameObject.activeInHierarchy&&(driver!=null?driver.Visibility!=WorkspaceVisibility.Hidden:!Closed&&!Minimized);
        }
        public static bool AllowsContent(Transform value)
        {
            foreach(var window in windows)if(window!=null&&window.target==value)return window.ContentInteractive;
            return true;
        }
        static readonly ControlHover.Pointer[] singleHover = new ControlHover.Pointer[1];
        static PanelWindowController[] nearestWindows = new PanelWindowController[3];
        static float[] nearestDistances = new float[3];

        public static void UpdateHover(Ray ray, float front)
        {
            singleHover[0] = new ControlHover.Pointer(ray, false, front);
            UpdateHover(singleHover);
        }

        public static void UpdateHover(IReadOnlyList<ControlHover.Pointer> pointers)
        {
            if (pointers.Count > nearestWindows.Length)
            {
                Array.Resize(ref nearestWindows, pointers.Count);
                Array.Resize(ref nearestDistances, pointers.Count);
            }
            for (int index = 0; index < pointers.Count; index++)
                TryHit(pointers[index].Ray, out nearestWindows[index], out nearestDistances[index]);

            foreach (var window in windows)
            {
                if (window == null || window.widgets == null) continue;
                Array.Clear(window.hoverStrengths, 0, window.hoverStrengths.Length);
                for (int index = 0; index < pointers.Count; index++)
                {
                    var pointer = pointers[index];
                    var ray = pointer.Ray;
                    var front = pointer.Nearest;
                    if (window.Available && !window.Closed &&
                        new Plane(window.target.forward, window.target.position).Raycast(ray, out var hoverDistance) &&
                        hoverDistance >= 0 && hoverDistance <= 5 && hoverDistance <= front + .0001f)
                    {
                        var point = (Vector2)window.target.InverseTransformPoint(ray.GetPoint(hoverDistance));
                        var size = window.chrome.PanelSize;
                        float padding = .015f / Mathf.Max(.000001f, window.target.lossyScale.x);
                        var area = new Rect(-size.x / 2, -size.y / 2, size.x, size.y);
                        void Include(Rect bounds) => area = Rect.MinMaxRect(
                            Mathf.Min(area.xMin, bounds.xMin), Mathf.Min(area.yMin, bounds.yMin),
                            Mathf.Max(area.xMax, bounds.xMax), Mathf.Max(area.yMax, bounds.yMax));
                        Include(window.MoveRect);
                        Include(window.LeftResizeRect);
                        Include(window.RightResizeRect);
                        Include(window.CloseRect);
                        Include(window.PinRect);
                        Include(window.BackRect);
                        Include(window.PrimaryRect);
                        area = RerunPanelChrome.Inset(area, -padding);
                        if (area.Contains(point)) window.hoverUntil = PresentationTime.Now + 1;
                    }

                    if (window == nearestWindows[index] &&
                        nearestDistances[index] <= front + .0001f &&
                        window.Hit(ray, out var handle, out _))
                        window.hoverStrengths[(int)handle] = Mathf.Max(window.hoverStrengths[(int)handle], pointer.Strength);
                }

                float Hovered(Handle handle) => window.hoverStrengths[(int)handle];
                ControlHover.Apply(window.drag, window.theme, window.theme.textSubdued, Hovered(Handle.Move));
                ControlHover.Apply(window.left, window.theme, window.theme.textSubdued, Hovered(Handle.ResizeLeft));
                ControlHover.Apply(window.right, window.theme, window.theme.textSubdued, Hovered(Handle.ResizeRight));
                ControlHover.Apply(window.back, window.theme, window.theme.title, Hovered(Handle.Back));
                ControlHover.Apply(window.pin, window.theme, window.theme.title, Hovered(Handle.Pin));
                ControlHover.Apply(window.close, window.theme, window.theme.title, Hovered(Handle.Close));
                ControlHover.Apply(window.minimize, window.theme, window.theme.title, Hovered(Handle.Minimize));
                ControlHover.Apply(window.primary, window.theme, window.theme.title, Hovered(Handle.Primary));
            }
        }
        public static bool TryHit(Ray ray,out PanelWindowController window,out float distance)
        {
            window=null;distance=float.PositiveInfinity;
            foreach(var value in windows)if(value!=null&&value.Hit(ray,out _,out var hit)&&hit<distance){window=value;distance=hit;}
            return window!=null;
        }
        public static bool TryNear(Vector3 point,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;bool found=false;
            foreach(var window in windows)
            {
                if(window==null||window.widgets==null)continue;var normal=window.widgets.transform.forward;
                float gap=Mathf.Abs(Vector3.Dot(point-window.widgets.transform.position,normal));
                if(gap>.06f||gap>=distance)continue;
                var probe=new Ray(point-normal*.1f,normal);if(window.Hit(probe,out _,out _)){ray=probe;distance=gap;found=true;}
            }
            return found;
        }
    }
}
