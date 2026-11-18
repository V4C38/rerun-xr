using UnityEngine;
using Object = UnityEngine.Object;

namespace RerunXR.Presentation
{
    public sealed partial class TimelinePointerInput
    {
        readonly struct UiHit
        {
            internal readonly Object Target;
            internal readonly Object Control;
            internal readonly Transform Frame;
            internal readonly float Distance;
            internal readonly bool Actionable;
            internal readonly bool Slider;
            internal readonly bool GrabHandle;
            readonly int slot;

            internal UiHit(Object target, Transform frame, float distance, bool actionable = false,
                Object control = null, int slot = 0, bool slider = false, bool grabHandle = false)
            {
                Target = target;
                Frame = frame;
                Distance = distance;
                Actionable = actionable;
                Control = control;
                this.slot = slot;
                Slider = slider;
                GrabHandle = grabHandle;
            }

            internal bool SameControl(UiHit other) => Actionable && other.Actionable && SameReceiver(other)
                && Control == other.Control && slot == other.slot;

            internal bool SameReceiver(UiHit other) => Target != null && Target == other.Target && Frame == other.Frame;
        }

        // Surface distance and control identity come from the production panel hit bounds.
        // Preserve blocker surfaces so an empty area of a foreground panel masks actions behind it.
        bool TryUiHit(Ray ray, out UiHit hit)
        {
            hit = default;
            if(presenter==null)return false;
            UiHit best=default;
            float nearest=float.PositiveInfinity;

            bool Consider(bool found, float distance, Object receiver, Transform frame,
                bool actionable=false, Object control=null, int slot=0, bool grabHandle=false)
            {
                if(!found||distance<0||distance>=nearest-.0001f)return false;
                nearest=distance;
                best=new UiHit(receiver,frame,distance,actionable,control,slot,grabHandle:grabHandle);
                return true;
            }

            var narrator=presenter.AssistantNarrator;
            if(narrator!=null)Consider(narrator.Raycast(ray,out var narratorDistance),narratorDistance,narrator,null,true);
            if(FeatureAnnotation.TryPinHit(ray,out var pin,out var pinDistance))
                Consider(true,pinDistance,pin,pin.LabelRect,true);

            var navigation=presenter.NavigationMenu;
            if(navigation!=null&&navigation.RaycastDistance(ray,out var navigationDistance))
            {
                var frame=navigation.ContactFrame(ray);
                Consider(frame!=null,navigationDistance,navigation,frame,true,frame);
            }

            var tutorial=presenter.Onboarding;
            if(tutorial!=null)
            {
                if(tutorial.TryPointerTarget(ray,out var frame,out var tutorialDistance,out int target))
                    Consider(true,tutorialDistance,tutorial,frame,true,frame,target);
                if(tutorial.ExtraRaycast(ray,out tutorialDistance))
                    Consider(true,tutorialDistance,tutorial,null);
            }

            var overview=GetComponent<WorkspaceOverview>();
            if(overview!=null)Consider(overview.RaycastDistance(ray,out var overviewDistance),overviewDistance,overview,overview.Surface,true);
            if(PanelWindowController.TryHit(ray,out var window,out var windowDistance)&&window.Hit(ray,out var handle,out _))
            {
                bool grab=handle==PanelWindowController.Handle.Move||handle==PanelWindowController.Handle.ResizeLeft||handle==PanelWindowController.Handle.ResizeRight;
                Consider(true,windowDistance,window,window.ControlFrame,true,slot:(int)handle,grabHandle:grab);
            }

            var wizard=presenter.ConnectionWizard;
            if(wizard!=null)Consider(wizard.RaycastDistance(ray,out var wizardDistance),wizardDistance,wizard,wizard.transform);
            var wrist=GetComponent<WristTimeline>()?.Panel;
            if(wrist!=null)Consider(wrist.RaycastDistance(ray,out var wristDistance),wristDistance,wrist,wrist.transform);
            var timeline=presenter.Timeline;
            if(timeline!=null)Consider(timeline.RaycastDistance(ray,out var timelineDistance),timelineDistance,timeline,timeline.transform);
            foreach(var panel in presenter.PlotPanels)
                Consider(panel.RaycastDistance(ray,out var plotDistance),plotDistance,panel,panel.transform,true);
            foreach(var panel in presenter.TextPanels)
                Consider(panel.RaycastDistance(ray,out var textDistance),textDistance,panel,panel.transform,true);
            foreach(var panel in presenter.AudioPanels)
                Consider(panel.RaycastDistance(ray,out var audioDistance),audioDistance,panel,panel.transform,true);
            foreach(var panel in presenter.TablePanels)
                Consider(panel.RaycastDistance(ray,out var tableDistance),tableDistance,panel,panel.transform,true);
            foreach(var panel in presenter.GeoPanels)
                Consider(panel.RaycastDistance(ray,out var geoDistance),geoDistance,panel,panel.transform);
            foreach(var panel in presenter.StatePanels)
                Consider(panel.RaycastDistance(ray,out var stateDistance),stateDistance,panel,panel.transform,true);
            foreach(var panel in presenter.BarPanels)
                Consider(panel.RaycastDistance(ray,out var barDistance),barDistance,panel,panel.transform,true);
            foreach(var panel in presenter.GraphPanels)
                Consider(panel.RaycastDistance(ray,out var graphDistance),graphDistance,panel,panel.transform,true);
            foreach(var panel in presenter.TensorPanels)
                Consider(panel.RaycastDistance(ray,out var tensorDistance),tensorDistance,panel,panel.transform,true);

            var panels=presenter.WorkspacePanels;
            if(panels!=null)Consider(panels.RaycastDistance(ray,out var panelsDistance),panelsDistance,panels,null,true);
            var images=presenter.images;
            if(images!=null)Consider(images.RaycastDistance(ray,out var imagesDistance),imagesDistance,images,null,true);
            var depths=presenter.depthPanels;
            if(depths!=null)Consider(depths.RaycastDistance(ray,out var depthsDistance),depthsDistance,depths,null,true);
            var videos=presenter.videos;
            if(videos!=null)Consider(videos.RaycastDistance(ray,out var videosDistance),videosDistance,videos,null,true);
            var canvases=presenter.RecordedCanvases;
            if(canvases!=null)Consider(canvases.RaycastDistance(ray,out var canvasesDistance),canvasesDistance,canvases,null,true);

            var teleop=presenter.Teleop;
            if(teleop!=null)Consider(teleop.RaycastDistance(ray,out var teleopDistance),teleopDistance,teleop,teleop.PointerSurface);
            var links=presenter.LinkPanel;
            if(links!=null)Consider(links.RaycastDistance(ray,out var linksDistance),linksDistance,links,links.PointerSurface);
            var selection=presenter.SelectionPanel;
            if(selection!=null)Consider(selection.RaycastDistance(ray,out var selectionDistance),selectionDistance,selection,selection.transform);
            var spatial=presenter.points?.SpatialViews;
            if(spatial!=null)
            {
                Consider(spatial.LookRaycastDistance(ray,out var distance),distance,spatial,spatial.LookSurface,spatial.LookCloseHit(ray));
                Consider(spatial.RaycastDistance(ray,out distance),distance,spatial,null);
            }

            // A visible title handle takes precedence over its panel body at the same point.
            bool canGrabTitle=best.Target==null||(best.Target!=window&&best.Target!=wizard
                &&best.Target!=overview&&best.Target!=tutorial&&best.Target!=navigation
                &&best.Target!=narrator&&best.Target!=pin);
            if(canGrabTitle&&!(spatial?.LookCloseHit(ray)??false)
                &&PanelMotion.TryTitleHit(ray,out var title,out var titleDistance)&&titleDistance<=nearest+.0001f)
                best=new UiHit(title,title.transform,titleDistance,true,grabHandle:true);

            if(best.Target==null)return false;
            if(tutorial?.Restricted==true&&best.Target!=tutorial&&best.Target!=navigation&&best.Target!=narrator
                &&best.Target!=pin&&tutorial.AllowsActivation(ray)==false)
                return false;

            hit=ResolveControl(best,ray);
            return true;
        }

