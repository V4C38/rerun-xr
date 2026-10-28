using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    // A bounded, deterministic flow layout. User positions are obstacles, never solver outputs.
    internal static class WorkspacePanelLayout
    {
        static float cachedYaw,cachedScale;static Vector3 cachedOrigin;
        static MotionSystem cachedWorkspace;static int cachedFrame=-1,cachedCount=-1;
        static readonly Dictionary<PanelGrabAnchor,Vector3> positions=new Dictionary<PanelGrabAnchor,Vector3>();
        internal static Vector3 Resolve(PanelGrabAnchor anchor)
        {
            var workspace=anchor.Workspace;
            var facing=Quaternion.Euler(0,workspace.LayoutYaw,0);
            var origin=workspace.transform.position;
            var all=PanelGrabAnchor.Active.Where(a=>a!=null&&a.Workspace==workspace&&a.TargetVisible&&a.Driver.role!=MotionRole.Timeline).OrderBy(a=>a.PersistenceKey,StringComparer.Ordinal).ToList();
            if(cachedWorkspace==workspace&&cachedCount==all.Count&&cachedYaw==workspace.LayoutYaw&&cachedScale==workspace.targetScale&&cachedOrigin==origin&&(cachedFrame==Time.frameCount||all.Any(a=>a.Grabbed))&&positions.TryGetValue(anchor,out var cached))return cached;
            cachedYaw=workspace.LayoutYaw;cachedScale=workspace.targetScale;cachedOrigin=origin;cachedWorkspace=workspace;cachedFrame=Time.frameCount;cachedCount=all.Count;positions.Clear();
            var entries=all.Find(a=>a.PreferenceIdentity=="arc-v2:entities");
            var automatic=all.Where(a=>!a.ManualPlacement&&!a.ReservedSlot&&a!=entries).ToList();
            var radius=Mathf.Max(workspace.theme.mapDistance+workspace.theme.baseRadius*workspace.CircleScaleRatio,all.Count>0?all.Max(a=>a.PhysicalSize.x+.08f)*2.8f:1.1f);
            radius=Mathf.Round(radius/.02f)*.02f;
            var occupied=new List<Bounds>();
            foreach(var a in all.Where(a=>a.ManualPlacement))occupied.Add(new Bounds(Quaternion.Inverse(facing)*(a.transform.position-origin),new Vector3(a.PhysicalSize.x+.08f,a.PhysicalSize.y+.08f,.15f)));
            Vector3 answer=anchor.transform.position;
            var ordered=new List<PanelGrabAnchor>();if(entries!=null&&!entries.ManualPlacement)ordered.Add(entries);
            ordered.AddRange(all.Where(a=>a.ReservedSlot&&!a.ManualPlacement));ordered.AddRange(automatic);
            int left=0,right=0;
            foreach(var a in ordered)
            {
                var size=a.PhysicalSize;Vector3 p;
                if(a.ReservedSlot)p=new Vector3(0,.15f+size.y/2,radius);
                else
                {
                    bool useLeft=a==entries||left<=right;int index=useLeft?left++:right++;
                    float angle=(useLeft?-1:1)*(20+index%3*25)*Mathf.Deg2Rad;
                    float r=Mathf.Max(radius,(size.x+.08f)*2);
                    p=new Vector3(Mathf.Sin(angle)*r,.3f+index/3*(size.y+.12f),-workspace.theme.mapDistance+Mathf.Cos(angle)*r);
                }
                var box=new Bounds(p,new Vector3(size.x+.08f,size.y+.08f,.15f));
                for(int attempt=0;attempt<128&&occupied.Any(b=>b.Intersects(box));attempt++) {p.y+=.04f;box.center=p;}
                occupied.Add(box);positions[a]=origin+facing*p;if(a==anchor)answer=positions[a];
            }
            return answer;
        }
    }
}
