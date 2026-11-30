using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Explicit development-only pattern on the real main XR camera path.
    /// It tests pointer pass/blending, never hand input or physical alignment.</summary>
    public sealed class AndroidNativeLaserProbe : MonoBehaviour
    {
        public static JObject ActivePattern { get; private set; }
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        GameObject pattern;
        Material opaqueMaterial, uiMaterial, pointerMaterial;
        Transform opaqueQuad, canvasFrame, tip;
        LineRenderer beam;
        Camera view;
        float nextReceipt;
        const float Alpha = .35f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            if (!intent.Call<bool>("getBooleanExtra", "rerun_xr_native_laser_probe", false)) return;
            new GameObject("Opt-in native XR pointer pattern owner").AddComponent<AndroidNativeLaserProbe>();
        }

        void Update()
        {
            var owner = FindFirstObjectByType<WorkspacePresenter>();
            view = owner != null ? owner.view : null;
            bool boot = owner == null || owner.Onboarding != null && owner.Onboarding.Step == TutorialStep.Boot ||
                WorkspacePassthrough.StartupOpacity > .001f;
            bool allowed = !boot && Application.isFocused && view != null && view == Camera.main;
            if (allowed && pattern == null) CreatePattern();
            if (pattern != null) pattern.SetActive(allowed);
            bool persist = Time.realtimeSinceStartup >= nextReceipt;
            if (persist) nextReceipt = Time.realtimeSinceStartup + 1;
            WriteReceipt(allowed, boot, persist);
        }

        void CreatePattern()
        {
            var opaqueShader = Resources.Load<Shader>("NativeLaserProbeOccluder");
            var pointerShader = Resources.Load<Shader>("InteractionPointer");
            if (opaqueShader == null || pointerShader == null) return;
            pattern = new GameObject("Native XR pointer diagnostic pattern");
            // Anchor once in world space. Head motion must produce real stereo parallax.
            pattern.transform.SetPositionAndRotation(view.transform.position, view.transform.rotation);
            opaqueMaterial = new Material(opaqueShader);
            opaqueMaterial.SetVector("_Color", new Vector4(.12f, .04f, .02f, 1));
            uiMaterial = new Material(opaqueShader) { renderQueue = 4000 };
            uiMaterial.SetVector("_Color", new Vector4(.03f, .09f, .16f, 1));
            uiMaterial.SetFloat("_ZTestMode", 8); uiMaterial.SetFloat("_ZWriteMode", 0);
            pointerMaterial = new Material(pointerShader) { color = new Color(1, 1, 1, Alpha) };

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Native probe opaque depth-writing occluder";
            Destroy(quad.GetComponent<Collider>());
            opaqueQuad = quad.transform; opaqueQuad.SetParent(pattern.transform, false);
            opaqueQuad.localPosition = new Vector3(-.15f, 0, .65f);
            opaqueQuad.localScale = new Vector3(.30f, .40f, 1);
            quad.GetComponent<Renderer>().sharedMaterial = opaqueMaterial;

            var canvas = new GameObject("Native probe late world UI", typeof(RectTransform), typeof(Canvas));
            canvasFrame = canvas.transform; canvasFrame.SetParent(pattern.transform, false);
            canvasFrame.localPosition = new Vector3(.15f, 0, .7f); canvasFrame.localScale = Vector3.one * .001f;
            canvas.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            canvas.GetComponent<Canvas>().worldCamera = view;
            var image = new GameObject("Native probe opaque UI occluder", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            image.transform.SetParent(canvasFrame, false);
            var graphic = image.GetComponent<Image>(); graphic.color = Color.white; graphic.material = uiMaterial;
            graphic.rectTransform.sizeDelta = new Vector2(300, 400); graphic.raycastTarget = false;
            NarrativeBackdropFeature.SetLayer(canvasFrame);

            var line = new GameObject("Native probe synthetic beam", typeof(LineRenderer));
            line.transform.SetParent(pattern.transform, false); line.layer = NarrativeBackdropFeature.PointerLayer;
            beam = line.GetComponent<LineRenderer>(); beam.sharedMaterial = pointerMaterial;
            beam.useWorldSpace = false; beam.positionCount = 2;
            beam.SetPosition(0, new Vector3(-.28f, 0, 1.25f)); beam.SetPosition(1, new Vector3(.28f, 0, 1.25f));
            // A deliberately wide diagnostic interior permits alpha measurement under native foveation.
            // This does not change the production hand beam's width.
            beam.widthMultiplier = .012f;
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Native probe synthetic tip"; Destroy(marker.GetComponent<Collider>());
            tip = marker.transform; tip.SetParent(pattern.transform, false);
            tip.localPosition = beam.GetPosition(1); tip.localScale = Vector3.one * .025f;
            marker.layer = NarrativeBackdropFeature.PointerLayer; marker.GetComponent<Renderer>().sharedMaterial = pointerMaterial;
        }

        static JArray Point(Vector3 value) => new JArray(value.x, value.y, value.z);
        void WriteReceipt(bool allowed, bool boot, bool persist)
        {
            var receipt = new JObject {
                ["scope"] = "opt-in synthetic known-occluder pattern through actual main XR rendering; not normal hand input acceptance",
                ["frame"] = Time.frameCount, ["realtime"] = Time.realtimeSinceStartup,
                ["fixture_visible"] = allowed && pattern != null, ["boot_suppressed"] = boot,
                ["camera_instance_id"] = view != null ? view.GetInstanceID() : 0,
                ["native_eye_capture_required"] = true, ["qualified"] = false, ["physical_acceptance_verified"] = false,
                ["expected_single_blend_alpha"] = Alpha, ["expected_duplicate_blend_alpha"] = 1 - (1 - Alpha) * (1 - Alpha),
                ["opaque_shader_available"] = opaqueMaterial != null,
                ["pointer_shader"] = pointerMaterial != null ? pointerMaterial.shader.name : null
            };
            if (pattern != null) {
                receipt["beam_start"] = Point(beam.transform.TransformPoint(beam.GetPosition(0)));
                receipt["beam_end"] = Point(beam.transform.TransformPoint(beam.GetPosition(1)));
                receipt["tip_center"] = Point(tip.position);
                receipt["opaque_quad_center"] = Point(opaqueQuad.position);
                receipt["late_ui_center"] = Point(canvasFrame.position);
                receipt["geometry_beam_sample"] = Point(pattern.transform.TransformPoint(new Vector3(-.20f, 0, 1.25f)));
                receipt["late_ui_beam_sample"] = Point(pattern.transform.TransformPoint(new Vector3(.20f, 0, 1.25f)));
                receipt["native_pipeline_pointer_draws"] = NarrativeBackdropFeature.PointerDrawn;
                receipt["opaque_color_linear"] = new JArray(.12f, .04f, .02f, 1);
                receipt["late_ui_color_linear"] = new JArray(.03f, .09f, .16f, 1);
            }
            ActivePattern = (JObject)receipt.DeepClone();
            if (!persist) return;
            try { File.WriteAllText(Path.Combine(Application.persistentDataPath, "native-laser-probe.json"), receipt.ToString()); }
            catch (Exception error) { Debug.LogWarning("NATIVE_LASER_PROBE receipt unavailable: " + error.GetType().Name); }
        }

        void OnDestroy()
        {
            ActivePattern = null;
            if (pattern != null) Destroy(pattern);
            if (opaqueMaterial != null) Destroy(opaqueMaterial);
            if (uiMaterial != null) Destroy(uiMaterial);
            if (pointerMaterial != null) Destroy(pointerMaterial);
        }
#endif
    }
}