        UiHit ResolveControl(UiHit surface, Ray ray)
        {
            if(surface.Target is TimelinePanel timeline)
            {
                var control=timeline.ControlAt(ray);
                return new UiHit(timeline,timeline.transform,surface.Distance,control!=TimelinePanel.Control.None,
                    slot:(int)control,slider:control==TimelinePanel.Control.Rail);
            }
            if(surface.Target is Connectivity.ConnectWizard wizard)
            {
                var control=wizard.ControlAt(ray);
                return new UiHit(wizard,wizard.transform,surface.Distance,control!=null,control);
            }
            if(surface.Actionable&&surface.Control!=null||surface.Target is PanelWindowController||
                surface.Target is FeatureAnnotation||surface.Target is NarratorCoordinator||surface.Target is OnboardingController||surface.GrabHandle)
                return surface;

            var frame=surface.Frame!=null?surface.Frame:FindPanelFrame(ray,surface.Distance);
            if(frame!=null)
            {
                var point=(Vector2)frame.InverseTransformPoint(ray.GetPoint(surface.Distance));
                if(surface.Target is TensorPanelRenderer tensor)
                {
                    int slider=tensor.SliderAt(point);
                    if(slider>=0)return new UiHit(tensor,frame,surface.Distance,true,slot:slider+1,slider:true);
                }
                if(surface.Target is AudioPanelRenderer audio)
                {
                    int row=audio.WaveformRowAt(point);
                    if(row>=0)return new UiHit(audio,frame,surface.Distance,true,slot:row+1,slider:true);
                }
                if(surface.Target is TeleopPad teleop)
                {
                    var controlKind=teleop.ControlAt(point);
                    if(controlKind!=TeleopPad.PointerControl.None)
                        return new UiHit(teleop,frame,surface.Distance,true,slot:(int)controlKind);
                }
                var control=ButtonActivationGuard.VisibleControlAt(ray,frame,surface.Distance);
                if(control!=null)return new UiHit(surface.Target,frame,surface.Distance,true,control);
            }
            if(surface.Target is GeoMapPanelRenderer map&&map.WellHit(ray))
                return new UiHit(map,frame,surface.Distance,true);
            return new UiHit(surface.Target,frame,surface.Distance,surface.Actionable);
        }

