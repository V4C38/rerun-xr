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
        double providerSampleTime;
        XRHandSubsystem.UpdateType providerPhase;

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
#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
            BeginAlignmentObservation();
#endif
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
            providerSampleTime=Time.realtimeSinceStartupAsDouble;providerPhase=type;
            // Consume the provider's late sample in its own callback. An unrelated
            // onBeforeRender subscriber can run before the XR provider callback.
            if(type==XRHandSubsystem.UpdateType.BeforeRender)RefreshTrackingVisibility();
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
#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
            ObserveAlignment(now);
#endif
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

#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
        System.IO.StreamWriter alignmentLog;
        double alignmentDeadline,alignmentNext;
        bool alignmentMarkers;
        readonly List<GameObject> diagnosticMarkers=new();
        Material rawMarkerMaterial,renderedMarkerMaterial;
        void BeginAlignmentObservation()
        {
            using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_observe_hand_alignment",false))return;
            alignmentMarkers=intent.Call<bool>("getBooleanExtra","rerun_xr_hand_alignment_markers",false);
            alignmentDeadline=Time.realtimeSinceStartupAsDouble+90;alignmentNext=0;
            try{alignmentLog=new System.IO.StreamWriter(System.IO.Path.Combine(Application.persistentDataPath,"hand-alignment.jsonl"),false);alignmentLog.AutoFlush=true;}catch(System.IO.IOException){Debug.LogWarning("RERUN_XR_HAND_ALIGNMENT_LOG_UNAVAILABLE");}
            if(alignmentMarkers){
                rawMarkerMaterial=new Material(Resources.Load<Shader>("InteractionPointer"));rawMarkerMaterial.color=Color.green;
                renderedMarkerMaterial=new Material(Resources.Load<Shader>("InteractionPointer"));renderedMarkerMaterial.color=Color.magenta;
            }
        }
        void ObserveAlignment(double now)
        {
            if(alignmentLog==null&&rawMarkerMaterial==null)return;
            if(now>alignmentDeadline){EndAlignmentObservation();return;}
            if(now<alignmentNext)return;alignmentNext=now+1.0/15;
            var evidence=AlignmentDiagnostics();evidence["scope"]="Opt-in raw/provider versus rendered anatomy observation; no physical alignment acceptance";
            evidence["physical_alignment_accepted"]=false;
            try{alignmentLog?.WriteLine(evidence.ToString(Newtonsoft.Json.Formatting.None));}catch(System.IO.IOException){alignmentLog?.Dispose();alignmentLog=null;}
            if(!alignmentMarkers)return;int marker=0;
            foreach(var side in new[]{"left","right"}){
                bool visible=(float)evidence[side]["opacity"]>.001f;var landmarks=evidence[side]["landmarks"];
                foreach(int bone in new[]{0,1,7,3,6,9,12,15})foreach(bool raw in new[]{true,false}){
                    bool child=bone==3||bone==6||bone==9||bone==12||bone==15;
                    string field=raw?(child?"raw_child_world":"raw_world"):(child?"rendered_child_world":"rendered_world");var point=landmarks[bone][field];
                    if(marker==diagnosticMarkers.Count){var node=GameObject.CreatePrimitive(PrimitiveType.Sphere);node.name="Development hand alignment landmark";Destroy(node.GetComponent<Collider>());node.GetComponent<Renderer>().sharedMaterial=raw?rawMarkerMaterial:renderedMarkerMaterial;diagnosticMarkers.Add(node);}
                    var sphere=diagnosticMarkers[marker++];sphere.SetActive(visible);sphere.transform.position=new Vector3((float)point[0],(float)point[1],(float)point[2]);sphere.transform.localScale=Vector3.one*(raw?.004f:.0025f);
                }
            }
        }
        void EndAlignmentObservation(){alignmentLog?.Dispose();alignmentLog=null;foreach(var marker in diagnosticMarkers)if(marker!=null)Destroy(marker);diagnosticMarkers.Clear();if(rawMarkerMaterial!=null)Destroy(rawMarkerMaterial);if(renderedMarkerMaterial!=null)Destroy(renderedMarkerMaterial);rawMarkerMaterial=renderedMarkerMaterial=null;}
#endif
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        /// <summary>On-demand development evidence; never changes tracking/input.</summary>
        public Newtonsoft.Json.Linq.JObject AlignmentDiagnostics()
        {
            var report=new Newtonsoft.Json.Linq.JObject{["captured_at"]=Time.realtimeSinceStartupAsDouble,["provider_sample_at"]=providerSampleTime,["provider_phase"]=providerPhase.ToString(),["left_revision"]=leftRevision,["left_applied_revision"]=appliedLeftRevision,["right_revision"]=rightRevision,["right_applied_revision"]=appliedRightRevision};
            if(leftRig!=null)report["left"]=leftRig.AlignmentDiagnostics();
            if(rightRig!=null)report["right"]=rightRig.AlignmentDiagnostics();
            return report;
        }
#endif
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
#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
            EndAlignmentObservation();
#endif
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
