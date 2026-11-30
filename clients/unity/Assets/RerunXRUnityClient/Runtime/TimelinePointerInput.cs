using System.Linq;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace RerunXR.Presentation
{
    [DefaultExecutionOrder(-100)]
    public sealed class TimelinePointerInput : MonoBehaviour
    {
        public WorkspacePresenter presenter;
        readonly List<XRHandSubsystem> hands = new List<XRHandSubsystem>();
        readonly TapGesture tap=new TapGesture();
        float nextEntityScroll;
        bool previousHeld,pinPressed;
        bool spherePressed,sphereDragging;double spherePressedAt;float sphereDistance;Vector3 sphereGrabOffset;long sphereTargetRevision;
        void CancelSphereCapture(){if(sphereDragging)presenter?.AssistantNarrator?.EndSpherePlacement();spherePressed=sphereDragging=false;presenter?.AssistantNarrator?.SetSphereHover(false);}
        bool RouteSphere(Ray ray,bool held,double now)
        {
            var narrator=presenter.AssistantNarrator;if(narrator==null)return false;
            bool hit=narrator.Raycast(ray,out var distance)&&distance<=NearestUiDistance(ray)+.0001f;
            narrator.SetSphereHover(hit);
            if(spherePressed){
                if(!narrator.SphereInteractionAllowed||!narrator.SphereActivationAdmitted||sphereTargetRevision!=narrator.PlacementRevision){CancelSphereCapture();requireInputRelease=held;return held;}
                if(held){
                    if(!sphereDragging&&now-spherePressedAt>=3){sphereDragging=true;narrator.BeginSpherePlacement();sphereGrabOffset=narrator.SpherePosition-ray.GetPoint(sphereDistance);}
                    if(sphereDragging)narrator.MoveSpherePlacement(ray.GetPoint(sphereDistance)+sphereGrabOffset);
                }else{bool activate=!sphereDragging&&hit;CancelSphereCapture();if(activate)narrator.ActivateSphere();}
                return true;
            }
            if(!hit||previousHeld)return false;
            if(held&&!narrator.SphereActivationAdmitted){RequireInputRelease();return true;}
            if(held){ReleaseAll();spherePressed=true;spherePressedAt=now;sphereDistance=distance;sphereTargetRevision=narrator.PlacementRevision;narrator.SetSphereHover(true);}
            return true;
        }
        bool HasWorkspaceHandCapture=>presenter.Manipulator!=null&&(presenter.Manipulator.HandCaptured(true)||presenter.Manipulator.HandCaptured(false));
        bool HasRoutedCapture=>pinPressed||spherePressed||PanelDragActive||(presenter.Manipulator?.PointerWorkspaceCaptured??false)||
            (presenter.Onboarding?.PreviewCaptured??false)||(presenter.GetComponent<WorkspaceOverview>()?.Captured??false)||
            (presenter.ConnectionWizard?.Captured??false)||(presenter.NavigationMenu?.Captured??false)||
            (presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false)||
            (presenter.Teleop?.Captured??false)||(presenter.SelectionPanel?.Captured??false)||(presenter.LinkPanel?.Captured??false)||
            (presenter.WorkspacePanels?.Captured??false)||(presenter.images?.Captured??false)||(presenter.depthPanels?.Captured??false)||
            (presenter.videos?.Captured??false)||(presenter.RecordedCanvases?.Captured??false)||
            presenter.PlotPanels.Any(p=>p.Captured)||presenter.TextPanels.Any(p=>p.Captured)||presenter.AudioPanels.Any(p=>p.Captured)||
            presenter.TensorPanels.Any(p=>p.Captured)||presenter.GraphPanels.Any(p=>p.Captured)||presenter.TablePanels.Any(p=>p.Captured)||
            presenter.GeoPanels.Any(p=>p.Captured)||presenter.StatePanels.Any(p=>p.Captured)||presenter.BarPanels.Any(p=>p.Captured);
        public bool WorkspaceHandInputBlocked(Ray ray,bool handInput=false){
            if(requireInputRelease||pinPressed||spherePressed||HasRoutedCapture)return true;
            if(handInput&&TryPinInputRay(ray.origin,out _))return true;
            float nearest=NearestUiDistance(ray);
            if(float.IsPositiveInfinity(nearest))return false;
            var manipulator=presenter.Manipulator;return manipulator==null||!manipulator.WorkspaceRaycast(ray,out var workspaceDistance)||nearest<=workspaceDistance+.0001f;
        }
        bool TryPinInputRay(Vector3 tip,out Ray ray){
            ray=default;float nearest=.06f;
            foreach(var button in FeatureAnnotation.VisiblePinButtons){
                float distance=Mathf.Abs(Vector3.Dot(button.position-tip,button.forward));
                if(distance<nearest&&button.rect.Contains((Vector2)button.InverseTransformPoint(tip))){nearest=distance;ray=new Ray(tip-button.forward*.1f,button.forward);}
            }
            if(nearest<.06f)return true;
            return EyeRay(out ray)&&FeatureAnnotation.TryPinHit(ray,out _,out var distanceToPin)&&distanceToPin<=NearestUiDistance(ray)+.0001f;
        }
        bool touchArmed,touchRetreat;Vector3 touchPoint,touchNormal,touchLocalPoint,touchLocalNormal;Transform touchFrame,aimFrame;Vector3 aimLocalOrigin,aimLocalDirection;
        Matrix4x4 touchPressLocalToWorld;
        Ray stableRay,capturedAim;
        Vector3 capturedHandOrigin,currentHandPosition,capturedHandLocal;
        bool haveStableRay;
        bool eyePermissionRequested,eyePermissionPending,loggedEyeReady;double eyeStarted;int eyeFrame=-1;bool eyeValid;Ray eyeCached;
        public bool GazeAvailable=>eyeValid;
        public bool EyeTrackingInitializing=>Time.realtimeSinceStartupAsDouble-eyeStarted<2||eyePermissionPending;
        string inputStatus="Checking tracking";
        public string InputStatus {get=>UiLocalization.Text(inputStatus);private set=>inputStatus=UiLocalization.Original(value);}
        bool activeLeft,stableWasLeft;
        public bool ActivePointerIsLeft => activeLeft;
        struct TrackedPointer
        {
            public bool Tracked, Controller, Held, Hit, HasTip, RayValid;
            public Ray Ray;
            public Vector3 Position, Tip, PalmForward, PalmDorsal;
            public bool PalmValid;
            public float Distance, LaserStart;
        }

        readonly TrackedPointer[] trackedPointers = new TrackedPointer[2];
        readonly HandRayFilter[] handRayFilters = { new HandRayFilter(), new HandRayFilter() };
        readonly List<XRInputSubsystem> rayOrigins = new List<XRInputSubsystem>();
        readonly List<XRInputSubsystem> rayOriginCandidates = new List<XRInputSubsystem>();
        void ResetHandRays() { foreach (var filter in handRayFilters) filter.Reset(); }
        void OnRayOriginUpdated(XRInputSubsystem _) { ResetHandRays();CancelCapturedInput();RequireInputRelease(); }
        void RefreshRayOrigins()
        {
            SubsystemManager.GetSubsystems(rayOriginCandidates);
            for (int i = rayOrigins.Count - 1; i >= 0; i--)
                if (!rayOriginCandidates.Contains(rayOrigins[i])) { rayOrigins[i].trackingOriginUpdated -= OnRayOriginUpdated; rayOrigins.RemoveAt(i); ResetHandRays(); }
            foreach (var origin in rayOriginCandidates)
                if (!rayOrigins.Contains(origin)) { rayOrigins.Add(origin); origin.trackingOriginUpdated += OnRayOriginUpdated; ResetHandRays(); }
        }
        Ray WorldHandRay(Ray local)
        {
            var origin = presenter.view.transform.parent;
            return origin == null ? local : new Ray(origin.TransformPoint(local.origin), origin.TransformDirection(local.direction));
        }

        readonly bool[] wasPressed = new bool[2];
        readonly bool[] releaseFence = new bool[2];
        readonly bool[] pokeFence = new bool[2];
        readonly HandLaserExtensionState[] handLaserExtensions = { new HandLaserExtensionState(), new HandLaserExtensionState() };
        readonly InteractionLaserState[] laserStates = { new InteractionLaserState(), new InteractionLaserState() };
        readonly HandLaserRollState[] handLaserRolls = { new HandLaserRollState(), new HandLaserRollState() };
        readonly bool[] laserCaptureReady = new bool[2];
        readonly bool[] laserCaptureHadFrame = new bool[2];
        readonly Transform[] laserCaptureFrames = new Transform[2];
        readonly Vector3[] laserCapturePoints = new Vector3[2];
        readonly Vector3[] laserCaptureNormals = new Vector3[2];
        readonly Vector3[] pokeFencePoint = new Vector3[2];
        readonly LineRenderer[] pointerLines = new LineRenderer[2];
        readonly GameObject[] pointerCursors = new GameObject[3];
        readonly List<ControlHover.Pointer> hoverPointers = new List<ControlHover.Pointer>(3);
        int pointerOwner = -1;
        bool ownerEye;
        public bool EyePointerCaptured => pointerOwner >= 0 && ownerEye && previousHeld;
        public bool EyeGestureActive => EyePointerCaptured || (presenter?.Manipulator?.EyeGestureCaptured ?? false);
        bool aggregateHover;
        bool eyeHoverValid;
        Ray eyeHoverRay;
        float eyeHoverDistance;

        public static bool TryResolveInteractionTarget(InteractionMode mode, bool sourceHit, Ray sourceRay,
            bool eyeHit, Ray eyeRay, out Ray target)
        {
            if (mode != InteractionMode.EyePinchOnly && sourceHit)
            {
                target = sourceRay;
                return true;
            }
            if (mode != InteractionMode.HandControllerOnly && eyeHit)
            {
                target = eyeRay;
                return true;
            }
            target = default;
            return false;
        }

        LineRenderer aimLine;
        GameObject aimCursor;
        void ShowAim(Ray ray,bool gaze,bool held,bool controllerLine=false)
        {
            if (!controllerLine)
            {
                if (aimCursor != null) aimCursor.SetActive(false);
                if (aimLine != null) aimLine.enabled = false;
                return;
            }
            if (aggregateHover) return;
            if(aimLine==null){var go=new GameObject("Interaction ray");go.transform.SetParent(transform,false);aimLine=go.AddComponent<LineRenderer>();aimLine.material=new Material(Shader.Find("Universal Render Pipeline/Unlit"));aimLine.positionCount=2;aimLine.startWidth=.0005f;aimLine.endWidth=.0002f;aimCursor=GameObject.CreatePrimitive(PrimitiveType.Sphere);if(Application.isPlaying)Destroy(aimCursor.GetComponent<Collider>());else DestroyImmediate(aimCursor.GetComponent<Collider>());aimCursor.name="Interaction cursor";aimCursor.transform.SetParent(transform,false);aimCursor.transform.localScale=Vector3.one*.008f;aimCursor.GetComponent<Renderer>().material=aimLine.material;}
            float distance=NearestUiDistance(ray);bool hit=!float.IsPositiveInfinity(distance);distance=hit?distance:2;
            var color=held?Color.white:hit?new Color(.3f,.85f,1):new Color(.6f,.7f,.8f);
            aimLine.material.color=color;aimLine.enabled=controllerLine;aimLine.SetPosition(0,ray.origin);aimLine.SetPosition(1,ray.GetPoint(distance));aimCursor.SetActive(controllerLine&&hit);aimCursor.transform.position=ray.GetPoint(distance);
        }
        InputAction gazeTracked,gazePosition,gazeRotation,gazeTrackingState,leftPinch,rightPinch;
        readonly Vector3[] previousTips=new Vector3[2];readonly bool[] havePreviousTip=new bool[2];
        readonly Vector3[] priorTips=new Vector3[2];
        readonly bool[] hadPriorTips=new bool[2];
        int touchArmedSide = -1;
        void InitializeGaze()
        {
            if(gazeTracked!=null)return;
            InputAction Make(string leaf){var action=new InputAction("Eyes "+leaf,InputActionType.Value);action.AddBinding("<EyeGaze>/pose/"+leaf);action.AddBinding("<XRInputV1::EyeTrackingOpenXR>/pose/"+leaf);action.Enable();return action;}
            gazeTracked=Make("isTracked");gazePosition=Make("position");gazeRotation=Make("rotation");gazeTrackingState=Make("trackingState");
            InputAction Pinch(string hand){var action=new InputAction(hand+" pinch",InputActionType.Button);action.AddBinding("<PicoAimHand>{"+hand+"}/indexPressed");action.AddBinding("<MetaAimHand>{"+hand+"}/indexPressed");action.Enable();return action;}
            leftPinch=Pinch("LeftHand");rightPinch=Pinch("RightHand");
        }
        void OnDestroy(){foreach(var origin in rayOrigins)origin.trackingOriginUpdated-=OnRayOriginUpdated;foreach(var cursor in pointerCursors){if(cursor==null)continue;var renderer=cursor.GetComponent<Renderer>();var owned=renderer!=null?renderer.sharedMaterial:null;if(owned!=null){if(Application.isPlaying)Destroy(owned);else DestroyImmediate(owned);}}InteractionModeSettings.ModeChanged-=OnInteractionModeChanged;gazeTracked?.Dispose();gazePosition?.Dispose();gazeRotation?.Dispose();gazeTrackingState?.Dispose();leftPinch?.Dispose();rightPinch?.Dispose();}
        public bool IsPinching(XRHand hand,bool held)
        {
            if(!hand.isTracked)return false;
            var action=hand.handedness==Handedness.Left?leftPinch:rightPinch;
            if(action!=null&&action.IsPressed())return true;
            return hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var i)&&hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var t)&&Vector3.Distance(i.position,t.position)<(held?.04f:.028f);
        }
        readonly OneEuroVector3 gazeFilter=new OneEuroVector3();
        Vector3 gazeCandidate;double gazeCandidateSince;bool gazeAccepted;
        public bool EyeRay(out Ray ray)
        {
#if UNITY_EDITOR
            if (simulatedInput) { ray = simulatedEye; return simulatedEyeValid; }
#endif
            if(eyeFrame==Time.frameCount){ray=eyeCached;return eyeValid;}
            eyeFrame=Time.frameCount;eyeValid=ReadEyeRay(out eyeCached);if(eyeValid&&!loggedEyeReady){loggedEyeReady=true;Debug.Log("XR_EYE_READY seconds="+(Time.realtimeSinceStartupAsDouble-eyeStarted).ToString("F3",System.Globalization.CultureInfo.InvariantCulture));}ray=eyeCached;return eyeValid;
        }
        void OnApplicationFocus(bool value){if(!value)InterruptInput();if(value){ButtonActivationGuard.RearmAll();eyeFrame=-1;eyePermissionRequested=false;gazeAccepted=false;gazeFilter.Reset();}}
        void OnApplicationPause(bool paused){if(paused)InterruptInput();else ButtonActivationGuard.RearmAll();}
        void InterruptInput(){ResetHandRays();FenceTrackedPointers();RequireInputRelease();Shader.SetGlobalFloat("_RerunGazeValid",0);if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);HidePointers();}
        bool ReadEyeRay(out Ray ray)
        {
            InitializeGaze();ray=default;if(presenter?.view==null)return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            const string permission="com.picovr.permission.EYE_TRACKING";
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission))
            {InputStatus=UiLocalization.Text("Touch controls · eye permission required");if(!eyePermissionRequested){eyePermissionRequested=true;eyePermissionPending=true;var callbacks=new UnityEngine.Android.PermissionCallbacks();callbacks.PermissionGranted+=_=>eyePermissionPending=false;callbacks.PermissionDenied+=_=>eyePermissionPending=false;callbacks.PermissionDeniedAndDontAskAgain+=_=>eyePermissionPending=false;UnityEngine.Android.Permission.RequestUserPermission(permission,callbacks);}return false;}