        static Transform FindPanelFrame(Ray ray,float distance)
        {
            var point=ray.GetPoint(distance);
            foreach(var window in PanelWindowController.Windows)
            {
                if(window==null||!window.ContentInteractive||!(window.Target is RectTransform target))continue;
                var local=target.InverseTransformPoint(point);
                if(Mathf.Abs(Vector3.Dot(point-target.position,target.forward))<=.002f
                    &&target.rect.Contains((Vector2)local))return target;
            }
            return null;
        }

        bool TryNearUiHit(Vector3 tip,out Ray ray,out UiHit hit)
        {
            Ray bestRay=default;
            UiHit best=default;
            float nearest=float.PositiveInfinity;

            void Consider(bool found, Ray candidate)
            {
                if(!found||!TryUiHit(candidate,out var candidateHit)||!candidateHit.Actionable||candidateHit.Frame==null)return;
                float gap=Vector3.Dot(candidate.GetPoint(candidateHit.Distance)-tip,candidate.direction);
                if(gap<-.025f||gap>.06f||Mathf.Abs(gap)>=nearest)return;
                if(Vector3.Dot(candidate.direction,candidateHit.Frame.forward)<.9f)return;
                nearest=Mathf.Abs(gap);
                best=candidateHit;
                bestRay=candidate;
            }

            void ConsiderPanel(Transform frame)
            {
                if(frame==null||!(frame is RectTransform panel)||!frame.gameObject.activeInHierarchy)return;
                float gap=Vector3.Dot(frame.position-tip,frame.forward);
                if(gap<-.025f||gap>.06f||Mathf.Abs(gap)>=nearest||!panel.rect.Contains((Vector2)frame.InverseTransformPoint(tip)))return;
                Consider(true,new Ray(tip-frame.forward*.1f,frame.forward));
            }

            Consider(PanelWindowController.TryNear(tip,out var windowRay,out _),windowRay);
            Consider(TryDirectSurface(tip,out var directRay,out _),directRay);
            ConsiderPanel(presenter.ConnectionWizard?.transform);
            ConsiderPanel(presenter.Timeline?.transform);
            ConsiderPanel(GetComponent<WristTimeline>()?.Panel?.transform);
            ConsiderPanel(GetComponent<WorkspaceOverview>()?.Surface);

            var navigation=presenter.NavigationMenu;
            if(navigation!=null)Consider(navigation.TryNearSurface(tip,out var menuRay,out _),menuRay);
            var onboarding=presenter.Onboarding;
            if(onboarding!=null)Consider(onboarding.TryNear(tip,out var tutorialRay,out _),tutorialRay);
            var panels=presenter.WorkspacePanels;
            if(panels!=null)Consider(panels.TryNearSurface(tip,out var panelsRay,out _),panelsRay);
            var images=presenter.images;
            if(images!=null)Consider(images.TryNearSurface(tip,out var imageRay,out _),imageRay);
            var depths=presenter.depthPanels;
            if(depths!=null)Consider(depths.TryNearSurface(tip,out var depthRay,out _),depthRay);
            var videos=presenter.videos;
            if(videos!=null)Consider(videos.TryNearSurface(tip,out var videoRay,out _),videoRay);
            var canvases=presenter.RecordedCanvases;
            if(canvases!=null)Consider(canvases.TryNearSurface(tip,out var canvasRay,out _),canvasRay);
            var teleop=presenter.Teleop;
            if(teleop!=null)Consider(teleop.TryNearSurface(tip,out var teleopRay,out _),teleopRay);
            var links=presenter.LinkPanel;
            if(links!=null)Consider(links.TryNearSurface(tip,out var linksRay,out _),linksRay);
            var spatial=presenter.points?.SpatialViews;
            if(spatial!=null)Consider(spatial.LookNearSurface(tip,out var lookRay,out _),lookRay);

            // Separate receivers can lie at different distances from the fingertip, including
            // panels without an active window controller, such as tutorial and verification UI.
            foreach(var panel in presenter.PlotPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.TextPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.AudioPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.TablePanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.GeoPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.StatePanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.BarPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.GraphPanels)ConsiderPanel(panel.transform);
            foreach(var panel in presenter.TensorPanels)ConsiderPanel(panel.transform);
            ConsiderPanel(presenter.SelectionPanel?.transform);

            ray=bestRay;
            hit=best;
            return !float.IsPositiveInfinity(nearest);
        }
    }
}
