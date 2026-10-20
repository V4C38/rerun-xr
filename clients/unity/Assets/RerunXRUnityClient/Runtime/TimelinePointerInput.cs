using System.Collections.Generic;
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
        bool previousHeld;
        int previousSource;
        void Update()
        {
            var panel = presenter.Timeline;
            if (panel == null || !panel.Interactive) { panel?.Release(); previousHeld = false; return; }
            var controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if ((controller.characteristics & InputDeviceCharacteristics.Controller) != 0 &&
                controller.TryGetFeatureValue(CommonUsages.isTracked, out var tracked) && tracked &&
                controller.TryGetFeatureValue(CommonUsages.devicePosition, out var position) &&
                controller.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation))
            {
                controller.TryGetFeatureValue(CommonUsages.triggerButton, out var held);
                Submit(panel, new Ray(ToWorld(position), presenter.view.transform.parent.TransformDirection(rotation * Vector3.forward)), held, 1); return;
            }
            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(h => h.running);
            if (subsystem != null && subsystem.rightHand.isTracked &&
                subsystem.rightHand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index) &&
                subsystem.rightHand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb) &&
                subsystem.rightHand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm))
            {
                var tip = ToWorld(index.position);
                if (panel.NearSurface(tip))
                    Submit(panel, new Ray(tip - panel.transform.forward * .1f, panel.transform.forward), true, 2);
                else
                {
                    var direction = presenter.view.transform.parent.TransformDirection(index.position - palm.position).normalized;
                    Submit(panel, new Ray(tip, direction), Vector3.Distance(index.position, thumb.position) < .025f, 3);
                }
                return;
            }
            if (Mouse.current != null)
            {
                Submit(panel, presenter.view.ScreenPointToRay(Mouse.current.position.ReadValue()), Mouse.current.leftButton.isPressed, 4); return;
            }
            panel.Release(); previousHeld = false;
        }
        Vector3 ToWorld(Vector3 value) => presenter.view.transform.parent.TransformPoint(value);
        void Submit(TimelinePanel panel, Ray ray, bool held, int source)
        {
            if (source != previousSource) { panel.Release(); previousHeld = false; previousSource = source; }
            panel.Pointer(ray, held && !previousHeld, held); previousHeld = held;
        }
    }
}
