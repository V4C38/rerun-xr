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
        bool previousHeld;
        Ray stableRay,capturedAim;
        Vector3 capturedHandOrigin,currentHandPosition;
        bool haveStableRay;
        bool eyePermissionRequested;
        public bool UseHandRays;
        public string InputStatus {get;private set;}="Checking tracking";
        bool activeLeft,stableWasLeft;
        LineRenderer aimLine;
        GameObject aimCursor;
        void ShowAim(Ray ray,bool gaze,bool held)
        {
            if(aimLine==null){var go=new GameObject("Interaction ray");go.transform.SetParent(transform,false);aimLine=go.AddComponent<LineRenderer>();aimLine.material=new Material(Shader.Find("Universal Render Pipeline/Unlit"));aimLine.positionCount=2;aimLine.startWidth=.0005f;aimLine.endWidth=.0002f;aimCursor=GameObject.CreatePrimitive(PrimitiveType.Sphere);Destroy(aimCursor.GetComponent<Collider>());aimCursor.name="Interaction cursor";aimCursor.transform.SetParent(transform,false);aimCursor.transform.localScale=Vector3.one*.008f;aimCursor.GetComponent<Renderer>().material=aimLine.material;}
            float distance=NearestUiDistance(ray);bool hit=!float.IsPositiveInfinity(distance);distance=hit?distance:2;
            var color=held?Color.white:hit?new Color(.3f,.85f,1):new Color(.6f,.7f,.8f);
            aimLine.material.color=color;aimLine.enabled=!gaze;aimLine.SetPosition(0,ray.origin);aimLine.SetPosition(1,ray.GetPoint(distance));aimCursor.SetActive(gaze||hit);aimCursor.transform.position=ray.GetPoint(distance);
        }
        readonly OneEuroVector3 gazeFilter=new OneEuroVector3();
        Vector3 gazeCandidate;double gazeCandidateSince;bool gazeAccepted;
        bool EyeRay(out Ray ray)
        {
            ray=default;if(UseHandRays){InputStatus="Hand rays";return false;}
#if UNITY_ANDROID && !UNITY_EDITOR
            const string permission="com.picovr.permission.EYE_TRACKING";
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission))
            {InputStatus="Eye permission required · hand rays active";if(!eyePermissionRequested){eyePermissionRequested=true;UnityEngine.Android.Permission.RequestUserPermission(permission);}return false;}