#endif
            var devices=new List<UnityEngine.XR.InputDevice>();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.EyeTracking,devices);
            for(int sample=0;sample<=devices.Count;sample++)
            {
                Vector3 position=default;Quaternion rotation=Quaternion.identity;bool tracked=false;
                if(sample==devices.Count){var flags=gazeTrackingState.ReadValue<int>();tracked=(flags&2)!=0||gazeTracked.ReadValue<float>()>.5f;if(tracked){position=gazePosition.ReadValue<Vector3>();rotation=gazeRotation.ReadValue<Quaternion>();if((flags&2)!=0&&(flags&1)==0){position=presenter.view.transform.parent!=null?presenter.view.transform.parent.InverseTransformPoint(presenter.view.transform.position):presenter.view.transform.position;}}}
                else {var device=devices[sample];tracked=device.TryGetFeatureValue(CommonUsages.isTracked,out var t)&&t&&device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("gazePosition"),out position)&&device.TryGetFeatureValue(new InputFeatureUsage<Quaternion>("gazeRotation"),out rotation);}
                if(!tracked&&sample<devices.Count){var device=devices[sample];if(device.TryGetFeatureValue(new InputFeatureUsage<uint>("CombinedEyePoseStatus"),out var status)&&(status&258u)!=0&&device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("CombinedEyeGazeVector"),out var vector)&&vector.sqrMagnitude>.01f){device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("CombinedEyeGazePoint"),out var point);var world=presenter.view.transform.TransformPoint(point);position=presenter.view.transform.parent!=null?presenter.view.transform.parent.InverseTransformPoint(world):world;var q=presenter.view.transform.rotation*Quaternion.LookRotation(vector,Vector3.up);rotation=presenter.view.transform.parent!=null?Quaternion.Inverse(presenter.view.transform.parent.rotation)*q:q;tracked=true;}}

                if(tracked)
                {
                    var direction=presenter.view.transform.parent!=null?presenter.view.transform.parent.TransformDirection(rotation*Vector3.forward):rotation*Vector3.forward;
                    if(float.IsNaN(position.sqrMagnitude)||float.IsInfinity(position.sqrMagnitude)||Quaternion.Dot(rotation,rotation)<.8f||Quaternion.Dot(rotation,rotation)>1.2f||float.IsNaN(direction.sqrMagnitude)||float.IsInfinity(direction.sqrMagnitude)||Vector3.Distance(ToWorld(position),presenter.view.transform.position)>.25f||direction.sqrMagnitude<.9f||Vector3.Angle(direction,presenter.view.transform.forward)>75){continue;}
                    var now=Time.realtimeSinceStartupAsDouble;
                    if(!gazeAccepted){gazeCandidate=direction;gazeCandidateSince=now;gazeAccepted=true;InputStatus=UiLocalization.Text("Stabilizing eyes");continue;}
                    gazeCandidate=direction;if(now-gazeCandidateSince<.08)continue;
                    direction=gazeFilter.Filter(direction,now,2,.15f,1).normalized;
                    InputStatus="Eyes + pinch";ray=new Ray(ToWorld(position),direction);return true;
                }
            }
            InputStatus=UiLocalization.Text("Touch controls · eyes unavailable");return false;
        }
        // Recording content owns a world capture frame, never a UI panel found
        // behind it. Eye gestures translate this frozen ray with the active hand.
        public void BindWorkspaceCaptureRay(Ray ray){aimFrame=null;capturedAim=ray;capturedHandOrigin=currentHandPosition;}
        void SubmitHand(TimelinePanel panel,Ray ray,bool held,int source,bool allowGaze=true)
        {
            var handOrigin=currentHandPosition;
            var eye=default(Ray);bool gaze=allowGaze&&EyeRay(out eye);if(gaze)ray=eye;
            if(!previousHeld&&held){capturedHandOrigin=handOrigin;capturedAim=aggregateHover?ray:haveStableRay&&allowGaze&&(gaze||stableWasLeft==activeLeft)?stableRay:ray;aimFrame=ContactFrame(capturedAim);if(aimFrame!=null){capturedHandLocal=aimFrame.InverseTransformPoint(handOrigin);aimLocalOrigin=aimFrame.InverseTransformPoint(capturedAim.origin);aimLocalDirection=aimFrame.InverseTransformDirection(capturedAim.direction);}}
            bool liveHandRay = source == 3 && pointerOwner >= 0 && !ownerEye;
            if((held||previousHeld) && !liveHandRay)
            {
                bool railCapture=(presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false);
                ray=PanelDragActive||railCapture?capturedAim:aimFrame!=null?new Ray(aimFrame.TransformPoint(aimLocalOrigin),aimFrame.TransformDirection(aimLocalDirection)):capturedAim;
                if(spherePressed||(presenter.Onboarding?.PreviewCaptured??false)||presenter.TensorPanels.Any(p=>p.Captured)||PanelDragActive||((presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false))||(presenter.Manipulator?.PointerWorkspaceCaptured??false))ray.origin+=!PanelDragActive&&aimFrame!=null?handOrigin-aimFrame.TransformPoint(capturedHandLocal):handOrigin-capturedHandOrigin;
            }
            else {stableRay=ray;haveStableRay=true;stableWasLeft=activeLeft;}
            if(Application.isPlaying)ShowAim(ray,gaze,held,source==1);Submit(panel,ray,held,source);
        }
        void SubmitDirectTouch(TimelinePanel panel,Vector3 tip,Ray nearRay,Vector3 priorTip,bool hadPriorTip)
        {
            var hit=NearestUiDistance(nearRay);var point=nearRay.GetPoint(float.IsPositiveInfinity(hit)?.1f:hit);float front=Vector3.Dot(point-tip,nearRay.direction);
            if(!touchRetreat&&(front>.006f||hadPriorTip&&Vector3.Dot(point-priorTip,nearRay.direction)>.006f)){touchArmed=true;touchPoint=point;touchNormal=nearRay.direction;}
            bool press=touchArmed&&!touchRetreat&&front<=.003f&&front>=-.012f;
            if(press){touchPoint=point;touchNormal=nearRay.direction;touchArmed=false;touchFrame=ContactFrame(nearRay);if(touchFrame!=null){touchPressLocalToWorld=touchFrame.localToWorldMatrix;touchLocalPoint=touchFrame.InverseTransformPoint(point);touchLocalNormal=touchFrame.InverseTransformDirection(touchNormal);}}
            if(Application.isPlaying)ShowAim(nearRay,true,press);Submit(panel,nearRay,press,2);
        }
        void ContinueDirectTouch(TimelinePanel panel,Vector3 tip){if(touchFrame!=null){touchPoint=touchFrame.TransformPoint(touchLocalPoint);touchNormal=touchFrame.TransformDirection(touchLocalNormal).normalized;}var d=Vector3.Dot(touchPoint-tip,touchNormal);var lateral=Vector3.ProjectOnPlane(tip-touchPoint,touchNormal).magnitude;bool dragging=presenter.TensorPanels.Any(p=>p.Captured)||(presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false);if(dragging){touchPoint+=Vector3.ProjectOnPlane(tip-touchPoint,touchNormal);if(touchFrame!=null)touchLocalPoint=touchFrame.InverseTransformPoint(touchPoint);}bool hold=d<.018f&&d>-.025f&&(dragging||lateral<.008f);var ray=new Ray(touchPoint-touchNormal*.1f,touchNormal);ShowAim(ray,true,hold);var wrist=GetComponent<WristTimeline>()?.Panel;if(wrist?.Captured==true&&touchFrame==wrist.transform){ray=new Ray(touchPressLocalToWorld.MultiplyPoint3x4(touchFrame.InverseTransformPoint(ray.origin)),touchPressLocalToWorld.MultiplyVector(touchFrame.InverseTransformDirection(ray.direction)).normalized);}Submit(panel,ray,hold,2);if(!hold){touchRetreat=true;touchArmed=false;}}
        Transform ContactFrame(Ray ray)
        {
            if(presenter.AssistantNarrator?.Raycast(ray,out var sphereDistance)==true&&sphereDistance<=NearestUiDistance(ray)+.0001f)return null;
            if(FeatureAnnotation.TryPinHit(ray,out var label,out var labelDistance)&&labelDistance<=NearestUiDistance(ray)+.0001f)return label.LabelRect;
            var tourFrame=presenter.Onboarding?.ContactFrame(ray);if(tourFrame!=null)return tourFrame;
            var nav=presenter.NavigationMenu?.ContactFrame(ray);if(nav!=null)return nav;
            var wrist=GetComponent<WristTimeline>()?.Panel;if(wrist!=null&&wrist.RaycastDistance(ray,out _))return wrist.transform;
            if(presenter.ConnectionWizard!=null&&presenter.ConnectionWizard.RaycastDistance(ray,out _))return presenter.ConnectionWizard.transform;
            float nearest=float.PositiveInfinity;Transform result=null;
            foreach(var window in PanelWindowController.Windows){if(window==null||window.Closed||window.Target==null)continue;var target=window.Target;if(new Plane(target.forward,target.position).Raycast(ray,out var d)&&d>=0&&d<nearest){var rect=target.GetComponent<RectTransform>();if(rect!=null&&rect.rect.Contains((Vector2)target.InverseTransformPoint(ray.GetPoint(d)))){nearest=d;result=target;}}}return result;
        }
        public bool TryDirectSurface(Vector3 tip,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;Ray best=default;float nearest=float.PositiveInfinity;
            void Consider(Transform target,Rect bounds,Canvas canvas)
            {
                if(target==null||canvas==null||!canvas.enabled||!target.gameObject.activeInHierarchy)return;
                var group=target.GetComponentInParent<CanvasGroup>();if(group!=null&&group.alpha<.05f)return;
                float front=Vector3.Dot(target.position-tip,target.forward);
                if(front<-.025f||front>.06f||Mathf.Abs(front)>=nearest||!bounds.Contains((Vector2)target.InverseTransformPoint(tip)))return;
                nearest=Mathf.Abs(front);best=new Ray(tip-target.forward*.1f,target.forward);
            }
            foreach(var window in PanelWindowController.Windows)
            {
                if(window==null||window.Closed||window.Minimized||window.Target==null)continue;
                var target=window.Target;var rect=target.GetComponent<RectTransform>();if(rect!=null)Consider(target,rect.rect,target.GetComponent<Canvas>());
            }
            foreach(var button in FeatureAnnotation.VisiblePinButtons)Consider(button,button.rect,button.GetComponentInParent<Canvas>());
            if(presenter.NavigationMenu?.TryNearSurface(tip,out var navRay,out var navDistance)==true && navDistance<nearest)
            {
                nearest=navDistance;best=navRay;
            }
            var wrist=GetComponent<WristTimeline>()?.Panel;if(wrist!=null)Consider(wrist.transform,wrist.EffectiveRect,wrist.GetComponent<Canvas>());
            ray=best;distance=nearest;return !float.IsPositiveInfinity(nearest);
        }
        int previousSource;
        PanelGrabAnchor pointerGrab;
        PanelWindowController windowGrab;
        public bool PanelDragActive=>(pointerGrab!=null&&pointerGrab.Grabbed)||(windowGrab?.Captured??false);
        void EndPointerGrab(){if(pointerGrab!=null)pointerGrab.EndGrab();pointerGrab=null;}
        void Awake(){eyeStarted=Time.realtimeSinceStartupAsDouble;InitializeGaze();InteractionModeSettings.ModeChanged+=OnInteractionModeChanged;}
        void Start(){InitializeGaze();if(GetComponent<WorkspaceOverview>()==null)gameObject.AddComponent<WorkspaceOverview>();if(GetComponent<EyeTrackingNotice>()==null)gameObject.AddComponent<EyeTrackingNotice>();if(GetComponent<WristTimeline>()==null)gameObject.AddComponent<WristTimeline>();if(GetComponent<TrackedHandPresentation>()==null)gameObject.AddComponent<TrackedHandPresentation>();}
        void OnInteractionModeChanged(InteractionMode mode)
        {
            ResetHandRays();
            FenceTrackedPointers();
            RequireInputRelease();
            HidePointers();
        }

        void FenceTrackedPointers()
        {
            for (int side = 0; side < 2; side++)
                releaseFence[side] = true;
            pointerOwner = -1;
        }

        void HidePointers(bool reset = true)
        {
            if (reset)
            {
                foreach (var state in laserStates) state.Reset();
                foreach (var state in handLaserExtensions) state.Reset();
                foreach (var state in handLaserRolls) state.Reset();
                for(int side=0;side<2;side++){laserCaptureReady[side]=false;laserCaptureFrames[side]=null;}
            }
            foreach (var line in pointerLines) if (line != null) line.enabled = false;
            foreach (var cursor in pointerCursors) if (cursor != null) cursor.SetActive(false);
            hoverPointers.Clear();
        }

        float PointerDistance(Ray ray)
        {
            float distance = NearestUiDistance(ray);
            if (presenter.Manipulator != null && presenter.Manipulator.WorkspaceRaycast(ray, out var workspace))
                distance = Mathf.Min(distance, workspace);
            return distance;
        }

        TrackedPointer SamplePointer(int side, XRHandSubsystem subsystem)
        {
            var result = new TrackedPointer();
#if UNITY_EDITOR
            if (simulatedInput)
            {
                var sample = simulatedPointers[side];
                result.Tracked = sample.Tracked;
                result.RayValid = sample.Tracked;
                result.Controller = sample.Controller;
                result.Held = sample.Held;
                result.Position = sample.Position;
                result.HasTip = sample.HasTip;
                result.Tip = sample.Tip;
                result.LaserStart = ControllerLaserStartOffset;
                if (sample.Controller) { handRayFilters[side].Reset(); result.Ray = sample.Ray; }
                else if (sample.Tracked)
                {
                    var right = sample.Right.sqrMagnitude > .5f ? sample.Right : Vector3.right;
                    var up = Vector3.Cross(sample.Ray.direction, right);
                    if (up.sqrMagnitude < .0001f) up = Vector3.up;
                    var sampleRotation = Quaternion.LookRotation(sample.Ray.direction, up);
                    result.PalmValid = true; result.PalmForward = sampleRotation * Vector3.forward; result.PalmDorsal = sampleRotation * Vector3.up;
                    // Simulated samples already use world coordinates; apply the exact
                    // same pose filter and fixed pitch as physical palm samples.
                    result.Ray = handRayFilters[side].Filter(sample.Ray.origin, sampleRotation, simulatedRayTime ?? Time.realtimeSinceStartupAsDouble, HandLaserPitchDegrees, sample.PalmReach > .02f ? sample.PalmReach : .09f);
                    result.LaserStart = handRayFilters[side].BeamStart;
                }
                else handRayFilters[side].Reset();
                if (result.Tracked)
                {
                    result.Distance = PointerDistance(result.Ray);
                    result.Hit = !float.IsPositiveInfinity(result.Distance);
                }
                return result;
            }
#endif
            var device = InputDevices.GetDeviceAtXRNode(side == 0 ? XRNode.LeftHand : XRNode.RightHand);
            if ((device.characteristics & InputDeviceCharacteristics.Controller) != 0 &&
                (device.characteristics & InputDeviceCharacteristics.HandTracking) == 0 &&
                device.TryGetFeatureValue(CommonUsages.isTracked, out var tracked) && tracked &&
                device.TryGetFeatureValue(CommonUsages.devicePosition, out var position) &&
                device.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation))
            {
                handRayFilters[side].Reset();
                ReadAimPose(device, ref position, ref rotation);
                device.TryGetFeatureValue(CommonUsages.triggerButton, out result.Held);
                result.Tracked = result.Controller = result.RayValid = true;
                result.LaserStart = ControllerLaserStartOffset;
                result.Position = ToWorld(position);
                result.Ray = new Ray(result.Position, presenter.view.transform.parent != null
                    ? presenter.view.transform.parent.TransformDirection(rotation * Vector3.forward)
                    : rotation * Vector3.forward);
            }
            else if (subsystem != null)
            {
                var hand = side == 0 ? subsystem.leftHand : subsystem.rightHand;
                if (hand.isTracked && hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist))
                {
                    result.Tracked = true;
                    result.Held = IsPinching(hand, wasPressed[side]);
                    result.Position = ToWorld(wrist.position);
                    if (hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index))
                    {
                        result.HasTip = true;
                        result.Tip = ToWorld(index.position);
                    }
                    // MCP positions describe the rigid palm, unlike tips, thumb or
                    // an SDK aim pose that can relocate when the pinch changes.
                    if (hand.GetJoint(XRHandJointID.IndexProximal).TryGetPose(out var indexMcp) &&
                        hand.GetJoint(XRHandJointID.LittleProximal).TryGetPose(out var littleMcp) &&
                        HandRayFilter.TryPalmFrame(wrist.position, indexMcp.position, littleMcp.position, side == 0, out var palmRotation))
                    {
                        var palmForward = palmRotation * Vector3.forward;
                        var trackingOrigin = presenter.view.transform.parent;
                        result.PalmValid = true;
                        result.PalmForward = trackingOrigin != null ? trackingOrigin.TransformDirection(palmForward) : palmForward;
                        var dorsal = palmRotation * Vector3.up;
                        result.PalmDorsal = trackingOrigin != null ? trackingOrigin.TransformDirection(dorsal) : dorsal;
                        var palmReach = Mathf.Max(Vector3.Dot(indexMcp.position - wrist.position, palmForward), Vector3.Dot(littleMcp.position - wrist.position, palmForward));
                        var local = handRayFilters[side].Filter(wrist.position, palmRotation, Time.realtimeSinceStartupAsDouble, HandLaserPitchDegrees, palmReach);
                        result.Ray = WorldHandRay(local);
                        result.RayValid = true;
                        result.LaserStart = handRayFilters[side].BeamStart;
                    }
                    else handRayFilters[side].Reset();
                }
            }
            if (!result.RayValid) handRayFilters[side].Reset();
            if (result.Tracked && result.RayValid)
            {
                result.Distance = PointerDistance(result.Ray);
                result.Hit = !float.IsPositiveInfinity(result.Distance);
            }
            return result;
        }

        public const float HandLaserPitchDegrees = 35;
        public static Ray PitchHandRay(Ray ray, Vector3 handRight) => new Ray(ray.origin, Quaternion.AngleAxis(HandLaserPitchDegrees, handRight.normalized) * ray.direction);

        public const float ControllerLaserStartOffset = .05f;

        void DrawPointer(int index, Ray ray, float distance, bool laser, float startOffset = 0, float reveal = 1, Vector3? captureEndpoint = null)
        {
            // Eye targeting remains semantic only; never allocate or show an eye dot.
            if (index == 0)
            {
                if (pointerCursors[0] != null) pointerCursors[0].SetActive(false);
                return;
            }
            if (pointerCursors[index] == null)
            {
                var cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                if (Application.isPlaying) Destroy(cursor.GetComponent<Collider>());
                else DestroyImmediate(cursor.GetComponent<Collider>());
                cursor.name = index == 0 ? "Eye hover cursor" : index == 1 ? "Left interaction cursor" : "Right interaction cursor";
                cursor.transform.SetParent(transform, false);
                cursor.layer = NarrativeBackdropFeature.PointerLayer;
                cursor.transform.localScale = Vector3.one * .008f;
                var material = new Material(Resources.Load<Shader>("InteractionPointer"));
                material.color = new Color(1, 1, 1, laser ? .35f : .65f);
                cursor.GetComponent<Renderer>().sharedMaterial = material;
                pointerCursors[index] = cursor;
                if (laser)
                {
                    var lineObject = new GameObject(index == 1 ? "Left interaction laser" : "Right interaction laser");
                    lineObject.transform.SetParent(transform, false);
                    lineObject.layer = NarrativeBackdropFeature.PointerLayer;
                    var line = lineObject.AddComponent<LineRenderer>();
                    line.sharedMaterial = material;
                    line.positionCount = 2;
                    line.widthMultiplier = .004f;
                    line.widthCurve = new AnimationCurve(
                        new Keyframe(0, 0), new Keyframe(.15f, 1), new Keyframe(1, 1));
                    pointerLines[index - 1] = line;
                }
            }
            var visible = !float.IsPositiveInfinity(distance);
            pointerCursors[index].SetActive(visible);
            if (!visible) return;
            pointerCursors[index].transform.position = ray.GetPoint(distance);
            if (laser)
            {
                var line = pointerLines[index - 1];
                line.enabled = distance > .002f && reveal > .0001f;
                if (!line.enabled) return;
                // Preserve the authored origin minus 5cm; shorten only for a nearer target.
                var start = Mathf.Clamp(startOffset, 0, Mathf.Max(0, distance - .01f));
                var color = line.sharedMaterial.color; color.a = .35f * reveal; line.sharedMaterial.color = color;
                pointerCursors[index].GetComponent<Renderer>().sharedMaterial.color = color;
                line.SetPosition(0, ray.GetPoint(start));
                // Captured recording geometry follows its effective presented material
                // point after displacement falloff/capping and scale compensation.
                // Projecting that point back onto the raw ray loses its true anchor.
                line.SetPosition(1, captureEndpoint ?? ray.GetPoint(Mathf.Lerp(start, distance, reveal)));
                pointerCursors[index].transform.position = line.GetPosition(1);
            }
        }

        bool TryLaserCaptureDistance(int side,TrackedPointer pointer,bool captured,out float distance,out Vector3? captureEndpoint)
        {
            distance=0;captureEndpoint=null;
            if(!captured){laserCaptureReady[side]=false;laserCaptureFrames[side]=null;return false;}
            if(presenter.Manipulator?.TryPointerLaserAnchor(pointer.Ray,out var workspaceAnchor)==true)
            {
                distance=Vector3.Distance(workspaceAnchor,pointer.Ray.origin);
                if(!float.IsFinite(distance))return false;
                captureEndpoint=workspaceAnchor;return true;
            }
            // Pending or invalidated recording capture cannot borrow a UI frame.
            if(presenter.Manipulator?.PointerWorkspaceCaptured==true)return false;
            if(spherePressed && presenter.AssistantNarrator?.SphereInteractionAllowed==true)
            {
                distance=sphereDistance;return float.IsFinite(distance)&&distance>=0;
            }
            if(!laserCaptureReady[side])
            {
                // Seed only from a real current hit on a live captured owner.
                if(!pointer.Hit||!float.IsFinite(pointer.Distance))return false;
                var point=pointer.Ray.GetPoint(pointer.Distance);
                var frame=ContactFrame(LastRay);
                laserCaptureFrames[side]=frame;laserCaptureHadFrame[side]=frame!=null;
                laserCapturePoints[side]=frame!=null?frame.InverseTransformPoint(point):point;
                laserCaptureNormals[side]=frame!=null?frame.InverseTransformDirection(pointer.Ray.direction):pointer.Ray.direction;
                laserCaptureReady[side]=true;
            }
            var owner=laserCaptureFrames[side];
            if(laserCaptureHadFrame[side]&&(owner==null||!owner.gameObject.activeInHierarchy)){laserCaptureReady[side]=false;return false;}
            var anchor=owner!=null?owner.TransformPoint(laserCapturePoints[side]):laserCapturePoints[side];
            var normal=owner!=null?owner.TransformDirection(laserCaptureNormals[side]):laserCaptureNormals[side];
            return new Plane(normal,anchor).Raycast(pointer.Ray,out distance)&&float.IsFinite(distance)&&distance>=0;
        }

        void UpdateHoverPointers()
        {
            hoverPointers.Clear();
            if (pointerCursors[0] != null) pointerCursors[0].SetActive(false);
            bool startup = presenter.Onboarding != null && presenter.Onboarding.Step == TutorialStep.Boot;
            if(startup)HidePointers();
            var mode = InteractionModeSettings.Mode;
            bool handHovered = mode != InteractionMode.EyePinchOnly && trackedPointers.Any(pointer => pointer.Tracked && pointer.Hit);
            if (mode != InteractionMode.HandControllerOnly && eyeHoverValid)
            {
                hoverPointers.Add(new ControlHover.Pointer(eyeHoverRay, pointerOwner >= 0 && previousHeld && ownerEye, eyeHoverDistance, ControlHover.EyeStrength(handHovered)));
            }
            for (int side = 0; side < 2; side++)
            {
                var pointer = trackedPointers[side];
                bool tracked = mode != InteractionMode.EyePinchOnly && pointer.Tracked;
                // Project the wrist against yaw only: looking down at a resting hand
                // must not turn its vertical separation into intentional forward reach.
                var head = presenter.view.transform;
                var yawForward = Quaternion.Euler(0, head.eulerAngles.y, 0) * Vector3.forward;
                float forwardReach = Vector3.Dot(pointer.Position - head.position, yawForward);
                bool workspaceLaserCapture = pointer.Held && presenter.Manipulator?.HandCaptured(side==0)==true && presenter.Manipulator.TryPointerLaserAnchor(pointer.Ray,out _);
                bool handRayCaptured = workspaceLaserCapture || pointerOwner == side && pointer.Held && previousHeld && !ownerEye && previousSource != 2 && HasRoutedCapture;
                bool extended = handLaserExtensions[side].Advance(tracked && !pointer.Controller, forwardReach, head.position.y - pointer.Position.y, handRayCaptured);
                bool rollAllowed = handLaserRolls[side].Advance(tracked && !pointer.Controller && pointer.PalmValid,pointer.PalmForward,pointer.PalmDorsal,side==0);
                bool laserAllowed = !startup && tracked && pointer.RayValid && !EyeGestureActive && (pointer.Controller || extended && rollAllowed);
                if (tracked && pointer.Hit)
                    hoverPointers.Add(new ControlHover.Pointer(pointer.Ray, pointerOwner == side && pointer.Held && !ownerEye, pointer.Distance));
                var state = laserStates[side];
                bool captureTarget = TryLaserCaptureDistance(side,pointer,handRayCaptured,out var captureDistance,out var captureEndpoint);
                state.Advance(Time.realtimeSinceStartupAsDouble, laserAllowed, pointer.Hit || captureTarget, captureTarget ? captureDistance : pointer.Distance);
                if (state.Visibility > 0)
                    DrawPointer(side + 1, pointer.Ray, state.Distance, true, pointer.LaserStart, state.Visibility, captureEndpoint);
            }
            presenter.Manipulator?.mapBase?.UpdateHover(hoverPointers);
            ControlHover.UpdateAll(hoverPointers);
            PanelWindowController.UpdateHover(hoverPointers);
            presenter.ConnectionWizard?.UpdateHover(hoverPointers);
            presenter.NavigationMenu?.UpdateHover(hoverPointers);
            presenter.Onboarding?.UpdateHover(hoverPointers);
            presenter.WorkspacePanels?.UpdateHover(hoverPointers);
            presenter.SelectionPanel?.UpdateHover(hoverPointers);
            foreach (var textPanel in presenter.TextPanels)
                textPanel.UpdateHover(hoverPointers);
            var narrator = presenter.AssistantNarrator;
            if (narrator != null)
            {
                float sphereHovered = spherePressed ? (ownerEye ? ControlHover.EyeStrength(handHovered) : 1) : 0;
                foreach (var pointer in hoverPointers)
                    if (narrator.Raycast(pointer.Ray, out var distance) && distance <= pointer.Nearest + .0001f)
                        sphereHovered = Mathf.Max(sphereHovered, pointer.Strength);
                narrator.SetSphereHover(sphereHovered);
            }
        }

        void LateUpdate()
        {
#if UNITY_EDITOR
            if (aggregateHover && (isActiveAndEnabled || simulatedInput)) UpdateHoverPointers();
#else
            if (aggregateHover && isActiveAndEnabled) UpdateHoverPointers();
#endif
        }

        void Update()
        {
            if(!Application.isEditor&&!Application.isFocused){InterruptInput();return;}
            if(aimCursor!=null)aimCursor.SetActive(false);if(aimLine!=null)aimLine.enabled=false;

#if UNITY_ANDROID && DEVELOPMENT_BUILD
            if(UiReviewProbe.Active){if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);return;}
