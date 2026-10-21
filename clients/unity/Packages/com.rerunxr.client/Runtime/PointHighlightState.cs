#nullable enable
using System;
namespace RerunXR.Client
{
    /// <summary>Selection links original source IDs across views; hover belongs to one view.
    /// Neither state is keyed by immutable shared blob IDs or delivered point indices.</summary>
    public sealed class PointHighlightState
    {
        public uint? SelectedSource {get;private set;} public PresentationKey? Hovered {get;private set;} double hoverUntil;
        public void Select(PresentationKey? key)=>SelectedSource=key?.EntityIndex;
        public void Hover(PresentationKey key,double now,double lifetime=.6){if(double.IsNaN(now)||double.IsInfinity(now)||double.IsNaN(lifetime)||double.IsInfinity(lifetime)||lifetime<=0||lifetime>1)throw new ArgumentOutOfRangeException();Hovered=key;hoverUntil=now+lifetime;}
        public PresentationKey? HoveredAt(double now)=>Hovered.HasValue&&now<=hoverUntil?Hovered:null;
        public int Index(PresentationKey key,double now)=>SelectedSource==key.EntityIndex?2:Hovered.HasValue&&Hovered.Value.Equals(key)&&now<=hoverUntil?1:0;
        public void ClearHover(){Hovered=null;hoverUntil=0;}
        public void Reset(){SelectedSource=null;ClearHover();}
    }
}