#endif
            var devices=new List<UnityEngine.XR.InputDevice>();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.EyeTracking,devices);
            foreach(var device in devices)
            {
                if(device.TryGetFeatureValue(CommonUsages.isTracked,out var tracked)&&tracked&&device.TryGetFeatureValue(new InputFeatureUsage<Vector3>("gazePosition"),out var position)&&device.TryGetFeatureValue(new InputFeatureUsage<Quaternion>("gazeRotation"),out var rotation))
                {
                    var direction=presenter.view.transform.parent.TransformDirection(rotation*Vector3.forward);
                    if(float.IsNaN(position.sqrMagnitude)||float.IsInfinity(position.sqrMagnitude)||Quaternion.Dot(rotation,rotation)<.8f||Quaternion.Dot(rotation,rotation)>1.2f||float.IsNaN(direction.sqrMagnitude)||float.IsInfinity(direction.sqrMagnitude)||Vector3.Distance(ToWorld(position),presenter.view.transform.position)>.25f||direction.sqrMagnitude<.9f||Vector3.Angle(direction,presenter.view.transform.forward)>75){gazeAccepted=false;gazeFilter.Reset();continue;}
                    var now=Time.realtimeSinceStartupAsDouble;
                    if(!gazeAccepted||Vector3.Angle(gazeCandidate,direction)>12){gazeCandidate=direction;gazeCandidateSince=now;gazeAccepted=true;InputStatus="Stabilizing eyes";continue;}
                    gazeCandidate=direction;if(now-gazeCandidateSince<.08)continue;
                    direction=gazeFilter.Filter(direction,now,2,.15f,1).normalized;
                    InputStatus="Eyes + pinch";ray=new Ray(ToWorld(position),direction);return true;
                }
            }
            InputStatus="Eyes unavailable · hand rays active";return false;
        }
        void SubmitHand(TimelinePanel panel,Ray ray,bool held,int source,bool allowGaze=true)
        {
            var handOrigin=currentHandPosition;
            var eye=default(Ray);bool gaze=allowGaze&&EyeRay(out eye);if(gaze)ray=eye;
            if(!previousHeld&&held){capturedHandOrigin=handOrigin;capturedAim=haveStableRay&&(gaze||stableWasLeft==activeLeft)?stableRay:ray;}
            if(held)
            {
                ray=capturedAim;
                if(PanelDragActive||(presenter.Timeline?.Captured??false)||(presenter.Manipulator?.PointerWorkspaceCaptured??false))ray.origin+=handOrigin-capturedHandOrigin;
            }
            else {stableRay=ray;haveStableRay=true;stableWasLeft=activeLeft;}
            if(Application.isPlaying)ShowAim(ray,gaze,held);Submit(panel,ray,held,source);
        }
        int previousSource;
        PanelGrabAnchor pointerGrab;
        PanelWindowController windowGrab;
        public bool PanelDragActive=>(pointerGrab!=null&&pointerGrab.Grabbed)||(windowGrab?.Captured??false);
        void EndPointerGrab(){if(pointerGrab!=null)pointerGrab.EndGrab();pointerGrab=null;}
        void Start(){if(GetComponent<TrackedHandPresentation>()==null)gameObject.AddComponent<TrackedHandPresentation>();}
        void Update()
        {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
            if(UiReviewProbe.Active){if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);return;}