#endif
            var panel = presenter.Timeline;
            if (presenter.view == null) { InterruptInput(); return; }
            RefreshRayOrigins();
            HidePointers(false);
            aggregateHover = true;
            var mode = InteractionModeSettings.Mode;
            eyeHoverValid = mode != InteractionMode.HandControllerOnly && EyeRay(out eyeHoverRay);
            eyeHoverDistance = eyeHoverValid ? PointerDistance(eyeHoverRay) : float.PositiveInfinity;
            bool gazeReady = eyeHoverValid;
            var workspaceGaze = eyeHoverRay;
            Shader.SetGlobalFloat("_RerunGazeValid",gazeReady?1:0);Shader.SetGlobalVector("_RerunGazeOrigin",workspaceGaze.origin);Shader.SetGlobalVector("_RerunGazeDirection",workspaceGaze.direction);Shader.SetGlobalFloat("_RerunGazeRadius",presenter.theme.gazeSpotRadius);Shader.SetGlobalFloat("_RerunGazeGain",presenter.theme.gazeSpotBrightness);
            var manipulator=presenter.Manipulator;manipulator?.SetGazeTarget(workspaceGaze,gazeReady&&manipulator.WorkspaceRaycast(workspaceGaze,out var workspaceDistance)&&NearestUiDistance(workspaceGaze)>workspaceDistance);
            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(h => h.running);
            for (int side = 0; side < 2; side++)
            {
                trackedPointers[side] = SamplePointer(side, subsystem);
                priorTips[side] = previousTips[side];
                hadPriorTips[side] = havePreviousTip[side];
                havePreviousTip[side] = trackedPointers[side].HasTip;
                if (trackedPointers[side].HasTip) previousTips[side] = trackedPointers[side].Tip;
                if (trackedPointers[side].Tracked && !trackedPointers[side].Held)
                    releaseFence[side] = false;
                if (trackedPointers[side].HasTip && pokeFence[side] &&
                    Vector3.Distance(trackedPointers[side].Tip, pokeFencePoint[side]) > .03f)
                    pokeFence[side] = false;
            }
            if ((presenter.Onboarding?.AllowsWorkspace ?? true) && panel != null && panel.Interactive &&
                !spherePressed && !PanelDragActive && !(presenter.Manipulator?.PointerWorkspaceCaptured ?? false) &&
                mode != InteractionMode.EyePinchOnly && TwoRayGesture())
            {
                pointerOwner = -1;
                previousHeld = false;
                for (int side = 0; side < 2; side++) wasPressed[side] = trackedPointers[side].Held;
                return;
            }

            bool NearCandidate(int side)
            {
                var pointer = trackedPointers[side];
                if (mode == InteractionMode.EyePinchOnly || !pointer.HasTip || pointer.Controller || pokeFence[side]) return false;
                var point = pointer.Tip;
                var wizard = presenter.ConnectionWizard;
                if (wizard != null)
                {
                    var wizardRay = new Ray(point - wizard.transform.forward * .1f, wizard.transform.forward);
                    if (wizard.TryDistance(wizardRay, out var distance) && Mathf.Abs(distance - .1f) < .06f)
                        return true;
                }
                return TryDirectSurface(point, out _, out _) ||
                    NearestUiDistance(new Ray(point - presenter.view.transform.forward * .03f, presenter.view.transform.forward)) < .05f;
            }

            bool PokeCrossing(int side)
            {
                if (!NearCandidate(side) || !hadPriorTips[side]) return false;
                var point = trackedPointers[side].Tip;
                if (!TryDirectSurface(point, out var ray, out _))
                {
                    var wizard = presenter.ConnectionWizard;
                    if (wizard == null || !wizard.NearSurface(point)) return false;
                    ray = new Ray(point - wizard.transform.forward * .1f, wizard.transform.forward);
                }
                float distance = NearestUiDistance(ray);
                if (float.IsPositiveInfinity(distance)) return false;
                var surface = ray.GetPoint(distance);
                float current = Vector3.Dot(surface - point, ray.direction);
                float prior = Vector3.Dot(surface - priorTips[side], ray.direction);
                return current <= .003f && current >= -.012f && prior > .006f;
            }

            if (pointerOwner >= 0 && (!trackedPointers[pointerOwner].Tracked ||
                !ownerEye && previousSource != 2 && !trackedPointers[pointerOwner].RayValid))
            {
                releaseFence[pointerOwner] = true;
                InterruptInput();
                return;
            }
            if (pointerOwner >= 0 && ownerEye && !eyeHoverValid)
            {
                InterruptInput();
                return;
            }
            int selected = pointerOwner;
            if (selected < 0)
            {
                for (int side = 0; side < 2; side++)
                    if (trackedPointers[side].Tracked && trackedPointers[side].Held &&
                        !wasPressed[side] && !releaseFence[side]) { selected = side; break; }
                if (selected < 0)
                {
                    bool leftCrossing = PokeCrossing(0), rightCrossing = PokeCrossing(1);
                    bool leftNear = NearCandidate(0), rightNear = NearCandidate(1);
                    selected = leftCrossing ? 0 : rightCrossing ? 1 :
                        leftNear ? 0 : rightNear ? 1 :
                        trackedPointers[1].Tracked ? 1 : trackedPointers[0].Tracked ? 0 : -1;
                }
            }
            bool freshPress = selected >= 0 && trackedPointers[selected].Held && !wasPressed[selected];
            for (int side = 0; side < 2; side++) wasPressed[side] = trackedPointers[side].Held;
            if (selected < 0)
            {
                if (previousHeld || spherePressed || requireInputRelease) { InterruptInput(); return; }
                if (eyeHoverValid) Submit(panel, eyeHoverRay, false, 3);
                else if (Mouse.current != null) Submit(panel, presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()), Mouse.current.leftButton.isPressed, 4);
                else { ReleaseAll(); previousHeld = false; }
                return;
            }
            activeLeft = selected == 0;
            var selectedPointer = trackedPointers[selected];
            if (releaseFence[selected])
            {
                if (previousHeld || HasRoutedCapture) CancelCapturedInput();
                return;
            }
            if (selectedPointer.Held && pointerOwner < 0)
            {
                if (!freshPress) return;
                pointerOwner = selected;
                ownerEye = mode == InteractionMode.EyePinchOnly ||
                    (mode == InteractionMode.Both && !selectedPointer.Hit);
            }
            var hasTarget = TryResolveInteractionTarget(mode, selectedPointer.Hit, selectedPointer.Ray,
                eyeHoverValid && !float.IsPositiveInfinity(eyeHoverDistance), eyeHoverRay, out var selectedRay);
            // Once captured, a hand ray continues from its live aim even when it
            // crosses empty space or another eye-hovered surface. Eye captures
            // retain the existing captured-aim/hand-translation behavior.
            if(pointerOwner >= 0 && previousHeld && !ownerEye && !selectedPointer.Controller)
            { selectedRay = selectedPointer.Ray; hasTarget = true; }
            if (selectedPointer.Controller)
            {
                currentHandPosition = selectedPointer.Position;
                if (hasTarget || previousHeld)
                    SubmitHand(panel, hasTarget ? selectedRay : capturedAim, selectedPointer.Held, 1, false);
                if (!selectedPointer.Held) pointerOwner = -1;
                return;
            }
            if (selectedPointer.Tracked && selectedPointer.HasTip)
            {
                var tip = selectedPointer.Tip;
                currentHandPosition = selectedPointer.Position;
                int handIndex = selected;
                var priorTip = priorTips[handIndex];
                bool hadPriorTip = hadPriorTips[handIndex];
                if(HasWorkspaceHandCapture){
                    bool hitPin=TryPinInputRay(tip,out var pinRay);
                    if(pinPressed||requireInputRelease||!presenter.Manipulator.HandCaptured(activeLeft)&&hitPin){
                        SubmitHand(panel,hitPin?pinRay:LastRay,selectedPointer.Held,3,false);return;
                    }
                    ReleaseAll();previousHeld=false;return;
                }
                if(previousHeld&&previousSource==2){ContinueDirectTouch(panel,tip);if(!previousHeld)pointerOwner=-1;return;}
                if(touchRetreat&&Vector3.Distance(tip,touchPoint)>.03f)touchRetreat=false;
                if(PanelDragActive||previousHeld&&previousSource==3){SubmitHand(panel,hasTarget?selectedRay:capturedAim,selectedPointer.Held,previousSource,false);if(!selectedPointer.Held)pointerOwner=-1;return;}
                var wristPanel=GetComponent<WristTimeline>()?.Panel;
                var nearRay = default(Ray); var nearest = float.PositiveInfinity;
                if(PanelWindowController.TryNear(tip,out var windowNear,out var windowDistance)){nearRay=windowNear;nearest=windowDistance;}
                if(presenter.NavigationMenu!=null&&presenter.NavigationMenu.TryNearSurface(tip,out var menuNear,out var menuDistance)&&menuDistance<nearest){nearRay=menuNear;nearest=menuDistance;}
                if(presenter.ConnectionWizard?.NearSurface(tip)??false){var wizard=presenter.ConnectionWizard;nearRay=new Ray(tip-wizard.transform.forward*.1f,wizard.transform.forward);nearest=Mathf.Abs(Vector3.Dot(tip-wizard.transform.position,wizard.transform.forward));}
                if (panel!=null&&panel.NearSurface(tip)&&nearest>0) { nearRay = new Ray(tip-panel.transform.forward*.1f,panel.transform.forward); nearest=Mathf.Abs(Vector3.Dot(tip-panel.transform.position,panel.transform.forward)); }
                foreach (var plot in presenter.PlotPanels)
                    if (plot.TryNearSurface(tip,out var ray,out var distance) && distance<nearest) {nearest=distance;nearRay=ray;}
                foreach(var text in presenter.TextPanels)if(text.TryNearSurface(tip,out var textRay,out var textDistance)&&textDistance<nearest){nearest=textDistance;nearRay=textRay;}
                foreach(var audio in presenter.AudioPanels)if(audio.TryNearSurface(tip,out var audioRay,out var audioDistance)&&audioDistance<nearest){nearest=audioDistance;nearRay=audioRay;}
                foreach(var table in presenter.TablePanels)if(table.TryNearSurface(tip,out var tableRay,out var tableDistance)&&tableDistance<nearest){nearest=tableDistance;nearRay=tableRay;}
                foreach(var map in presenter.GeoPanels)if(map.TryNearSurface(tip,out var mapRay,out var mapDistance)&&mapDistance<nearest){nearest=mapDistance;nearRay=mapRay;}
                foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))if(p.TryNearSurface(tip,out var categoryRay,out var categoryDistance)&&categoryDistance<nearest){nearest=categoryDistance;nearRay=categoryRay;}
                foreach(var graph in presenter.GraphPanels)if(graph.TryNearSurface(tip,out var graphRay,out var graphDistance)&&graphDistance<nearest){nearest=graphDistance;nearRay=graphRay;}
                foreach(var tensor in presenter.TensorPanels)if(tensor.TryNearSurface(tip,out var tensorRay,out var tensorDistance)&&tensorDistance<nearest){nearest=tensorDistance;nearRay=tensorRay;}
                if(presenter.points?.SpatialViews!=null&&presenter.points.SpatialViews.LookNearSurface(tip,out var lookRay,out var lookDistance)&&lookDistance<nearest){nearest=lookDistance;nearRay=lookRay;}
                if (presenter.images != null && presenter.images.TryNearSurface(tip,out var imageRay,out var imageDistance) && imageDistance<nearest) {nearest=imageDistance;nearRay=imageRay;}
                if (presenter.depthPanels != null && presenter.depthPanels.TryNearSurface(tip,out var depthRay,out var depthDistance) && depthDistance<nearest) {nearest=depthDistance;nearRay=depthRay;}
                if (presenter.videos != null && presenter.videos.TryNearSurface(tip,out var videoRay,out var videoDistance) && videoDistance<nearest) {nearest=videoDistance;nearRay=videoRay;}
                if(presenter.RecordedCanvases!=null&&presenter.RecordedCanvases.TryNearSurface(tip,out var canvasRay,out var canvasDistance)&&canvasDistance<nearest){nearest=canvasDistance;nearRay=canvasRay;}
                if(presenter.Teleop!=null&&presenter.Teleop.TryNearSurface(tip,out var teleopRay,out var teleopDistance)&&teleopDistance<nearest){nearest=teleopDistance;nearRay=teleopRay;}
                if(presenter.LinkPanel!=null&&presenter.LinkPanel.TryNearSurface(tip,out var linkRay,out var linkDistance)&&linkDistance<nearest){nearest=linkDistance;nearRay=linkRay;}
                if(presenter.SelectionPanel!=null&&presenter.SelectionPanel.TryNearSurface(tip,out var selectionRay,out var selectionDistance)&&selectionDistance<nearest){nearest=selectionDistance;nearRay=selectionRay;}
                if (presenter.WorkspacePanels != null && presenter.WorkspacePanels.TryNearSurface(tip,out var treeRay,out var treeDistance) && treeDistance<nearest) {nearest=treeDistance;nearRay=treeRay;}
                if(wristPanel!=null&&wristPanel.NearSurface(tip)){var d=Mathf.Abs(Vector3.Dot(tip-wristPanel.transform.position,wristPanel.transform.forward));if(d<nearest){nearest=d;nearRay=new Ray(tip-wristPanel.transform.forward*.1f,wristPanel.transform.forward);}}
                if(presenter.Onboarding?.TryNear(tip,out var tourRay,out var tourDistance)==true&&tourDistance<nearest){nearRay=tourRay;nearest=tourDistance;}
                if(TryDirectSurface(tip,out var directRay,out var directDistance)&&directDistance<nearest){nearRay=directRay;nearest=directDistance;}
                if (!float.IsPositiveInfinity(nearest) && mode != InteractionMode.EyePinchOnly && !pokeFence[selected]){
                    if(PanelWindowController.TryHit(nearRay,out var nearWindow,out _)&&nearWindow.Hit(nearRay,out var nearHandle,out _)&&(nearHandle==PanelWindowController.Handle.Move||nearHandle==PanelWindowController.Handle.ResizeLeft||nearHandle==PanelWindowController.Handle.ResizeRight))SubmitHand(panel,hasTarget?selectedRay:nearRay,selectedPointer.Held,3,false);
                    else if(selectedPointer.Held){if(hasTarget)SubmitHand(panel,selectedRay,true,3,false);}
                    else{
                        if (touchArmedSide != selected)
                        {
                            touchArmed = touchRetreat = false;
                            touchArmedSide = selected;
                        }
                        SubmitDirectTouch(panel,tip,nearRay,priorTip,hadPriorTip);
                        if (previousHeld) { pointerOwner = selected; ownerEye = false; }
                        if (requireInputRelease && !previousHeld)
                        {
                            pokeFence[selected] = true;
                            pokeFencePoint[selected] = tip;
                        }
                    }
                }
                else
                {
                    if(presenter.Manipulator?.Grabbed==true){ReleaseAll();previousHeld=false;return;}
                    if(hasTarget || previousHeld){SubmitHand(panel,hasTarget?selectedRay:capturedAim,selectedPointer.Held,3,false);}
                    else if(!selectedPointer.Held){ReleaseAll();previousHeld=false;}

                }
                if (!selectedPointer.Held && previousSource != 2) pointerOwner = -1;
                return;
            }
            if (selectedPointer.Tracked && !selectedPointer.HasTip)
            {
                currentHandPosition = selectedPointer.Position;
                if (hasTarget || previousHeld)
                    SubmitHand(panel, hasTarget ? selectedRay : capturedAim, selectedPointer.Held, 3, false);
                if (!selectedPointer.Held) pointerOwner = -1;
                return;
            }
            // Missing tracking is cancellation, never a synthetic button release.
            // Retain the release fence until an actual tracked input reports release.
            if(previousHeld||spherePressed||requireInputRelease){
                if(Mouse.current!=null){Submit(panel,presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()),Mouse.current.leftButton.isPressed,4);return;}
                InterruptInput();return;
            }
            if(EyeRay(out var gazeOnly)){ShowAim(gazeOnly,true,false);Submit(panel,gazeOnly,false,3);return;}
            if (Mouse.current != null)
            {
                Submit(panel, presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()), Mouse.current.leftButton.isPressed, 4); return;
            }
            if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);ReleaseAll(); previousHeld = false;
        }
        bool TwoRayGesture(){
            bool Controller(XRNode node,out Ray ray,out bool held){ray=default;held=false;var device=InputDevices.GetDeviceAtXRNode(node);if((device.characteristics&InputDeviceCharacteristics.Controller)==0||(device.characteristics&InputDeviceCharacteristics.HandTracking)!=0)return false;if((device.characteristics&InputDeviceCharacteristics.Controller)==0||!device.TryGetFeatureValue(CommonUsages.isTracked,out var tracked)||!tracked||!device.TryGetFeatureValue(CommonUsages.devicePosition,out var position)||!device.TryGetFeatureValue(CommonUsages.deviceRotation,out var rotation))return false;ReadAimPose(device,ref position,ref rotation);device.TryGetFeatureValue(CommonUsages.triggerButton,out held);ray=new Ray(ToWorld(position),presenter.view.transform.parent!=null?presenter.view.transform.parent.TransformDirection(rotation*Vector3.forward):rotation*Vector3.forward);return true;}
            if(Controller(XRNode.LeftHand,out var left,out var leftHeld)&&Controller(XRNode.RightHand,out var right,out var rightHeld)&&leftHeld&&rightHeld)return presenter.SubmitMapGesture(left,right,true);
            presenter.SubmitMapGesture(default,default,false);return false;
        }
        bool requireInputRelease;
        public bool WaitingForInputRelease => requireInputRelease;
        public void RequireInputRelease(){requireInputRelease=true;CancelCapturedInput();}
        public void CancelCapturedInput(){if(presenter!=null)ReleaseAll();previousHeld=false;haveStableRay=false;aimFrame=touchFrame=null;touchArmed=touchRetreat=false;touchArmedSide=-1;havePreviousTip[0]=havePreviousTip[1]=false;}
        void ReleaseAll() { pinPressed=false;CancelSphereCapture();presenter?.Onboarding?.CancelPreviewInteraction(); GetComponent<WorkspaceOverview>()?.Release();windowGrab?.Release();windowGrab=null;presenter.Manipulator?.EndPointerWorkspaceGrab(); EndPointerGrab(); foreach(var audio in presenter.AudioPanels)audio.Release(); presenter.Teleop?.Release();presenter.LinkPanel?.Release(); presenter.ConnectionWizard?.Release();presenter.NavigationMenu?.Release();foreach(var map in presenter.GeoPanels)map.Release(); foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))p.Release(); foreach(var table in presenter.TablePanels)table.Release(); foreach(var graph in presenter.GraphPanels)graph.Release(); tap.Cancel();presenter.CancelPickInput();presenter.SelectionPanel?.Release(); presenter.Timeline?.Release();GetComponent<WristTimeline>()?.Panel?.Release(); foreach (var plot in presenter.PlotPanels) plot.Release(); foreach(var text in presenter.TextPanels)text.Release(); foreach(var tensor in presenter.TensorPanels)tensor.Release(); presenter.WorkspacePanels?.Release(); presenter.images?.Release(); presenter.depthPanels?.Release(); presenter.videos?.Release(); presenter.RecordedCanvases?.Release(); }
        void OnDisable() { ResetHandRays();if(previousHeld||spherePressed||requireInputRelease)InterruptInput();else CancelCapturedInput();Shader.SetGlobalFloat("_RerunGazeValid",0);if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);HidePointers();aggregateHover=false; }
        Vector3 ToWorld(Vector3 value) => presenter.view.transform.parent!=null?presenter.view.transform.parent.TransformPoint(value):value;
        internal static void ReadAimPose(UnityEngine.XR.InputDevice device, ref Vector3 position, ref Quaternion rotation)
        {
            // The emulator's desktop cursor and a headset controller both drive the
            // OpenXR aim pose. The grip pose describes the held device, not its ray.
            if (device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("PointerPosition"), out var aimPosition) &&
                device.TryGetFeatureValue(new InputFeatureUsage<Quaternion>("PointerRotation"), out var aimRotation))
            {
                position = aimPosition;
                rotation = aimRotation;
            }
        }
        /// <summary>Last production panel route, for input diagnostics.</summary>
        public int LastTargetKind { get; private set; }
        public Ray LastRay { get; private set; }
        public double LastRayTime { get; private set; }=double.NegativeInfinity;
        public bool LastHeld { get; private set; }
        public int LastSource { get; private set; }
        /// <summary>Actual SDK-provided hand aim; independent of gaze-and-pinch panel routing.
        /// No inferred bare-finger pointing gesture is substituted when the SDK aim is invalid.</summary>
        public bool TryAssistantPointingRay(out Ray ray)
        {
            ray=default;if(presenter?.view==null)return false;bool found=false;
            foreach(var device in UnityEngine.InputSystem.InputSystem.devices){
                if((device.layout!="PicoAimHand"&&device.layout!="MetaAimHand")||!(device is TrackedDevice tracked)||tracked.isTracked.ReadValue()<.5f||(tracked.trackingState.ReadValue()&3)!=3)continue;
                var flags=device.TryGetChildControl<UnityEngine.InputSystem.Controls.IntegerControl>("aimFlags");if(flags==null||(flags.ReadValue()&3)!=3)continue;
                var position=tracked.devicePosition.ReadValue();var rotation=tracked.deviceRotation.ReadValue();var direction=rotation*Vector3.forward;
                if(float.IsNaN(position.x)||float.IsNaN(position.y)||float.IsNaN(position.z)||float.IsInfinity(position.x)||float.IsInfinity(position.y)||float.IsInfinity(position.z)||direction.sqrMagnitude<.5f||float.IsNaN(direction.sqrMagnitude))continue;
                var origin=presenter.view.transform.parent;ray=new Ray(ToWorld(position),origin!=null?origin.TransformDirection(direction).normalized:direction.normalized);found=true;
                if(device.usages.Contains(activeLeft?UnityEngine.InputSystem.CommonUsages.LeftHand:UnityEngine.InputSystem.CommonUsages.RightHand))return true;
            }
            return found;
        }
