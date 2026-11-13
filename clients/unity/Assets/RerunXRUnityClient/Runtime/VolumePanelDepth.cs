using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    // A private volume input: ordinary UI keeps its transparency/depth behavior.
    internal static class VolumePanelDepth
    {
        static readonly HashSet<Graphic> overlays=new HashSet<Graphic>();
        static readonly Dictionary<Graphic,PanelWindowController> worldControls=new Dictionary<Graphic,PanelWindowController>();
        static readonly List<Graphic> obsoleteControls=new List<Graphic>();
        internal static void RegisterWorldControl(Graphic graphic,PanelWindowController owner){if(graphic!=null&&owner!=null)worldControls[graphic]=owner;}
        internal static void RegisterOverlay(Graphic graphic){if(graphic!=null)overlays.Add(graphic);}
        internal sealed class Draw
        {
            internal Mesh Mesh;internal Matrix4x4 Matrix;internal MaterialPropertyBlock Properties;
        }
        internal static List<Draw> Capture(Camera camera)
        {
            var draws=new List<Draw>();
            void Add(Graphic graphic,bool overlay)
            {
                if(graphic==null||!graphic.isActiveAndEnabled||graphic.canvas==null||!graphic.canvas.isActiveAndEnabled||graphic.canvasRenderer.cull||(camera.cullingMask&(1<<graphic.gameObject.layer))==0)return;
                float opacity=graphic.canvasRenderer.GetInheritedAlpha();
                // Fading/translucent world panels must not become opaque occluders.
                if(opacity*(graphic.color.a)<(overlay?.001f:.999f))return;
                var draw=VolumeDepthSurface.Capture(graphic,overlay,opacity);if(draw!=null)draws.Add(draw);
            }
            foreach(var chrome in RerunPanelChrome.Active){
                if(chrome==null||!chrome.isActiveAndEnabled)continue;
                var anchor=chrome.GetComponent<PanelGrabAnchor>();
                var window=chrome.GetComponent<PanelWindowController>();
                if(anchor?.Workspace==null||window!=null&&(window.Closed||window.Minimized))continue;
                Add(chrome.DepthSurface,false);Add(chrome.DepthTitle,false);Add(chrome.DepthWell,false);
            }
            obsoleteControls.Clear();
            foreach(var pair in worldControls){if(pair.Key==null||pair.Value==null){obsoleteControls.Add(pair.Key);continue;}if(pair.Value.DepthControlsVisible)Add(pair.Key,false);}
            foreach(var graphic in obsoleteControls)worldControls.Remove(graphic);
            overlays.RemoveWhere(graphic=>graphic==null);
            foreach(var graphic in overlays)if(graphic.gameObject.layer!=NarrativeBackdropFeature.Layer)Add(graphic,true);
            return draws;
        }
    }
}