#endif
            var panel = presenter.Timeline;
            if (presenter.view==null) { ReleaseAll(); previousHeld = false; return; }
            if(panel!=null&&panel.Interactive&&!PanelDragActive&&!(presenter.Manipulator?.PointerWorkspaceCaptured??false)&&TwoRayGesture()){previousHeld=false;return;}
            var controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if ((controller.characteristics & InputDeviceCharacteristics.Controller) != 0 && (controller.characteristics & InputDeviceCharacteristics.HandTracking)==0 &&
                controller.TryGetFeatureValue(CommonUsages.isTracked, out var tracked) && tracked &&
                controller.TryGetFeatureValue(CommonUsages.devicePosition, out var position) &&
                controller.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation))
            {
                ReadAimPose(controller, ref position, ref rotation);
                controller.TryGetFeatureValue(CommonUsages.triggerButton, out var held);
                var controllerRay=new Ray(ToWorld(position), presenter.view.transform.parent.TransformDirection(rotation * Vector3.forward));ShowAim(controllerRay,false,held);Submit(panel,controllerRay,held,1);return;
            }
            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(h => h.running);
            bool Pinching(XRHand hand)=>hand.isTracked&&hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var i)&&hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var t)&&Vector3.Distance(i.position,t.position)<.022f;
            bool NearCandidate(XRHand hand){if(!hand.isTracked||!hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var pose))return false;var point=ToWorld(pose.position);return NearestUiDistance(new Ray(point-presenter.view.transform.forward*.03f,presenter.view.transform.forward))<.05f;}
            if(!previousHeld)activeLeft=subsystem!=null&&(!subsystem.rightHand.isTracked||NearCandidate(subsystem.leftHand)&&!NearCandidate(subsystem.rightHand)||Pinching(subsystem.leftHand)&&!Pinching(subsystem.rightHand));
            var selectedHand=subsystem==null?default:activeLeft?subsystem.leftHand:subsystem.rightHand;
            if (subsystem != null && selectedHand.isTracked &&
                selectedHand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index) &&
                selectedHand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb) &&
                selectedHand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm))
            {
                var tip = ToWorld(index.position);currentHandPosition=tip;
                if(PanelDragActive){SubmitHand(panel,new Ray(tip,presenter.view.transform.forward),Vector3.Distance(index.position,thumb.position)<.04f,previousSource);return;}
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
                if (!float.IsPositiveInfinity(nearest)){
                    if(PanelWindowController.TryHit(nearRay,out _,out _))SubmitHand(panel,nearRay,Vector3.Distance(index.position,thumb.position)<(previousHeld ? .04f : .022f),3,false);
                    else{ShowAim(nearRay,true,nearest<=.003f);Submit(panel,nearRay,nearest<=(previousHeld ? .006f : .003f),2);}
                }
                else
                {
                    var direction = presenter.view.transform.parent.TransformDirection(index.position - palm.position).normalized;
                    var aim=InputDevices.GetDeviceAtXRNode(activeLeft?XRNode.LeftHand:XRNode.RightHand);
                    if(aim.TryGetFeatureValue(new InputFeatureUsage<Vector3>("PointerPosition"),out var aimPosition)&&aim.TryGetFeatureValue(new InputFeatureUsage<Quaternion>("PointerRotation"),out var aimRotation)){tip=ToWorld(aimPosition);direction=presenter.view.transform.parent.TransformDirection(aimRotation*Vector3.forward);}
                    SubmitHand(panel, new Ray(tip, direction), Vector3.Distance(index.position, thumb.position) < (previousHeld ? .032f : .022f), 3);
                }
                return;
            }
            if(EyeRay(out var gazeOnly)){ShowAim(gazeOnly,true,false);Submit(panel,gazeOnly,false,3);return;}
            if (Mouse.current != null)
            {
                Submit(panel, presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()), Mouse.current.leftButton.isPressed, 4); return;
            }
            if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false);ReleaseAll(); previousHeld = false;
        }
        bool TwoRayGesture(){
            bool Controller(XRNode node,out Ray ray,out bool held){ray=default;held=false;var device=InputDevices.GetDeviceAtXRNode(node);if((device.characteristics&InputDeviceCharacteristics.Controller)==0||!device.TryGetFeatureValue(CommonUsages.isTracked,out var tracked)||!tracked||!device.TryGetFeatureValue(CommonUsages.devicePosition,out var position)||!device.TryGetFeatureValue(CommonUsages.deviceRotation,out var rotation))return false;ReadAimPose(device,ref position,ref rotation);device.TryGetFeatureValue(CommonUsages.triggerButton,out held);ray=new Ray(ToWorld(position),presenter.view.transform.parent.TransformDirection(rotation*Vector3.forward));return true;}
            if(Controller(XRNode.LeftHand,out var left,out var leftHeld)&&Controller(XRNode.RightHand,out var right,out var rightHeld)&&leftHeld&&rightHeld)return presenter.SubmitMapGesture(left,right,true);
            SubsystemManager.GetSubsystems(hands);var subsystem=hands.Find(h=>h.running);
            bool Hand(XRHand hand,out Ray ray){ray=default;if(!hand.isTracked||!hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var tip)||!hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb)||!hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm)||Vector3.Distance(tip.position,thumb.position)>=.025f)return false;ray=new Ray(ToWorld(tip.position),presenter.view.transform.parent.TransformDirection(tip.position-palm.position).normalized);return true;}
            if(subsystem!=null&&Hand(subsystem.leftHand,out left)&&Hand(subsystem.rightHand,out right))return presenter.SubmitMapGesture(left,right,true);presenter.SubmitMapGesture(default,default,false);return false;
        }
        bool requireInputRelease;
        public bool WaitingForInputRelease => requireInputRelease;
        public void RequireInputRelease(){requireInputRelease=true;CancelCapturedInput();}
        public void CancelCapturedInput(){if(presenter!=null)ReleaseAll();previousHeld=false;haveStableRay=false;}
        void ReleaseAll() { windowGrab?.Release();windowGrab=null;presenter.Manipulator?.EndPointerWorkspaceGrab(); EndPointerGrab(); foreach(var audio in presenter.AudioPanels)audio.Release(); presenter.Teleop?.Release();presenter.LinkPanel?.Release(); presenter.ConnectionWizard?.Release();presenter.NavigationMenu?.Release();foreach(var map in presenter.GeoPanels)map.Release(); foreach(var p in presenter.StatePanels.Cast<CategoricalPanelRenderer>().Concat(presenter.BarPanels))p.Release(); foreach(var table in presenter.TablePanels)table.Release(); foreach(var graph in presenter.GraphPanels)graph.Release(); tap.Cancel();presenter.CancelPickInput();presenter.SelectionPanel?.Release(); presenter.Timeline?.Release(); foreach (var plot in presenter.PlotPanels) plot.Release(); foreach(var text in presenter.TextPanels)text.Release(); foreach(var tensor in presenter.TensorPanels)tensor.Release(); presenter.WorkspacePanels?.Release(); presenter.images?.Release(); presenter.depthPanels?.Release(); presenter.videos?.Release(); presenter.RecordedCanvases?.Release(); }
        void OnDisable() { if(aimLine!=null)aimLine.enabled=false;if(aimCursor!=null)aimCursor.SetActive(false); if (presenter != null) ReleaseAll(); previousHeld = false; }
        Vector3 ToWorld(Vector3 value) => presenter.view.transform.parent.TransformPoint(value);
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
        public bool LastHeld { get; private set; }
        public int LastSource { get; private set; }
        public void SubmitRay(Ray ray, bool held, int source = 4)
        {
            if (presenter!=null) Submit(presenter.Timeline,ray,held,source);
        }
        public float NearestUiDistance(Ray ray)
        {
            float result=float.PositiveInfinity;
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
        void Submit(TimelinePanel panel, Ray ray, bool held, int source)
        {
            LastRay=ray;LastHeld=held;LastSource=source;PanelWindowController.UpdateHover(ray,NearestUiDistance(ray));
            if(requireInputRelease){previousHeld=held;if(!held){requireInputRelease=false;previousHeld=false;}return;}
            if (source != previousSource) { ReleaseAll(); previousHeld = false; previousSource = source; }
            var pressed = held && !previousHeld;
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
            if(navigation?.Interactive==true&&(navigation.Captured||navigation.RaycastDistance(ray,out _)))
            {
                if(pressed)ReleaseAll();
                presenter.ClearPointHover();LastTargetKind=AppNavigationPanel.PointerKind;
                navigation.Pointer(ray,pressed,held);previousHeld=held;return;
            }
            navigation?.Release();
            float nearestUi=NearestUiDistance(ray);
            if(PanelWindowController.TryHit(ray,out var window,out var windowHit)&&windowHit<=nearestUi+.0001f)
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
            if (held && previousHeld)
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
                if (panel!=null && panel.Interactive && new Plane(panel.transform.forward,panel.transform.position).Raycast(ray,out var distance) && distance>=0 && distance<=5 && TimelinePanel.PanelRect.Contains((Vector2)panel.transform.InverseTransformPoint(ray.GetPoint(distance)))) {kind=1;nearest=distance;}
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
            if((kind==0||kind==13)&&pressed&&(source==1||source==4)&&presenter.Manipulator?.BeginPointerWorkspaceGrab(ray,source)==true)
            {tap.Begin(Time.realtimeSinceStartupAsDouble,source,ray.origin.x,ray.origin.y,ray.origin.z);presenter.ClearPointHover();LastTargetKind=23;previousHeld=held;return;}
            if(kind==0||kind==13){var pos=ray.origin;double now=Time.realtimeSinceStartupAsDouble;if(pressed)tap.Begin(now,source,pos.x,pos.y,pos.z);else if(held)tap.Move(now,source,pos.x,pos.y,pos.z);else if(previousHeld&&tap.Release(now,source,pos.x,pos.y,pos.z))presenter.RequestScenePick(ray);}else tap.Cancel();
            previousHeld = held;
        }
    }
}