#if UNITY_EDITOR
        public struct SimulatedPointer
        {
            public bool Tracked, Controller, Held, HasTip;
            public Ray Ray;
            public Vector3 Position, Tip, Right;
            public float PalmReach;
        }

        readonly SimulatedPointer[] simulatedPointers = new SimulatedPointer[2];
        bool simulatedInput, simulatedEyeValid;
        Ray simulatedEye;
        double? simulatedRayTime;

        public void SimulatePointerFrame(SimulatedPointer left, SimulatedPointer right,
            bool eyeTracked, Ray eyeRay, double? sampledSeconds = null)
        {
            simulatedRayTime = sampledSeconds;
            simulatedInput = true;
            simulatedPointers[0] = left;
            simulatedPointers[1] = right;
            simulatedEyeValid = eyeTracked;
            simulatedEye = eyeRay;
            Update();
            LateUpdate();
        }

        public void EndSimulatedPointerFrames()
        {
            simulatedInput = false;
            simulatedRayTime = null;
            ResetHandRays();
            simulatedEyeValid = false;
            aggregateHover = false;
            FenceTrackedPointers();
            RequireInputRelease();
            HidePointers();
        }
#endif

        public void SubmitRay(Ray ray, bool held, int source = 4,double? sampledSeconds=null)
        {
            if (presenter != null)
            {
                bool previousAggregate = aggregateHover;
                aggregateHover = false;
                Submit(presenter.Timeline, ray, held, source, sampledSeconds);
                aggregateHover = previousAggregate;
            }
        }
        public float NearestUiDistance(Ray ray)
        {
            var wrist=GetComponent<WristTimeline>()?.Panel;
            float result=float.PositiveInfinity;if(presenter.AssistantNarrator?.Raycast(ray,out var narratorDistance)==true)result=narratorDistance;var overview=GetComponent<WorkspaceOverview>();if(overview!=null&&overview.RaycastDistance(ray,out var overviewDistance))result=Mathf.Min(result,overviewDistance);
            if(FeatureAnnotation.TryPinHit(ray,out _,out var labelDistance))result=Mathf.Min(result,labelDistance);
            if(presenter.Onboarding?.ExtraRaycast(ray,out var tutorialDistance)==true)result=Mathf.Min(result,tutorialDistance);
            if(wrist!=null&&wrist.RaycastDistance(ray,out var wristDistance))result=Mathf.Min(result,wristDistance);
            void Hit(bool found,float distance){if(found&&distance>=0&&distance<result)result=distance;}
            if(presenter.ConnectionWizard!=null)Hit(presenter.ConnectionWizard.RaycastDistance(ray,out var uiDistance1),uiDistance1);
            if(presenter.NavigationMenu!=null)Hit(presenter.NavigationMenu.RaycastDistance(ray,out var uiDistance2),uiDistance2);
            Hit(PanelWindowController.TryHit(ray,out _,out var chromeDistance),chromeDistance);
            if(presenter.Timeline!=null&&PanelWindowController.AllowsContent(presenter.Timeline.transform))Hit(presenter.Timeline.RaycastDistance(ray,out var uiDistance3),uiDistance3);
            foreach(var p in presenter.PlotPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance4),uiDistance4);
            foreach(var p in presenter.TextPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance5),uiDistance5);
            foreach(var p in presenter.AudioPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance6),uiDistance6);
            foreach(var p in presenter.TablePanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance7),uiDistance7);
            foreach(var p in presenter.TensorPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance8),uiDistance8);
            foreach(var p in presenter.GraphPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance9),uiDistance9);
            foreach(var p in presenter.GeoPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance10),uiDistance10);
            foreach(var p in presenter.StatePanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance11),uiDistance11);
            foreach(var p in presenter.BarPanels)if(PanelWindowController.AllowsContent(p.transform))Hit(p.RaycastDistance(ray,out var uiDistance12),uiDistance12);
            if(presenter.WorkspacePanels!=null)Hit(presenter.WorkspacePanels.RaycastDistance(ray,out var uiDistance13),uiDistance13);
            if(presenter.images!=null)Hit(presenter.images.RaycastDistance(ray,out var uiDistance14),uiDistance14);
            if(presenter.depthPanels!=null)Hit(presenter.depthPanels.RaycastDistance(ray,out var uiDistance15),uiDistance15);
            if(presenter.videos!=null)Hit(presenter.videos.RaycastDistance(ray,out var uiDistance16),uiDistance16);
            if(presenter.RecordedCanvases!=null)Hit(presenter.RecordedCanvases.RaycastDistance(ray,out var uiDistance17),uiDistance17);
            if(presenter.Teleop!=null)Hit(presenter.Teleop.RaycastDistance(ray,out var uiDistance18),uiDistance18);
            if(presenter.LinkPanel!=null)Hit(presenter.LinkPanel.RaycastDistance(ray,out var uiDistance19),uiDistance19);
            if(presenter.SelectionPanel!=null)Hit(presenter.SelectionPanel.RaycastDistance(ray,out var uiDistance20),uiDistance20);
            if(presenter.points?.SpatialViews!=null)Hit(presenter.points.SpatialViews.RaycastDistance(ray,out var uiDistance21),uiDistance21);
            foreach (var window in PanelWindowController.Windows)
            {
                if (window == null || window.Closed || window.Minimized || !window.ContentInteractive || window.Target == null) continue;
                var target = window.Target;
                var rect = target.GetComponent<RectTransform>();
                if (rect != null && new Plane(target.forward, target.position).Raycast(ray, out var distance) &&
                    distance >= 0 && distance <= 5 &&
                    rect.rect.Contains((Vector2)target.InverseTransformPoint(ray.GetPoint(distance))))
                    result = Mathf.Min(result, distance);
            }
            return result;
        }
        void Submit(TimelinePanel panel, Ray ray, bool held, int source,double? sampledSeconds=null)
        {
            LastRay=ray;LastRayTime=Time.realtimeSinceStartupAsDouble;LastHeld=held;LastSource=source;
            if(source!=previousSource){bool interrupted=previousHeld||spherePressed;ReleaseAll();previousHeld=false;previousSource=source;if(interrupted)requireInputRelease=held;}
            if(requireInputRelease){
                CancelSphereCapture();
                if(held){previousHeld=true;return;}
                // One physical release must reach the existing tutorial/control gates too.
                requireInputRelease=false;previousHeld=false;
            }
            if (!aggregateHover) ControlHover.UpdateAll(ray,held,NearestUiDistance(ray));
            if(pinPressed){presenter.AssistantNarrator?.SetSphereHover(false);if(!held)pinPressed=false;previousHeld=held;LastTargetKind=28;return;}
            bool capturedBeforeRoute=HasRoutedCapture;if(capturedBeforeRoute&&!spherePressed)presenter.AssistantNarrator?.SetSphereHover(false);
            if(!capturedBeforeRoute&&held&&!previousHeld&&ButtonActivationGuard.Blocks(ray,NearestUiDistance(ray))){RequireInputRelease();return;}
            if(!capturedBeforeRoute&&FeatureAnnotation.TryPinHit(ray,out var pinLabel,out var pinDistance)&&pinDistance<=NearestUiDistance(ray)+.0001f){if(held&&!previousHeld){pinPressed=true;presenter.AssistantNarrator?.UserInteraction();pinLabel.ActivatePin();UiSound.Play();}presenter.AssistantNarrator?.SetSphereHover(false);previousHeld=held;LastTargetKind=28;return;}
            if((spherePressed||!capturedBeforeRoute)&&RouteSphere(ray,held,sampledSeconds??Time.realtimeSinceStartupAsDouble)){LastTargetKind=27;previousHeld=held;return;}
            // A raw pinch is not a committed application action and must never revoke a voice question.
            // Deliver the held drag and its release to the existing preview owner before
            // considering newly crossed navigation surfaces (including the wrist menu).
            if(presenter.Onboarding?.PreviewCaptured==true)
            {
                presenter.Onboarding.Route(ray,held,source);
                previousHeld=held;
                return;
            }
            var recovery=presenter.NavigationMenu;
            if(recovery?.Interactive==true&&(recovery.Captured||!capturedBeforeRoute&&recovery.RaycastDistance(ray,out _))){
                bool press=held&&!previousHeld&&!requireInputRelease;if(!held)requireInputRelease=false;
                if(press)ReleaseAll();presenter.ClearPointHover();LastTargetKind=AppNavigationPanel.PointerKind;recovery.Pointer(ray,press,held);previousHeld=held;previousSource=source;return;
            }
            if(!capturedBeforeRoute&&!PanelDragActive&&presenter.Onboarding?.Route(ray,held,source)==true){previousHeld=held;return;}
            if(!capturedBeforeRoute&&!PanelDragActive&&held&&presenter.Onboarding?.AllowsActivation(ray)==false)held=false;
            var circle=presenter.Manipulator;circle?.mapBase?.PointerHover(circle.WorkspaceRaycast(ray,out var distanceToDisc)&&NearestUiDistance(ray)>distanceToDisc?ray:default);
            var wristPanel=GetComponent<WristTimeline>()?.Panel;
            if(wristPanel!=null&&(wristPanel.Captured||!((panel?.Captured)??false)&&wristPanel.RaycastDistance(ray,out var wristHit)&&wristHit<=NearestUiDistance(ray)+.0001f))panel=wristPanel;
            if(panel!=wristPanel)wristPanel?.Release();else presenter.Timeline?.Release();

            if(!held&&presenter.WorkspacePanels!=null){float scroll=source==4&&Mouse.current!=null?Mouse.current.scroll.ReadValue().y:0;if(source==1){var scrollDevice=InputDevices.GetDeviceAtXRNode(activeLeft?XRNode.LeftHand:XRNode.RightHand);if(scrollDevice.TryGetFeatureValue(CommonUsages.primary2DAxis,out var axis)&&Mathf.Abs(axis.y)>.6f)scroll=axis.y;}if(Mathf.Abs(scroll)>.01f&&Time.unscaledTime>=nextEntityScroll&&(presenter.WorkspacePanels.ScrollAt(ray,scroll>0?-1:1)||presenter.TextPanels.Any(p=>p.ScrollAt(ray,scroll>0?-1:1))||(GetComponent<WorkspaceOverview>()?.ScrollAt(ray,scroll>0?-1:1)??false))){presenter.AssistantNarrator?.UserInteraction();nextEntityScroll=Time.unscaledTime+.12f;}}
            LastRay=ray;LastHeld=held;LastSource=source;PanelWindowController.UpdateHover(ray,NearestUiDistance(ray));
            if(requireInputRelease){previousHeld=held;if(!held){requireInputRelease=false;previousHeld=false;}return;}
            var pressed = held && !previousHeld;if(pressed&&!float.IsPositiveInfinity(NearestUiDistance(ray)))UiSound.Play();
            var overview=GetComponent<WorkspaceOverview>();if(overview!=null&&(overview.Captured||!capturedBeforeRoute&&overview.RaycastDistance(ray,out var overviewDistance)&&overviewDistance<=NearestUiDistance(ray)+.0001f)){LastTargetKind=25;overview.Pointer(ray,pressed,held);previousHeld=held;return;}
            if(windowGrab!=null)
            {
                LastTargetKind=24;presenter.ClearPointHover();windowGrab.Pointer(ray,false,held);
                if(source==4&&Mouse.current!=null)windowGrab.AdjustDepth(Mouse.current.scroll.ReadValue().y*.001f);
                if(!held||!windowGrab.Captured)windowGrab=null;previousHeld=held;return;
            }
            if(presenter.ConnectionWizard?.Captured==true){presenter.ConnectionWizard.Pointer(ray,pressed,held);previousHeld=held;return;}
            if(presenter.Manipulator?.PointerWorkspaceCaptured==true)
            {
                LastTargetKind=23;presenter.ClearPointHover();
                if(held)
                {
                    tap.Move(Time.realtimeSinceStartupAsDouble,source,ray.origin.x,ray.origin.y,ray.origin.z);
                    presenter.Manipulator.UpdatePointerWorkspaceGrab(ray);
                    if(source==4&&Mouse.current!=null)presenter.Manipulator.ScalePointerWorkspace(Mouse.current.scroll.ReadValue().y*.0015f);
                }
                else
                {
                    bool moved=presenter.Manipulator.EndPointerWorkspaceGrab();
                    if(!moved&&tap.Release(Time.realtimeSinceStartupAsDouble,source,ray.origin.x,ray.origin.y,ray.origin.z))presenter.RequestScenePick(ray);
                    else tap.Cancel();
                }
                previousHeld=held;return;
            }
            if(pointerGrab!=null)
            {
                LastTargetKind=22;presenter.ClearPointHover();
                if(held&&pointerGrab.Interactive){pointerGrab.UpdateGrab(ray);if(source==4&&Mouse.current!=null)pointerGrab.AdjustDepth(Mouse.current.scroll.ReadValue().y*.001f);}else EndPointerGrab();
                previousHeld=held;return;
            }
            var navigation=presenter.NavigationMenu;
            if(navigation?.Interactive==true&&(navigation.Captured||!capturedBeforeRoute&&navigation.RaycastDistance(ray,out _)))
            {
                if(pressed)ReleaseAll();
                presenter.ClearPointHover();LastTargetKind=AppNavigationPanel.PointerKind;
                navigation.Pointer(ray,pressed,held);previousHeld=held;return;
            }
            navigation?.Release();
            float nearestUi=NearestUiDistance(ray);
            if(!capturedBeforeRoute&&PanelWindowController.TryHit(ray,out var window,out var windowHit)&&windowHit<=nearestUi+.0001f)
            {
                if(pressed){presenter.Manipulator?.Release();ReleaseAll();}
                LastTargetKind=24;presenter.ClearPointHover();window.Pointer(ray,pressed,held);
                if(window.Captured)windowGrab=window;previousHeld=held;return;
            }
            var wizard=presenter.ConnectionWizard;
            if(wizard?.Interactive==true&&wizard.RaycastDistance(ray,out var wizardHit)&&wizardHit<=nearestUi+.0001f)
            {if(pressed){presenter.Manipulator?.Release();ReleaseAll();}presenter.ClearPointHover();LastTargetKind=20;wizard.Pointer(ray,pressed,held);previousHeld=held;return;}
            var captured = (presenter.Teleop?.Captured??false) || (presenter.SelectionPanel?.Captured??false) || (presenter.RecordedCanvases?.Captured ?? false) || (presenter.videos?.Captured ?? false) || (presenter.depthPanels?.Captured ?? false) || (panel?.Captured??false) || (presenter.WorkspacePanels?.Captured ?? false) || (presenter.images?.Captured ?? false);
            foreach (var plot in presenter.PlotPanels) captured |= plot.Captured;foreach(var text in presenter.TextPanels)captured|=text.Captured;
            foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))captured|=p.Captured;
            foreach(var map in presenter.GeoPanels)captured|=map.Captured;
            foreach(var tensor in presenter.TensorPanels)captured|=tensor.Captured;foreach(var graph in presenter.GraphPanels)captured|=graph.Captured;foreach(var table in presenter.TablePanels)captured|=table.Captured;
            if (held && !captured && (source == 1 || source == 2 || source == 3 || source == 4) && !(presenter.images?.CameraActionHit(ray)??false)&&!(presenter.videos?.CameraActionHit(ray)??false)&&!(presenter.depthPanels?.CameraActionHit(ray)??false)&&!(presenter.RecordedCanvases?.CameraActionHit(ray)??false)&&!(presenter.points?.SpatialViews?.LookCloseHit(ray)??false) && PanelMotion.TryTitleHit(ray,out var title,out var titleDistance)&&titleDistance<=nearestUi+.0001f)
            {

                if(pressed)
                {
                    presenter.Manipulator?.Release();ReleaseAll();pointerGrab=title;
                    pointerGrab.BeginGrab(ray,titleDistance);LastTargetKind=22;
                    previousHeld=held;return;
                }
            }
            foreach(var audio in presenter.AudioPanels)captured|=audio.Captured;
            AudioPanelRenderer targetAudio=null;
            GeoMapPanelRenderer targetMap=null;var kind=0; SeriesPanelRenderer targetPlot=null;RecordedTextPanelRenderer targetText=null;TensorPanelRenderer targetTensor=null;GraphPanelRenderer targetGraph=null;TablePanelRenderer targetTable=null; CategoricalPanelRenderer targetCategory=null; var nearest=float.PositiveInfinity;
            // Keep an active drag captured until release, even when its ray crosses a peer.
            if (previousHeld)
            {
                if(presenter.Teleop?.Captured??false)kind=12;
                if(presenter.SelectionPanel?.Captured??false)kind=11;
                if (panel?.Captured??false) kind=1;
                foreach (var plot in presenter.PlotPanels) if (plot.Captured) {kind=2;targetPlot=plot;break;}
                if (presenter.WorkspacePanels?.Captured ?? false) kind=3;
                if (presenter.images?.Captured ?? false) kind=4;
                if (presenter.depthPanels?.Captured ?? false) kind=5;
                if (presenter.videos?.Captured ?? false) kind=6;
                foreach(var text in presenter.TextPanels)if(text.Captured){kind=7;targetText=text;break;}
                foreach(var tensor in presenter.TensorPanels)if(tensor.Captured){kind=9;targetTensor=tensor;break;}
                foreach(var audio in presenter.AudioPanels)if(audio.Captured){kind=15;targetAudio=audio;break;}
                if(presenter.RecordedCanvases?.Captured??false)kind=8;
                foreach(var table in presenter.TablePanels)if(table.Captured){kind=14;targetTable=table;break;}
                foreach(var map in presenter.GeoPanels)if(map.Captured){kind=18;targetMap=map;break;}
                foreach(var p in presenter.StatePanels)if(p.Captured){kind=16;targetCategory=p;break;}foreach(var p in presenter.BarPanels)if(p.Captured){kind=17;targetCategory=p;break;}
                foreach(var graph in presenter.GraphPanels)if(graph.Captured){kind=10;targetGraph=graph;break;}
            }
            if(kind!=0)foreach(var audio in presenter.AudioPanels)if(audio.Captured){kind=15;targetAudio=audio;break;}
            if (kind==0)
            {
                if (panel!=null && panel.RaycastDistance(ray,out var distance)) {kind=1;nearest=distance;}
                foreach (var plot in presenter.PlotPanels)
                    if (plot.RaycastDistance(ray,out var hit) && hit<nearest) {kind=2;targetPlot=plot;nearest=hit;}
                foreach(var text in presenter.TextPanels)if(text.RaycastDistance(ray,out var textHit)&&textHit<nearest){kind=7;targetText=text;nearest=textHit;}
                foreach(var audio in presenter.AudioPanels)if(audio.RaycastDistance(ray,out var audioHit)&&audioHit<nearest){kind=15;targetAudio=audio;nearest=audioHit;}
                foreach(var table in presenter.TablePanels)if(table.RaycastDistance(ray,out var tableHit)&&tableHit<nearest){kind=14;targetTable=table;nearest=tableHit;}
                foreach(var map in presenter.GeoPanels)if(map.RaycastDistance(ray,out var mapHit)&&mapHit<nearest){kind=18;targetMap=map;nearest=mapHit;}
                foreach(var p in presenter.StatePanels)if(p.RaycastDistance(ray,out var categoryHit)&&categoryHit<nearest){kind=16;targetCategory=p;nearest=categoryHit;}foreach(var p in presenter.BarPanels)if(p.RaycastDistance(ray,out var barHit)&&barHit<nearest){kind=17;targetCategory=p;nearest=barHit;}
                foreach(var graph in presenter.GraphPanels)if(graph.RaycastDistance(ray,out var graphHit)&&graphHit<nearest){kind=10;targetGraph=graph;nearest=graphHit;}
                foreach(var tensor in presenter.TensorPanels)if(tensor.RaycastDistance(ray,out var tensorHit)&&tensorHit<nearest){kind=9;targetTensor=tensor;nearest=tensorHit;}
                if (presenter.WorkspacePanels!=null && presenter.WorkspacePanels.RaycastDistance(ray,out var treeHit) && treeHit<nearest) {kind=3;nearest=treeHit;}
                if (presenter.images!=null && presenter.images.RaycastDistance(ray,out var imageHit) && imageHit<nearest) {kind=4;nearest=imageHit;}
                if (presenter.depthPanels!=null && presenter.depthPanels.RaycastDistance(ray,out var depthHit) && depthHit<nearest) {kind=5;nearest=depthHit;}
                if (presenter.videos!=null && presenter.videos.RaycastDistance(ray,out var videoHit) && videoHit<nearest) {kind=6;nearest=videoHit;}
                if(presenter.RecordedCanvases!=null&&presenter.RecordedCanvases.RaycastDistance(ray,out var canvasHit)&&canvasHit<nearest){kind=8;nearest=canvasHit;}
                if(presenter.Teleop!=null&&presenter.Teleop.RaycastDistance(ray,out var teleopHit)&&teleopHit<nearest){kind=12;nearest=teleopHit;}
                if(presenter.LinkPanel!=null&&presenter.LinkPanel.RaycastDistance(ray,out var linkHit)&&linkHit<nearest){kind=19;nearest=linkHit;}
                if(presenter.SelectionPanel!=null&&presenter.SelectionPanel.RaycastDistance(ray,out var selectionHit)&&selectionHit<nearest){kind=11;nearest=selectionHit;}
                if(presenter.points?.SpatialViews!=null&&presenter.points.SpatialViews.LookRaycastDistance(ray,out var lookHit)&&lookHit<nearest){kind=20;nearest=lookHit;}
                if(presenter.points?.SpatialViews!=null&&presenter.points.SpatialViews.RaycastDistance(ray,out var spatialHit)&&spatialHit<nearest){kind=13;nearest=spatialHit;}
            }
            if((kind==0||kind==13)&&!held)presenter.UpdatePointHover(ray);else presenter.ClearPointHover();
            LastTargetKind=kind;
            if(kind!=12)presenter.Teleop?.Release();
            if(kind!=19)presenter.LinkPanel?.Release();
            foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))if((kind!=16&&kind!=17)||p!=targetCategory)p.Release();
            if(kind!=11)presenter.SelectionPanel?.Release();
            if (kind!=1) panel?.Release();
            foreach(var plot in presenter.PlotPanels) if(kind!=2 || plot!=targetPlot) plot.Release();
            foreach(var text in presenter.TextPanels)if(kind!=7||text!=targetText)text.Release();
            foreach(var audio in presenter.AudioPanels)if(kind!=15||audio!=targetAudio)audio.Release();
            foreach(var table in presenter.TablePanels)if(kind!=14||table!=targetTable)table.Release();
            foreach(var map in presenter.GeoPanels)if(kind!=18||map!=targetMap)map.Release();
            foreach(var graph in presenter.GraphPanels)if(kind!=10||graph!=targetGraph)graph.Release();
            foreach(var tensor in presenter.TensorPanels)if(kind!=9||tensor!=targetTensor)tensor.Release();
            if(kind!=3)presenter.WorkspacePanels?.Release();
            if(kind!=4)presenter.images?.Release();
            if(kind!=5)presenter.depthPanels?.Release();
            if(kind!=6)presenter.videos?.Release();
            if(kind!=8)presenter.RecordedCanvases?.Release();
            if(kind==20)presenter.points.SpatialViews.LookPointer(ray,pressed);
            else if(kind==12)presenter.Teleop.Pointer(ray,pressed,held);
            else if(kind==19)presenter.LinkPanel.Pointer(ray,pressed,held);
            else if(kind==16||kind==17)targetCategory.Pointer(ray,pressed,held);
            else if(kind==11)presenter.SelectionPanel.Pointer(ray,pressed,held);
            else if(kind==1)panel.Pointer(ray,pressed,held);
            else if(kind==2)targetPlot.Pointer(ray,pressed,held);
            else if(kind==3)presenter.WorkspacePanels.Pointer(ray,pressed,held);
            else if(kind==4)presenter.images.Pointer(ray,pressed,held);
            else if(kind==5)presenter.depthPanels.Pointer(ray,pressed,held);
            else if(kind==6)presenter.videos.Pointer(ray,pressed,held);
            else if(kind==7)targetText.Pointer(ray,pressed,held);
            else if(kind==10)targetGraph.Pointer(ray,pressed,held);
            else if(kind==15)targetAudio.Pointer(ray,pressed,held);
            else if(kind==18)targetMap.Pointer(ray,pressed,held);
            else if(kind==14)targetTable.Pointer(ray,pressed,held);
            else if(kind==9)targetTensor.Pointer(ray,pressed,held);
            else if(kind==8)presenter.RecordedCanvases.Pointer(ray,pressed,held);
            if((kind==0||kind==13)&&source==4&&Mouse.current!=null)
                presenter.Manipulator?.ScaleWorkspaceAtRay(ray,Mouse.current.scroll.ReadValue().y*.0015f);
            if((kind==0||kind==13)&&pressed&&(source==1||source==3||source==4)&&presenter.Manipulator?.BeginPointerWorkspaceGrab(ray,source,source==1||source==3&&!ownerEye,ownerEye)==true)
            {tap.Begin(Time.realtimeSinceStartupAsDouble,source,ray.origin.x,ray.origin.y,ray.origin.z);presenter.ClearPointHover();LastTargetKind=23;previousHeld=held;return;}
            if(kind==0||kind==13){var pos=ray.origin;double now=Time.realtimeSinceStartupAsDouble;if(pressed)tap.Begin(now,source,pos.x,pos.y,pos.z);else if(held)tap.Move(now,source,pos.x,pos.y,pos.z);else if(previousHeld&&tap.Release(now,source,pos.x,pos.y,pos.z))presenter.RequestScenePick(ray);}else tap.Cancel();
            previousHeld = held;
        }
    }
}
