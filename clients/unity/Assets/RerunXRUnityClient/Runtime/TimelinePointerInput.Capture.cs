using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace RerunXR.Presentation
{
    public sealed partial class TimelinePointerInput
    {
        // A held pointer belongs to the receiver that accepted the press, even
        // if its current aim intersects a nearer surface or leaves UI entirely.
        bool TryRouteCaptured(Ray ray, bool held, int source, double? sampledSeconds)
        {
            if (!previousHeld || !HasRoutedCapture) return false;

            if (pinPressed)
            {
                LastTargetKind = 28;
                if (!held) pinPressed = false;
                return true;
            }
            if (spherePressed)
            {
                LastTargetKind = 27;
                return RouteSphere(ray, held, sampledSeconds ?? Time.realtimeSinceStartupAsDouble);
            }

            presenter.ClearPointHover();
            presenter.AssistantNarrator?.SetSphereHover(false);
            if (windowGrab != null)
            {
                LastTargetKind = 24;
                windowGrab.Pointer(ray, false, held);
                if (source == 4 && Mouse.current != null) windowGrab.AdjustDepth(Mouse.current.scroll.ReadValue().y * .001f);
                if (!held || !windowGrab.Captured) windowGrab = null;
                return true;
            }
            if (pointerGrab != null)
            {
                LastTargetKind = 22;
                if (held && pointerGrab.Interactive)
                {
                    pointerGrab.UpdateGrab(ray);
                    if (source == 4 && Mouse.current != null) pointerGrab.AdjustDepth(Mouse.current.scroll.ReadValue().y * .001f);
                }
                else EndPointerGrab();
                return true;
            }
            var workspace = presenter.Manipulator;
            if (workspace?.PointerWorkspaceCaptured == true)
            {
                LastTargetKind = 23;
                double now = Time.realtimeSinceStartupAsDouble;
                if (held)
                {
                    tap.Move(now, source, ray.origin.x, ray.origin.y, ray.origin.z);
                    workspace.UpdatePointerWorkspaceGrab(ray);
                    if (source == 4 && Mouse.current != null) workspace.ScalePointerWorkspace(Mouse.current.scroll.ReadValue().y * .0015f);
                }
                else
                {
                    bool moved = workspace.EndPointerWorkspaceGrab();
                    if (!moved && tap.Release(now, source, ray.origin.x, ray.origin.y, ray.origin.z))
                        presenter.RequestScenePick(ray);
                    else tap.Cancel();
                }
                return true;
            }
            if (presenter.Onboarding?.PreviewCaptured == true) return presenter.Onboarding.Route(ray, held, source);

            var navigation = presenter.NavigationMenu;
            if (navigation?.Captured == true)
            {
                LastTargetKind = AppNavigationPanel.PointerKind;
                navigation.Pointer(ray, false, held);
                return true;
            }
            var wizard = presenter.ConnectionWizard;
            if (wizard?.Captured == true)
            {
                LastTargetKind = 20;
                wizard.Pointer(ray, false, held);
                return true;
            }
            var overview = GetComponent<WorkspaceOverview>();
            if (overview?.Captured == true)
            {
                LastTargetKind = 25;
                overview.Pointer(ray, false, held);
                return true;
            }
            var timeline = GetComponent<WristTimeline>()?.Panel;
            if (timeline?.Captured != true) timeline = presenter.Timeline;
            if (timeline?.Captured == true)
            {
                LastTargetKind = 1;
                timeline.Pointer(ray, false, held);
                return true;
            }

            if (presenter.Teleop?.Captured == true) { LastTargetKind = 12; presenter.Teleop.Pointer(ray, false, held); return true; }
            if (presenter.SelectionPanel?.Captured == true) { LastTargetKind = 11; presenter.SelectionPanel.Pointer(ray, false, held); return true; }
            if (presenter.LinkPanel?.Captured == true) { LastTargetKind = 19; presenter.LinkPanel.Pointer(ray, false, held); return true; }
            if (presenter.WorkspacePanels?.Captured == true) { LastTargetKind = 3; presenter.WorkspacePanels.Pointer(ray, false, held); return true; }
            if (presenter.images?.Captured == true) { LastTargetKind = 4; presenter.images.Pointer(ray, false, held); return true; }
            if (presenter.depthPanels?.Captured == true) { LastTargetKind = 5; presenter.depthPanels.Pointer(ray, false, held); return true; }
            if (presenter.videos?.Captured == true) { LastTargetKind = 6; presenter.videos.Pointer(ray, false, held); return true; }
            if (presenter.RecordedCanvases?.Captured == true) { LastTargetKind = 8; presenter.RecordedCanvases.Pointer(ray, false, held); return true; }

            var plot = presenter.PlotPanels.FirstOrDefault(panel => panel.Captured);
            if (plot != null) { LastTargetKind = 2; plot.Pointer(ray, false, held); return true; }
            var text = presenter.TextPanels.FirstOrDefault(panel => panel.Captured);
            if (text != null) { LastTargetKind = 7; text.Pointer(ray, false, held); return true; }
            var tensor = presenter.TensorPanels.FirstOrDefault(panel => panel.Captured);
            if (tensor != null) { LastTargetKind = 9; tensor.Pointer(ray, false, held); return true; }
            var graph = presenter.GraphPanels.FirstOrDefault(panel => panel.Captured);
            if (graph != null) { LastTargetKind = 10; graph.Pointer(ray, false, held); return true; }
            var table = presenter.TablePanels.FirstOrDefault(panel => panel.Captured);
            if (table != null) { LastTargetKind = 14; table.Pointer(ray, false, held); return true; }
            var audio = presenter.AudioPanels.FirstOrDefault(panel => panel.Captured);
            if (audio != null) { LastTargetKind = 15; audio.Pointer(ray, false, held); return true; }
            var state = presenter.StatePanels.FirstOrDefault(panel => panel.Captured);
            if (state != null) { LastTargetKind = 16; state.Pointer(ray, false, held); return true; }
            var bars = presenter.BarPanels.FirstOrDefault(panel => panel.Captured);
            if (bars != null) { LastTargetKind = 17; bars.Pointer(ray, false, held); return true; }
            var map = presenter.GeoPanels.FirstOrDefault(panel => panel.Captured);
            if (map != null) { LastTargetKind = 18; map.Pointer(ray, false, held); return true; }
            return false;
        }
    }
}
