using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    public sealed class TrackedHandPresentation : MonoBehaviour
    {
        static readonly Dictionary<Camera, TrackedHandPresentation> owners = new();
        readonly List<XRHandSubsystem> systems = new();
        Camera view;
        Material outline;
        TrackedHandRig leftRig, rightRig;
        SkinnedMeshRenderer leftMesh, rightMesh;
        bool focused = true, paused;
        XRHandSubsystem observedSystem;
        ulong leftRevision, rightRevision, appliedLeftRevision, appliedRightRevision;

        internal static bool TryGet(Camera camera, out Material material,
            out SkinnedMeshRenderer left, out SkinnedMeshRenderer right)
        {
            material = null;
            left = right = null;
            if (camera == null || !owners.TryGetValue(camera, out var hand) || !hand.isActiveAndEnabled)
                return false;
            material = hand.outline;
            left = Eligible(camera, hand.leftMesh) ? hand.leftMesh : null;
            right = Eligible(camera, hand.rightMesh) ? hand.rightMesh : null;
            return material != null && (left != null || right != null);
        }

        static bool Eligible(Camera camera, SkinnedMeshRenderer mesh) =>
            mesh != null && mesh.enabled && !mesh.forceRenderingOff && mesh.gameObject.activeInHierarchy &&
            (camera.cullingMask & (1 << mesh.gameObject.layer)) != 0;

        void Start()
        {
            var presenter = GetComponent<WorkspacePresenter>();
            Bind(presenter != null && presenter.view != null ? presenter.view : Camera.main);
        }

        public void Bind(Camera camera)
        {
            if (camera == null) return;
            if (view == camera && leftRig?.Root != null && rightRig?.Root != null)
            {
                owners[view] = this;
                return;
            }
            Release();
            view = camera;
            owners[view] = this;
            outline = Resources.Load<Material>("XRHands/TrackedHandOutline");
            leftRig = CreateRig("Left", out leftMesh);
            rightRig = CreateRig("Right", out rightMesh);
        }

        TrackedHandRig CreateRig(string side, out SkinnedMeshRenderer mesh)
        {
            var model = Resources.Load<TextAsset>("XRHands/AnatomicalHand");
            if (model == null || outline == null)
                throw new System.InvalidOperationException("The tracked hand model and material are required.");
            var rig = new TrackedHandRig(model.bytes, view.transform.parent, side == "Left");
            mesh = rig.Mesh;
            mesh.sharedMaterial = outline;
            mesh.shadowCastingMode = ShadowCastingMode.Off;
            mesh.receiveShadows = false;
            // Skinning must see the XR before-render joint update even for a manually rendered camera.
            mesh.forceMatrixRecalculationPerRender = true;
            mesh.updateWhenOffscreen = true;
            mesh.forceRenderingOff = true;
            return rig;
        }

        void OnEnable()
        {
            focused = Application.isEditor || Application.isFocused;
            Application.onBeforeRender += RefreshTrackingVisibility;
        }

        void OnDisable()
        {
            Application.onBeforeRender -= RefreshTrackingVisibility;
            leftRig?.ResetTracking(); rightRig?.ResetTracking(); Observe(null);
            SetVisible(leftMesh, false);
            SetVisible(rightMesh, false);
        }

        void OnApplicationFocus(bool value)
        {
            focused = Application.isEditor || value;
            RefreshTrackingVisibility();
        }

        void OnApplicationPause(bool value)
        {
            paused = value;
            RefreshTrackingVisibility();
        }

        void Observe(XRHandSubsystem system)
        {
            if (ReferenceEquals(observedSystem, system)) return;
            if (observedSystem != null) observedSystem.updatedHands -= UpdatedHands;
            observedSystem = system; leftRevision = rightRevision = appliedLeftRevision = appliedRightRevision = 0;
            leftRig?.ResetTracking(); rightRig?.ResetTracking();
            if (system != null)
            {
                system.updatedHands += UpdatedHands;
                // The first observation can follow the provider's update in this same frame.
                UpdatedHands(system, system.updateSuccessFlags, XRHandSubsystem.UpdateType.Dynamic);
            }
        }

        void UpdatedHands(XRHandSubsystem system, XRHandSubsystem.UpdateSuccessFlags flags, XRHandSubsystem.UpdateType type)
        {
            if (!ReferenceEquals(system, observedSystem)) return;
            if ((flags & XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints) != 0) leftRevision++;
            if ((flags & XRHandSubsystem.UpdateSuccessFlags.RightHandJoints) != 0) rightRevision++;
        }

        public void RefreshTrackingVisibility()
        {
            var running = focused && !paused && isActiveAndEnabled ? RunningSubsystem() : null;
            Observe(running);
            if (running == null) { SetVisible(leftMesh, false); SetVisible(rightMesh, false); return; }
            double now = Time.realtimeSinceStartupAsDouble;
            bool leftFresh = leftRevision != appliedLeftRevision, rightFresh = rightRevision != appliedRightRevision;
            appliedLeftRevision = leftRevision; appliedRightRevision = rightRevision;
            SetVisible(leftMesh, leftRig?.Root != null && leftMesh != null && leftRig.Apply(running.leftHand, now, leftFresh));
            SetVisible(rightMesh, rightRig?.Root != null && rightMesh != null && rightRig.Apply(running.rightHand, now, rightFresh));
        }

        XRHandSubsystem RunningSubsystem()
        {
            SubsystemManager.GetSubsystems(systems);
            foreach (var system in systems)
                if (system.running) return system;
            return null;
        }

        static void SetVisible(SkinnedMeshRenderer mesh, bool visible)
        {
            if (mesh != null) mesh.forceRenderingOff = !visible;
        }

#if UNITY_EDITOR
        public bool ApplyVerificationSample(XRHand hand, double seconds, bool fresh = true)
        {
            var rig = hand.handedness == Handedness.Left ? leftRig : rightRig;
            var mesh = hand.handedness == Handedness.Left ? leftMesh : rightMesh;
            bool visible = rig.Apply(hand, seconds, fresh); SetVisible(mesh, visible); return visible;
        }
        public float VerificationOpacity(Handedness side) => (side == Handedness.Left ? leftRig : rightRig).Opacity;

        public void RefreshVerificationPose()
        {
            leftRig?.RefreshWristFade();
            rightRig?.RefreshWristFade();
        }

        public Transform SetVerificationPose(Handedness side, bool visible)
        {
            var mesh = side == Handedness.Left ? leftMesh : rightMesh;
            mesh.enabled = visible;
            SetVisible(mesh, visible);
            return (side == Handedness.Left ? leftRig : rightRig).Root;
        }
#endif

        void OnDestroy() => Release();

        void Release()
        {
            Observe(null);
            if (!ReferenceEquals(view, null) && owners.TryGetValue(view, out var owner) && owner == this)
                owners.Remove(view);
            view = null;
            foreach (var rig in new[] { leftRig, rightRig })
            {
                if (rig?.Root == null) continue;
                var root = rig.Root.gameObject;
                var geometry = rig.Mesh != null ? rig.Mesh.sharedMesh : null;
                root.SetActive(false);
                if (geometry != null)
                {
                    if (Application.isPlaying) Destroy(geometry);
                    else DestroyImmediate(geometry);
                }
                if (Application.isPlaying) Destroy(root);
                else DestroyImmediate(root);
            }
            leftRig = rightRig = null;
            leftMesh = rightMesh = null;
        }
    }
}
