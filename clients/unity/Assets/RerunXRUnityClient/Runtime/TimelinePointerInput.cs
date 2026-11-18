using System.Linq;
using System.Collections.Generic;
using RerunXR.Client;
using RerunXR.Presentation.Connectivity;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    [DefaultExecutionOrder(-100)]
    public sealed partial class TimelinePointerInput : MonoBehaviour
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
        public bool WorkspaceHandInputBlocked(Ray ray, bool handInput = false, bool left = false)
        {
            if (handInput && handReserved[left ? 0 : 1]) return true;
            if ((!handInput && requireInputRelease) || pinPressed || spherePressed || HasRoutedCapture) return true;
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
        Ray capturedAim;
        Vector3 capturedHandOrigin,currentHandPosition,capturedHandLocal;
        GameObject aimCursor;
        Material eyeCursorMaterial;

        // Eye feedback is independent of the tracked-device beam and reticle.
        void ShowAim(Ray ray, bool gaze, bool held, bool controllerLine = false)
        {
            if (controllerLine || !gaze) return;
            if (aimCursor == null)
            {
                aimCursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                var collider = aimCursor.GetComponent<Collider>();
                if (Application.isPlaying) Destroy(collider);
                else DestroyImmediate(collider);
                aimCursor.name = "Eye cursor";
                aimCursor.transform.SetParent(transform, false);
                aimCursor.transform.localScale = Vector3.one * .008f;
                eyeCursorMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                eyeCursorMaterial.color = new Color(.3f, .85f, 1);
                aimCursor.GetComponent<Renderer>().sharedMaterial = eyeCursorMaterial;
            }
            aimCursor.SetActive(WorkspacePassthrough.ShowEyeCursor);
            var distance = NearestUiDistance(ray);
            aimCursor.transform.position = ray.GetPoint(float.IsPositiveInfinity(distance) ? 2 : distance);
        }

        void OnDestroy()
        {
            if (eyeCursorMaterial == null) return;
            if (Application.isPlaying) Destroy(eyeCursorMaterial);
            else DestroyImmediate(eyeCursorMaterial);
        }

        void OnApplicationFocus(bool focused)
        {
            ResetGaze();
            if (!focused) InterruptInput();
            else ButtonActivationGuard.RearmAll();
        }

        void OnApplicationPause(bool paused)
        {
            ResetGaze();
            if (paused) InterruptInput();
            else ButtonActivationGuard.RearmAll();
        }

        void InterruptInput()
        {
            FenceTrackedInput();
            RequireInputRelease();
            Shader.SetGlobalFloat("_RerunGazeValid", 0);
            HidePointerFeedback();
        }

        void SubmitHand(TimelinePanel panel,Ray ray,bool held,int source,bool allowGaze=true)
        {
            var handOrigin=currentHandPosition;
            var eye=default(Ray);bool gaze=allowGaze&&EyeRay(out eye);if(gaze)ray=eye;
            if(!previousHeld&&held){capturedHandOrigin=handOrigin;capturedAim=ray;aimFrame=ContactFrame(capturedAim);if(aimFrame!=null){capturedHandLocal=aimFrame.InverseTransformPoint(handOrigin);aimLocalOrigin=aimFrame.InverseTransformPoint(capturedAim.origin);aimLocalDirection=aimFrame.InverseTransformDirection(capturedAim.direction);}}
            if(held||previousHeld)
            {
                bool railCapture=(presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false);
                ray=PanelDragActive||railCapture?capturedAim:aimFrame!=null?new Ray(aimFrame.TransformPoint(aimLocalOrigin),aimFrame.TransformDirection(aimLocalDirection)):capturedAim;
                if(spherePressed||(presenter.Onboarding?.PreviewCaptured??false)||presenter.TensorPanels.Any(p=>p.Captured)||PanelDragActive||((presenter.Timeline?.Captured??false)||(GetComponent<WristTimeline>()?.Panel?.Captured??false))||(presenter.Manipulator?.PointerWorkspaceCaptured??false))ray.origin+=!PanelDragActive&&aimFrame!=null?handOrigin-aimFrame.TransformPoint(capturedHandLocal):handOrigin-capturedHandOrigin;
            }
            if(Application.isPlaying)ShowAim(ray,gaze,held);Submit(panel,ray,held,source);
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
            var wrist=GetComponent<WristTimeline>()?.Panel;if(wrist!=null)Consider(wrist.transform,wrist.EffectiveRect,wrist.GetComponent<Canvas>());
            ray=best;distance=nearest;return !float.IsPositiveInfinity(nearest);
        }
        int previousSource;
        PanelGrabAnchor pointerGrab;
        PanelWindowController windowGrab;
        public bool PanelDragActive=>(pointerGrab!=null&&pointerGrab.Grabbed)||(windowGrab?.Captured??false);
        void EndPointerGrab(){if(pointerGrab!=null)pointerGrab.EndGrab();pointerGrab=null;}
        void Awake() => InitializeGaze();

        void Start()
        {
            if (GetComponent<WorkspaceOverview>() == null) gameObject.AddComponent<WorkspaceOverview>();
            if (GetComponent<EyeTrackingNotice>() == null) gameObject.AddComponent<EyeTrackingNotice>();
            if (GetComponent<WristTimeline>() == null) gameObject.AddComponent<WristTimeline>();
            if (GetComponent<TrackedHandPresentation>() == null) gameObject.AddComponent<TrackedHandPresentation>();
        }

        void Update()
        {
            HidePointerFeedback();
            if (presenter == null || presenter.view == null || !Application.isEditor && !Application.isFocused)
            {
                InterruptInput();
                return;
            }
#if UNITY_ANDROID && DEVELOPMENT_BUILD
            if (UiReviewProbe.Active) return;
#endif
            bool gazeReady = EyeRay(out var gaze);
            Shader.SetGlobalFloat("_RerunGazeValid", gazeReady ? 1 : 0);
            Shader.SetGlobalVector("_RerunGazeOrigin", gaze.origin);
            Shader.SetGlobalVector("_RerunGazeDirection", gaze.direction);
            Shader.SetGlobalFloat("_RerunGazeRadius", presenter.theme.gazeSpotRadius);
            Shader.SetGlobalFloat("_RerunGazeGain", presenter.theme.gazeSpotBrightness);
            var manipulator = presenter.Manipulator;
            manipulator?.SetGazeTarget(gaze, gazeReady && manipulator.WorkspaceRaycast(gaze, out var workspaceDistance) && NearestUiDistance(gaze) > workspaceDistance);

            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(item => item.running);
            var left = ReadHandDevice(subsystem == null ? default : subsystem.leftHand, handButtons[0].Held);
            var right = ReadHandDevice(subsystem == null ? default : subsystem.rightHand, handButtons[1].Held);
            var leftController = ReadControllerDevice(XRNode.LeftHand, trackedControllers[0].DeviceId, controllerButtons[0].Held);
            var rightController = ReadControllerDevice(XRNode.RightHand, trackedControllers[1].DeviceId, controllerButtons[1].Held);
            if (RunTrackedInput(left, right, leftController, rightController, gazeReady, gaze, Time.realtimeSinceStartupAsDouble)) return;

            if (Mouse.current != null)
            {
                Submit(presenter.Timeline, presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()), Mouse.current.leftButton.isPressed, 4);
                return;
            }

            if (gazeReady)
            {
                if (!requireInputRelease) Submit(presenter.Timeline, gaze, false, 3);
                ShowAim(gaze, true, false);
                return;
            }

            if (!requireInputRelease) ClearPointerHover();
        }

        bool requireInputRelease;
        public bool WaitingForInputRelease => requireInputRelease;
        public void RequireInputRelease()
        {
            requireInputRelease = true;
            FenceCurrentGesture();
            CancelCapturedInput();
        }
        public void CancelCapturedInput()
        {
            dispatchGeneration++;
            FenceCurrentGesture();
            ResetTrackedGesture();
            if (presenter != null) ReleaseAll(true);
            previousHeld = LastHeld = false;
            lastReceiverHover = default;
            aimFrame = touchFrame = null;
            touchArmed = touchRetreat = false;
            HidePointerFeedback();
        }
        void ReleaseAll(bool cancel = false) { pinPressed=false;CancelSphereCapture();presenter?.Onboarding?.CancelPreviewInteraction(); GetComponent<WorkspaceOverview>()?.Release();windowGrab?.Release();windowGrab=null;presenter.Manipulator?.EndPointerWorkspaceGrab(); EndPointerGrab(); foreach(var audio in presenter.AudioPanels)audio.Release(); presenter.Teleop?.Release();presenter.LinkPanel?.Release(); presenter.ConnectionWizard?.Release();presenter.NavigationMenu?.Release();foreach(var map in presenter.GeoPanels)map.Release(); foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))p.Release(); foreach(var table in presenter.TablePanels)table.Release(); foreach(var graph in presenter.GraphPanels)graph.Release(); tap.Cancel();presenter.CancelPickInput();presenter.SelectionPanel?.Release(); if(cancel){presenter.Timeline?.CancelGesture();GetComponent<WristTimeline>()?.Panel?.CancelGesture();}else{presenter.Timeline?.Release();GetComponent<WristTimeline>()?.Panel?.Release();} foreach (var plot in presenter.PlotPanels) plot.Release(); foreach(var text in presenter.TextPanels)text.Release(); foreach(var tensor in presenter.TensorPanels){if(cancel)tensor.CancelGesture();else tensor.Release();} presenter.WorkspacePanels?.Release(); presenter.images?.Release(); presenter.depthPanels?.Release(); presenter.videos?.Release(); presenter.RecordedCanvases?.Release(); }
        void OnDisable()
        {
            if (previousHeld || spherePressed || requireInputRelease || trackedMode != TrackedMode.None || mapGesture != null)
                InterruptInput();
            else
            {
                FenceTrackedInput();
                CancelCapturedInput();
                Shader.SetGlobalFloat("_RerunGazeValid", 0);
            }
        }
        Vector3 ToWorld(Vector3 value) => presenter.view.transform.parent!=null?presenter.view.transform.parent.TransformPoint(value):value;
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
                if(device.usages.Contains(preferredHandSide == 0 ?UnityEngine.InputSystem.CommonUsages.LeftHand:UnityEngine.InputSystem.CommonUsages.RightHand))return true;
            }
            return found;
        }
        public void SubmitRay(Ray ray, bool held, int source = 4,double? sampledSeconds=null)
        {
            if (presenter!=null) Submit(presenter.Timeline,ray,held,source,sampledSeconds);
        }
        public float NearestUiDistance(Ray ray)
        {
            var wrist=GetComponent<WristTimeline>()?.Panel;
            float result=float.PositiveInfinity;if(presenter.AssistantNarrator?.Raycast(ray,out var narratorDistance)==true)result=narratorDistance;var overview=GetComponent<WorkspaceOverview>();if(overview!=null&&overview.RaycastDistance(ray,out var overviewDistance))result=overviewDistance;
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
            return result;
        }
        void Submit(TimelinePanel panel, Ray ray, bool held, int source,double? sampledSeconds=null)
        {
            int generation = dispatchGeneration;
            SubmitCore(ray, held, source, sampledSeconds);
            if (generation != dispatchGeneration) previousHeld = LastHeld = false;
        }

        void SubmitCore(Ray ray, bool held, int source, double? sampledSeconds)
        {
            LastRay = ray;
            LastRayTime = Time.realtimeSinceStartupAsDouble;
            LastHeld = held;
            LastSource = source;
            if (source != previousSource)
            {
                if (previousHeld || spherePressed)
                {
                    ReleaseAll(true);
                    requireInputRelease = true;
                }
                previousHeld = false;
                previousSource = source;
            }
            if (requireInputRelease)
            {
                if (held) { previousHeld = true; return; }
                requireInputRelease = previousHeld = false;
            }
            if (TryRouteCaptured(ray, held, source, sampledSeconds))
            {
                previousHeld = held;
                return;
            }

            UiHit hit;
            if (publishingTrackedInput) hit = publishedHit;
            else TryUiHit(ray, out hit);
            float distance = hit.Target != null ? hit.Distance : float.PositiveInfinity;
            if (!previousHeld && !hit.SameReceiver(lastReceiverHover)) ClearReceiverHover();
            lastReceiverHover = hit;
            bool pressed = held && !previousHeld;
            if (pressed && hit.Target != null && ButtonActivationGuard.Blocks(ray, distance))
            {
                RequireInputRelease();
                return;
            }
            UpdateRoutedHover(ray, held, distance);

            if (hit.Target is FeatureAnnotation pin)
            {
                if (pressed)
                {
                    pinPressed = true;
                    presenter.AssistantNarrator?.UserInteraction();
                    pin.ActivatePin();
                    UiSound.Play();
                }
                LastTargetKind = 28;
                previousHeld = held;
                return;
            }
            double now = sampledSeconds ?? Time.realtimeSinceStartupAsDouble;
            if (hit.Target is NarratorCoordinator && RouteSphere(ray, held, now))
            {
                LastTargetKind = 27;
                previousHeld = held;
                return;
            }
            presenter.AssistantNarrator?.SetSphereHover(false);
            if (pressed && presenter.Onboarding?.Running != true) presenter.AssistantNarrator?.UserInteraction();

            if (hit.Target is AppNavigationPanel navigation)
            {
                if (pressed) ReleaseAll();
                presenter.ClearPointHover();
                LastTargetKind = AppNavigationPanel.PointerKind;
                navigation.Pointer(ray, pressed, held);
                previousHeld = held;
                return;
            }
            presenter.NavigationMenu?.Release();
            if (presenter.Onboarding?.Route(ray, held, source) == true) { previousHeld = held; return; }
            if (held && presenter.Onboarding?.AllowsActivation(ray) == false)
            {
                previousHeld = true;
                presenter.ClearPointHover();
                return;
            }

            var workspace = presenter.Manipulator;
            if (workspace != null)
                workspace.mapBase?.PointerHover(workspace.WorkspaceRaycast(ray, out var discDistance) && distance > discDistance ? ray : default);
            if (!held) ScrollAt(ray, source);
            if (pressed && hit.Actionable) UiSound.Play();
            bool routed = RouteUi(hit, ray, pressed, held);
            if (routed)
            {
                presenter.ClearPointHover();
                tap.Cancel();
            }
            else
            {
                if (!held) presenter.UpdatePointHover(ray);
                else presenter.ClearPointHover();
                if (source == 4 && Mouse.current != null)
                    workspace?.ScaleWorkspaceAtRay(ray, Mouse.current.scroll.ReadValue().y * .0015f);
                if (pressed && (source == 1 || source == 4) && workspace?.BeginPointerWorkspaceGrab(ray, source) == true)
                {
                    tap.Begin(now, source, ray.origin.x, ray.origin.y, ray.origin.z);
                    LastTargetKind = 23;
                }
                else if (pressed) tap.Begin(now, source, ray.origin.x, ray.origin.y, ray.origin.z);
                else if (held) tap.Move(now, source, ray.origin.x, ray.origin.y, ray.origin.z);
                else if (previousHeld && tap.Release(now, source, ray.origin.x, ray.origin.y, ray.origin.z))
                    presenter.RequestScenePick(ray);
            }
            previousHeld = held;
        }

        UiHit lastReceiverHover;
        void ClearReceiverHover()
        {
            var hit = lastReceiverHover;
            lastReceiverHover = default;
            if (hit.Target != null) RouteUi(hit, default, false, false);
        }

        void UpdateRoutedHover(Ray ray, bool held, float distance)
        {
            ControlHover.UpdateAll(ray, held, distance);
            PanelWindowController.UpdateHover(ray, distance);
        }

        void ScrollAt(Ray ray, int source)
        {
            if (Time.unscaledTime < nextEntityScroll) return;
            float scroll = source == 4 && Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0;
            if (source == 1 && WorkingController(out var controller) && Mathf.Abs(controller.ScrollAxis) > .6f)
                scroll = controller.ScrollAxis;
            if (Mathf.Abs(scroll) <= .01f) return;
            int direction = scroll > 0 ? -1 : 1;
            if (presenter.WorkspacePanels?.ScrollAt(ray, direction) != true &&
                !presenter.TextPanels.Any(panel => panel.ScrollAt(ray, direction)) &&
                GetComponent<WorkspaceOverview>()?.ScrollAt(ray, direction) != true) return;
            presenter.AssistantNarrator?.UserInteraction();
            nextEntityScroll = Time.unscaledTime + .12f;
        }

        bool RouteUi(UiHit hit, Ray ray, bool pressed, bool held)
        {
            LastTargetKind = 0;
            switch (hit.Target)
            {
                case WorkspaceOverview overview:
                    LastTargetKind = 25; overview.Pointer(ray, pressed, held); break;
                case PanelWindowController window:
                    if (pressed) { presenter.Manipulator?.Release(); ReleaseAll(); }
                    LastTargetKind = 24;
                    window.Pointer(ray, pressed, held);
                    if (window.Captured) windowGrab = window;
                    break;
                case ConnectWizard wizard:
                    if (pressed) { presenter.Manipulator?.Release(); ReleaseAll(); }
                    LastTargetKind = 20; wizard.Pointer(ray, pressed, held); break;
                case PanelGrabAnchor title:
                    if (pressed)
                    {
                        presenter.Manipulator?.Release();
                        ReleaseAll();
                        pointerGrab = title;
                        title.BeginGrab(ray, hit.Distance);
                    }
                    LastTargetKind = 22; break;
                case TimelinePanel timeline:
                    LastTargetKind = 1; timeline.Pointer(ray, pressed, held); break;
                case SeriesPanelRenderer plot:
                    LastTargetKind = 2; plot.Pointer(ray, pressed, held); break;
                case ReplayWorkspacePanels panels:
                    LastTargetKind = 3; panels.Pointer(ray, pressed, held); break;
                case ImagePanelRenderer images:
                    LastTargetKind = 4; images.Pointer(ray, pressed, held); break;
                case DepthPanelRenderer depth:
                    LastTargetKind = 5; depth.Pointer(ray, pressed, held); break;
                case VideoPanelRenderer video:
                    LastTargetKind = 6; video.Pointer(ray, pressed, held); break;
                case RecordedTextPanelRenderer text:
                    LastTargetKind = 7; text.Pointer(ray, pressed, held); break;
                case RecordedCanvasRenderer canvas:
                    LastTargetKind = 8; canvas.Pointer(ray, pressed, held); break;
                case TensorPanelRenderer tensor:
                    LastTargetKind = 9; tensor.Pointer(ray, pressed, held); break;
                case GraphPanelRenderer graph:
                    LastTargetKind = 10; graph.Pointer(ray, pressed, held); break;
                case SelectionPanelRenderer selection:
                    LastTargetKind = 11; selection.Pointer(ray, pressed, held); break;
                case TeleopPad teleop:
                    LastTargetKind = 12; teleop.Pointer(ray, pressed, held); break;
                case SpatialViewPresentation spatial:
                    if (hit.Frame == null) { LastTargetKind = 13; return false; }
                    LastTargetKind = 20; spatial.LookPointer(ray, pressed); break;
                case TablePanelRenderer table:
                    LastTargetKind = 14; table.Pointer(ray, pressed, held); break;
                case AudioPanelRenderer audio:
                    LastTargetKind = 15; audio.Pointer(ray, pressed, held); break;
                case CategoricalPanelRenderer category:
                    LastTargetKind = presenter.StatePanels.Contains(category) ? 16 : 17;
                    category.Pointer(ray, pressed, held); break;
                case GeoMapPanelRenderer map:
                    LastTargetKind = 18; map.Pointer(ray, pressed, held); break;
                case PlaybackLinkPanel link:
                    LastTargetKind = 19; link.Pointer(ray, pressed, held); break;
                default:
                    return false;
            }
            return true;
        }
    }
}
