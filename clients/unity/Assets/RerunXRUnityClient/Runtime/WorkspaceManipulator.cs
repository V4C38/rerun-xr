using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    /// <summary>Local controller and hand manipulation. Tracking loss releases immediately.</summary>
    public sealed class WorkspaceManipulator : MonoBehaviour
    {
        public WorkspacePresenter presenter;
        public MotionSystem motion;
        public Camera view;
        readonly List<XRHandSubsystem> hands = new List<XRHandSubsystem>();
        bool wasToggle, one, two;
        Vector3 anchor, rootStart, pairStart;
        float scaleStart, yawStart;
        void Update()
        {
            var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand); var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            left.TryGetFeatureValue(CommonUsages.primaryButton, out var toggle);
            left.TryGetFeatureValue(CommonUsages.gripButton, out var gripL); right.TryGetFeatureValue(CommonUsages.gripButton, out var gripR);
            var trackedL = left.TryGetFeatureValue(CommonUsages.devicePosition, out var l);
            var trackedR = right.TryGetFeatureValue(CommonUsages.devicePosition, out var r);
            right.TryGetFeatureValue(CommonUsages.primary2DAxis, out var stick);
            if (Mathf.Abs(stick.x) > .7f) presenter.Scrub(stick.x > 0 ? 1 : -1);
            SubsystemManager.GetSubsystems(hands);
            var subsystem = hands.Find(h => h.running);
            if (subsystem != null)
            {
                if (Pinch(subsystem.leftHand, out var p, out var pinch)) { l = p; trackedL = true; gripL = pinch && Vector3.Distance(ToWorld(p), motion.targetPosition) < .65f; }
                if (Pinch(subsystem.rightHand, out p, out pinch)) { r = p; trackedR = true; gripR = pinch && Vector3.Distance(ToWorld(p), motion.targetPosition) < .65f; }
                if (subsystem.leftHand.isTracked && subsystem.rightHand.isTracked &&
                    subsystem.leftHand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) &&
                    subsystem.leftHand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm) &&
                    subsystem.rightHand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var tip))
                {
                    var facing = Vector3.Dot(ToWorld(wrist.position) - view.transform.position, view.transform.parent.TransformDirection(palm.rotation * Vector3.up)) < -.1f;
                    toggle |= facing && Vector3.Distance(wrist.position, tip.position) < .03f;
                }
            }
            if (toggle && !wasToggle) presenter.Toggle(); wasToggle = toggle;
            gripL &= trackedL; gripR &= trackedR;
            var both = gripL && gripR;
            var grabbed = (gripL || gripR) && presenter.Ready && motion.requested && !(presenter.Timeline?.Captured ?? false) && !(presenter.WorkspacePanels?.Captured ?? false) && !(presenter.images?.Captured ?? false) && !System.Linq.Enumerable.Any(presenter.PlotPanels, p => p.Captured);
            if (!grabbed) { one = two = motion.manipulating = false; return; }
            l = ToWorld(l); r = ToWorld(r); var center = both ? (l + r) * .5f : (gripL ? l : r);
            if (!one || two != both)
            {
                anchor = center; rootStart = motion.targetPosition; pairStart = r - l; scaleStart = motion.targetScale; yawStart = motion.targetYaw;
            }
            motion.targetPosition = rootStart + center - anchor;
            if (both && pairStart.magnitude > .05f)
            {
                var ratio = Vector3.Distance(l, r) / pairStart.magnitude;
                motion.targetScale = Mathf.Clamp(scaleStart * ratio, .005f, 1);
                var yaw = Vector3.SignedAngle(Vector3.ProjectOnPlane(pairStart, Vector3.up), Vector3.ProjectOnPlane(r - l, Vector3.up), Vector3.up);
                motion.targetYaw = yawStart + yaw;
                motion.targetPosition = center + Quaternion.Euler(0, yaw, 0) * (rootStart - anchor) * (motion.targetScale / scaleStart);
            }
            one = true; two = both; motion.manipulating = true;
        }
        Vector3 ToWorld(Vector3 p) => view.transform.parent.TransformPoint(p);
        static bool Pinch(XRHand hand, out Vector3 position, out bool pinched)
        {
            position = default; pinched = false;
            if (!hand.isTracked || !hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index) || !hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb)) return false;
            position = (index.position + thumb.position) * .5f; pinched = Vector3.Distance(index.position, thumb.position) < .025f; return true;
        }
    }
}
