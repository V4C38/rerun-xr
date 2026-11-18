using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>Displays the resolved UI hit of the active hand or controller pointer.</summary>
    public sealed class UiPointerReticle : MonoBehaviour
    {
        const float AngularDiameter = .65f;
        const float HandBeamLength = .25f;
        const float ControllerBeamLength = .35f;
        const float BeamStart = .015f;
        static readonly int Tint = Shader.PropertyToID("_Color");
        static readonly Color HoverColor = new Color(.28f, .86f, 1f);
        static readonly List<UiPointerReticle> visible = new List<UiPointerReticle>();

        Camera targetCamera;
        Vector3 hitPoint;
        bool pressed;
        LineRenderer beam;
        Material beamMaterial;
        internal Mesh Mesh { get; private set; }
        internal Material Material { get; private set; }

        public void Show(Camera camera, Ray ray, float hitDistance, bool pressed, bool hand = false)
        {
            if (!isActiveAndEnabled || camera == null || !float.IsFinite(hitDistance) || hitDistance <= 0)
            {
                Hide();
                return;
            }

            EnsureVisuals();
            if (targetCamera == null && !visible.Contains(this)) visible.Add(this);
            targetCamera = camera;
            hitPoint = ray.GetPoint(hitDistance);
            this.pressed = pressed;

            Color color = pressed ? Color.white : HoverColor;
            Material.SetColor(Tint, color);
            beamMaterial.color = color;
            float length = Mathf.Min(hitDistance, hand ? HandBeamLength : ControllerBeamLength);
            beam.enabled = length > BeamStart;
            if (beam.enabled)
            {
                beam.SetPosition(0, ray.GetPoint(BeamStart));
                beam.SetPosition(1, ray.GetPoint(length));
            }
        }

        public void Hide()
        {
            visible.Remove(this);
            targetCamera = null;
            if (beam != null) beam.enabled = false;
        }

        internal static UiPointerReticle ForCamera(Camera camera)
        {
            for (int index = visible.Count - 1; index >= 0; index--)
            {
                var reticle = visible[index];
                if (reticle.targetCamera == camera) return reticle;
            }
            return null;
        }

        internal bool TryGetMatrix(Camera camera, out Matrix4x4 matrix)
        {
            matrix = default;
            var fromEye = hitPoint - camera.transform.position;
            float depth = Vector3.Dot(fromEye, camera.transform.forward);
            if (!float.IsFinite(depth) || depth <= camera.nearClipPlane || depth >= camera.farClipPlane)
                return false;

            float diameter = 2 * fromEye.magnitude * Mathf.Tan(AngularDiameter * Mathf.Deg2Rad * .5f);
            diameter = Mathf.Clamp(diameter, .005f, .024f) * (pressed ? .83f : 1);
            matrix = Matrix4x4.TRS(hitPoint, camera.transform.rotation, Vector3.one * diameter);
            return true;
        }

        void EnsureVisuals()
        {
            if (Mesh != null) return;
            Mesh = new Mesh
            {
                name = "UI pointer reticle quad",
                vertices = new[]
                {
                    new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f),
                    new Vector3(.5f, .5f), new Vector3(-.5f, .5f)
                },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            Material = new Material(Resources.Load<Shader>("XRHands/UiPointerReticle"));
            beamMaterial = new Material(Resources.Load<Material>("XRHands/InteractionRay"));
            var beamObject = new GameObject("UI pointer beam", typeof(LineRenderer));
            beamObject.transform.SetParent(transform, false);
            beamObject.layer = gameObject.layer;
            beam = beamObject.GetComponent<LineRenderer>();
            beam.sharedMaterial = beamMaterial;
            beam.useWorldSpace = true;
            beam.positionCount = 2;
            beam.startWidth = .001f;
            beam.endWidth = .0005f;
            beam.shadowCastingMode = ShadowCastingMode.Off;
            beam.receiveShadows = false;
            beam.enabled = false;
        }

        void OnDisable() => Hide();

        void OnDestroy()
        {
            Hide();
            Release(Mesh);
            Release(Material);
            Release(beamMaterial);
            if (beam != null) Release(beam.gameObject);
        }

        static void Release(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }
    }
}
