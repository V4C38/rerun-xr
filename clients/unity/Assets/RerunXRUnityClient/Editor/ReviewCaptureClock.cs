#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using RerunXR.Presentation;
using UnityEngine.LowLevel;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Admits a capture before any MonoBehaviour Update consumes presentation delta.</summary>
    internal static class ReviewCaptureClock
    {
        static Func<bool> admit;

        internal static void Install(Func<bool> admitFrame)
        {
            if (admitFrame == null) throw new ArgumentNullException(nameof(admitFrame));
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            RemoveMarker(ref loop);
            if (!InsertBeforePresentation(ref loop))
                throw new InvalidOperationException("Unity player loop has no ScriptRunBehaviourUpdate capture-clock insertion point");
            admit = admitFrame;
            PresentationTime.CaptureFrameDeltaTime = 0;
            PlayerLoop.SetPlayerLoop(loop);
        }

        internal static void Uninstall()
        {
            admit = null;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            RemoveMarker(ref loop);
            PlayerLoop.SetPlayerLoop(loop);
            PresentationTime.CaptureFrameDeltaTime = 1f / 30;
        }

        internal static void BeforePresentation()
        {
            PresentationTime.CaptureFrameDeltaTime = 0;
            if (PresentationTime.Capturing && admit?.Invoke() == true)
                PresentationTime.CaptureFrameDeltaTime = 1f / 30;
        }

        static bool InsertBeforePresentation(ref PlayerLoopSystem system)
        {
            var children = system.subSystemList;
            if (children == null) return false;
            for (int index = 0; index < children.Length; index++)
            {
                if (children[index].type == typeof(UnityEngine.PlayerLoop.Update.ScriptRunBehaviourUpdate))
                {
                    var expanded = new PlayerLoopSystem[children.Length + 1];
                    Array.Copy(children, 0, expanded, 0, index);
                    expanded[index] = new PlayerLoopSystem { type = typeof(ReviewCaptureClock), updateDelegate = BeforePresentation };
                    Array.Copy(children, index, expanded, index + 1, children.Length - index);
                    system.subSystemList = expanded;
                    return true;
                }
                var child = children[index];
                if (InsertBeforePresentation(ref child)) { children[index] = child; return true; }
            }
            return false;
        }

        static void RemoveMarker(ref PlayerLoopSystem system)
        {
            if (system.subSystemList == null) return;
            var retained = new List<PlayerLoopSystem>();
            foreach (var original in system.subSystemList)
            {
                if (original.type == typeof(ReviewCaptureClock)) continue;
                var child = original;
                RemoveMarker(ref child);
                retained.Add(child);
            }
            system.subSystemList = retained.ToArray();
        }
    }
}
#endif
