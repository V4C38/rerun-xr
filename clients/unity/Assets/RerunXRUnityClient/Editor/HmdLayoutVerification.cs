using System;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class HmdLayoutVerification
    {
        public static void Run()
        {
            var bounds=TimelinePanel.ControlBounds.Where(p=>p.Value.width>0&&p.Value.height>0).ToArray();
            foreach(var item in bounds)
            {
                if(!TimelinePanel.PanelRect.Contains(item.Value.min)||!TimelinePanel.PanelRect.Contains(item.Value.max-Vector2.one*.001f))throw new InvalidOperationException("Timeline target outside panel: "+item.Key);
                foreach(var other in bounds)if(item.Key!=other.Key&&item.Value.Overlaps(other.Value))throw new InvalidOperationException("Overlapping targets: "+item.Key+" / "+other.Key);
            }
            if(TimelinePanel.PanelSize.y!=210)throw new InvalidOperationException("Timeline height regression");
            Debug.Log("RERUN_XR_HMD_LAYOUT_PASS "+bounds.Length+" disjoint controls");
            PanelWindowVerification.Run();
        }
    }
}
