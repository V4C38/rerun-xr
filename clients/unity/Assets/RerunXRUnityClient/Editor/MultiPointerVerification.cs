#if UNITY_EDITOR
using System;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    public static class MultiPointerVerification
    {
        static void Need(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        public static void Run() => Check();

        public static void Check()
        {
            CheckHover();
            CheckAllocation();
            CheckPreferences();
            Debug.Log("RERUN_XR_MULTI_POINTER_PASS three independent hover targets and interaction preference");
        }

        static void CheckHover()
        {
            var canvasObject = new GameObject("Multiple pointer canvas", typeof(RectTransform), typeof(Canvas));
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var theme = ScriptableObject.CreateInstance<RerunTheme>();
            var controls = new Image[3];
            var idle = new Color(.2f, .3f, .4f, 1);
            try
            {
                for (int index = 0; index < controls.Length; index++)
                {
                    var child = new GameObject("Control " + index, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                    child.transform.SetParent(canvasObject.transform, false);
                    var rect = child.GetComponent<RectTransform>();
                    rect.sizeDelta = new Vector2(.4f, .4f);
                    rect.localPosition = new Vector3(index - 1, 0, 0);
                    controls[index] = child.GetComponent<Image>();
                    controls[index].color = idle;
                    ControlHover.Bind(controls[index], theme);
                }

                Ray RayAt(int index) => new Ray(new Vector3(index - 1, 0, -1), Vector3.forward);
                var pointers = new[]
                {
                    new ControlHover.Pointer(RayAt(0), false, 1),
                    new ControlHover.Pointer(RayAt(1), false, 1),
                    new ControlHover.Pointer(RayAt(2), false, 1)
                };
                ControlHover.UpdateAll(pointers);
                for (int index = 0; index < controls.Length; index++)
                    Need(controls[index].color == theme.hover, "A simultaneous eye or hand hover disappeared.");

                pointers[1] = new ControlHover.Pointer(RayAt(1), true, 1);
                pointers[2] = new ControlHover.Pointer(RayAt(2), false, .5f);
                ControlHover.UpdateAll(pointers);
                Need(controls[0].color == theme.hover, "The eye hover was cleared by another pointer.");
                Need(controls[1].color == theme.selection, "The pressed pointer did not have pressed feedback.");
                Need(controls[2].color == idle, "An occluded pointer hovered a control.");

                pointers[0] = new ControlHover.Pointer(RayAt(1), false, 1);
                ControlHover.UpdateAll(pointers);
                Need(controls[1].color == theme.selection, "A hover overwrote another pointer's press.");
                ControlHover.UpdateAll(RayAt(2), false, 1);
                Need(controls[0].color == idle && controls[1].color == idle && controls[2].color == theme.hover,
                    "Single-pointer callers retained stale hover feedback.");
                canvas.enabled = false;
                ControlHover.UpdateAll(pointers);
                Need(controls[0].color == idle && controls[1].color == idle && controls[2].color == idle,
                    "Hidden canvas retained hover feedback.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvasObject);
                UnityEngine.Object.DestroyImmediate(theme);
            }
        }

        static void CheckAllocation()
        {
            var sourceRay = new Ray(Vector3.left, Vector3.forward);
            var eyeRay = new Ray(Vector3.right, Vector3.forward);
            bool Resolve(InteractionMode mode, bool sourceHit, bool eyeHit, out Ray target) =>
                TimelinePointerInput.TryResolveInteractionTarget(mode, sourceHit, sourceRay, eyeHit, eyeRay, out target);

            Need(Resolve(InteractionMode.Both, true, true, out var target) && target.origin == sourceRay.origin,
                "A same-source hand or controller target lost priority to eye gaze.");
            Need(Resolve(InteractionMode.Both, false, true, out target) && target.origin == eyeRay.origin,
                "Eye gaze was not selected when the pressing source missed.");
            Need(!Resolve(InteractionMode.Both, false, false, out _), "A press with no target was allocated.");
            Need(Resolve(InteractionMode.EyePinchOnly, true, true, out target) && target.origin == eyeRay.origin,
                "Eye-only mode selected a hand or controller target.");
            Need(!Resolve(InteractionMode.EyePinchOnly, true, false, out _),
                "Eye-only mode selected a hand or controller target without gaze.");
            Need(Resolve(InteractionMode.HandControllerOnly, true, true, out target) && target.origin == sourceRay.origin,
                "Hand/controller-only mode selected the eye target.");
            Need(!Resolve(InteractionMode.HandControllerOnly, false, true, out _),
                "Hand/controller-only mode fell back to eye gaze.");
        }

        static void CheckPreferences()
        {
            const string key = "rerunxr.interactionMode";
            bool existed = PlayerPrefs.HasKey(key);
            int prior = PlayerPrefs.GetInt(key, 0);
            try
            {
                Need(InteractionModeSettings.DefaultMode == InteractionMode.Both, "Combined eye and hand input must remain the default.");
                PlayerPrefs.DeleteKey(key);
                Need(InteractionModeSettings.Mode == InteractionMode.Both, "The default interaction mode was not Both.");
                foreach (InteractionMode mode in Enum.GetValues(typeof(InteractionMode)))
                {
                    InteractionModeSettings.Mode = mode;
                    Need(InteractionModeSettings.Mode == mode && PlayerPrefs.GetInt(key, -1) == (int)mode,
                        "Interaction mode did not persist: " + mode);
                }
                PlayerPrefs.DeleteKey(key);
                foreach(var mode in new[]{InteractionMode.HandControllerOnly,InteractionMode.EyePinchOnly,InteractionMode.Both}){
                    InteractionModeSettings.Cycle();
                    Need(InteractionModeSettings.Mode==mode&&PlayerPrefs.GetInt(key,-1)==(int)mode,"Single-button interaction cycle changed its order or persisted identity");
                }
                Need(InteractionModeSettings.Caption(InteractionMode.Both)==UiLocalization.Text("Eye & pinch + hand ray")&&
                    InteractionModeSettings.Caption(InteractionMode.HandControllerOnly)==UiLocalization.Text("Hand ray only")&&
                    InteractionModeSettings.Caption(InteractionMode.EyePinchOnly)==UiLocalization.Text("Eye & pinch only"),"Interaction button captions differ from the three requested labels");
                PlayerPrefs.SetInt(key, 999);
                Need(InteractionModeSettings.Mode == InteractionMode.Both, "Invalid stored interaction mode did not fall back to Both.");
            }
            finally
            {
                if (existed) PlayerPrefs.SetInt(key, prior);
                else PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }
    }
}
#endif
