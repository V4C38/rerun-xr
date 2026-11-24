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
            if (view == camera)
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
            var model = Resources.Load<GameObject>("XRHands/Ultraleap/GenericHand");
            if (model == null || outline == null)
                throw new System.InvalidOperationException("The tracked hand model and material are required.");
            var rig = new TrackedHandRig(model, view.transform.parent, side == "Right");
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

        public void RefreshTrackingVisibility()
        {
            var running = focused && !paused && isActiveAndEnabled ? RunningSubsystem() : null;
            SetVisible(leftMesh, running != null && leftRig != null && leftRig.Apply(running.leftHand));
            SetVisible(rightMesh, running != null && rightRig != null && rightRig.Apply(running.rightHand));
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
            if (view != null && owners.TryGetValue(view, out var owner) && owner == this)
                owners.Remove(view);
            view = null;
            foreach (var rig in new[] { leftRig, rightRig })
            {
                if (rig == null) continue;
                rig.Root.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(rig.Root.gameObject);
                else DestroyImmediate(rig.Root.gameObject);
            }
            leftRig = rightRig = null;
            leftMesh = rightMesh = null;
        }
    }
}
