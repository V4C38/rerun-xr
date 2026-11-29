using System;
using UnityEngine;

namespace RerunXR.Presentation
{
    public enum InteractionMode
    {
        Both,
        EyePinchOnly,
        HandControllerOnly
    }

    /// <summary>Device-wide input preference, independent of recording layouts.</summary>
    public static class InteractionModeSettings
    {
        public const InteractionMode DefaultMode = InteractionMode.Both;
        const string PreferenceKey = "rerunxr.interactionMode";

        public static event Action<InteractionMode> ModeChanged;

        public static InteractionMode Mode
        {
            get
            {
                var value = PlayerPrefs.GetInt(PreferenceKey, (int)DefaultMode);
                return Enum.IsDefined(typeof(InteractionMode), value) ? (InteractionMode)value : DefaultMode;
            }
            set
            {
                if (!Enum.IsDefined(typeof(InteractionMode), value))
                    throw new ArgumentOutOfRangeException(nameof(value));
                if (Mode == value && PlayerPrefs.HasKey(PreferenceKey)) return;
                PlayerPrefs.SetInt(PreferenceKey, (int)value);
                PlayerPrefs.Save();
                ModeChanged?.Invoke(value);
            }
        }

        // Display order is independent of the stable persisted enum ordinals.
        public static void Cycle()
        {
            Mode = Mode switch
            {
                InteractionMode.Both => InteractionMode.HandControllerOnly,
                InteractionMode.HandControllerOnly => InteractionMode.EyePinchOnly,
                _ => InteractionMode.Both
            };
        }

        public static string Caption(InteractionMode mode)
        {
            return mode switch
            {
                InteractionMode.Both => UiLocalization.Text("Eye & pinch + hand ray"),
                InteractionMode.EyePinchOnly => UiLocalization.Text("Eye & pinch only"),
                InteractionMode.HandControllerOnly => UiLocalization.Text("Hand ray only"),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
        }
    }
}
