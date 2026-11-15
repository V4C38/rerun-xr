using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    public enum PanelSeat { Auxiliary,Overview,PrimaryImage,Entities }

    internal static class WorkspacePanelLayout
    {
        sealed class Rig {public float Yaw,Velocity,Radius,RadiusVelocity,TargetYaw,QuietSince;public bool Following,Admitted;public int Frame=-1;}
        static float PlatformRadius(MotionSystem workspace)=>workspace.SpatialPresentation?.Initialized==true&&workspace.SpatialPresentation.PresentedClip.Radius>.000001f?workspace.SpatialPresentation.PresentedClip.Radius:workspace.theme.baseRadius;
        static readonly Dictionary<MotionSystem,Rig> rigs=new Dictionary<MotionSystem,Rig>();
        static Rig Get(MotionSystem workspace)
        {
            if(!rigs.TryGetValue(workspace,out var rig)){rig=new Rig();rigs[workspace]=rig;var camera=Camera.main;var away=workspace.PanelOrigin-(camera!=null?camera.transform.position:workspace.PanelOrigin-Vector3.forward);rig.Yaw=rig.TargetYaw=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;rig.Radius=Mathf.Max(1.1f,PlatformRadius(workspace)+.45f);}
            if(rig.Frame!=Time.frameCount)
            {
                rig.Frame=Time.frameCount;
                // Menu suspension is temporary. Retain the settled rig so closing
                // and reopening do not re-seat every panel around a different eye pose.
                if(workspace.MenuSuspended||!workspace.SurfaceRevealReady)return rig;
                rig.Admitted=true;
                rig.Radius=Mathf.SmoothDamp(rig.Radius,Mathf.Max(1,PlatformRadius(workspace)+.45f),ref rig.RadiusVelocity,.8f,Mathf.Infinity,Time.unscaledDeltaTime);
                var camera=Camera.main;
                if(camera!=null)
                {
                    var away=workspace.PanelOrigin-camera.transform.position;
                    float target=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;
                    if(!rig.Following&&Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))>=15)rig.Following=true;
                    if(rig.Following)
                    {
                        if(Mathf.Abs(Mathf.DeltaAngle(rig.TargetYaw,target))>.05f)rig.QuietSince=Time.unscaledTime;
                        rig.TargetYaw=target;
                        if(workspace.reducedMotion)rig.Yaw=target;
                        else rig.Yaw=Mathf.SmoothDampAngle(rig.Yaw,target,ref rig.Velocity,2,12,Time.unscaledDeltaTime);
                        if(Time.unscaledTime-rig.QuietSince>.5f&&Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))<.5f&&Mathf.Abs(rig.Velocity)<.5f)rig.Following=false;
                    }
                }
            }
            return rig;
        }
        internal static Quaternion Orientation(PanelGrabAnchor anchor)=>Heading(anchor.Workspace)*Quaternion.Euler(0,anchor.Seat==PanelSeat.Entities?-25:anchor.Seat==PanelSeat.Auxiliary?25:0,0);
        internal static Quaternion Heading(MotionSystem workspace)=>Quaternion.Euler(0,Get(workspace).Yaw,0);
        internal static void Reset(MotionSystem workspace){rigs.Remove(workspace);}
        internal static Vector3 Resolve(PanelGrabAnchor anchor)
        {
            if(!anchor.TargetVisible)return anchor.SourcePosition;
            var workspace=anchor.Workspace;var rig=Get(workspace);
            var admitted=PanelGrabAnchor.Active.Where(a=>a!=null&&a.Workspace==workspace&&a.TargetVisible&&a.gameObject.activeInHierarchy&&a.GetComponent<RerunPanelChrome>()!=null).Append(anchor).Distinct().ToArray();
            var primary=admitted.Where(a=>a.Seat==PanelSeat.PrimaryImage).OrderBy(a=>a.PersistenceKey,StringComparer.Ordinal).FirstOrDefault();
            float primaryHeight=primary!=null?primary.PhysicalSize.y+primary.DockBottomOutset+.024f:0;
            var size=anchor.PhysicalSize;float bottom=anchor.DockBottomOutset;Vector3 slot;
            if(anchor.Seat==PanelSeat.PrimaryImage)slot=new Vector3(0,.15f+bottom+size.y*.5f,rig.Radius);
            else if(anchor.Seat==PanelSeat.Overview)slot=new Vector3(0,.15f+primaryHeight+bottom+size.y*.5f,rig.Radius);
            else if(anchor.Seat==PanelSeat.Entities){float centerHalf=admitted.Where(a=>a.Seat==PanelSeat.PrimaryImage||a.Seat==PanelSeat.Overview).Select(a=>a.PhysicalSize.x*.5f).DefaultIfEmpty(.334625f).Max();slot=new Vector3(-centerHalf-.08f-size.x*.5f,.15f+bottom+size.y*.5f,rig.Radius-.1f);}
            else{
                // Tabs share a logical seat. Every other auxiliary gets a stable
                // right-side seat, independent of creation order and data class.
                string key=anchor.DockGroup??anchor.PersistenceKey;
                var groups=admitted.Where(a=>a.Seat==PanelSeat.Auxiliary).GroupBy(a=>a.DockGroup??a.PersistenceKey).OrderBy(g=>g.Key,StringComparer.Ordinal).ToArray();
                int index=Array.FindIndex(groups,g=>g.Key==key);int column=Math.Max(0,index)/2,row=Math.Max(0,index)%2;
                float centerHalf=admitted.Where(a=>a.Seat==PanelSeat.PrimaryImage||a.Seat==PanelSeat.Overview).Select(a=>a.PhysicalSize.x*.5f).DefaultIfEmpty(.334625f).Max();
                float x=centerHalf+.08f,height=0;
                for(int c=0;c<=column;c++){float width=groups.Skip(c*2).Take(2).SelectMany(g=>g).Select(a=>a.PhysicalSize.x).DefaultIfEmpty(size.x).Max();if(c==column)x+=width*.5f;else x+=width+.08f;}
                if(row>0)height=groups[column*2].Max(a=>a.PhysicalSize.y+a.DockBottomOutset)+.024f;
                slot=new Vector3(x,.15f+height+bottom+size.y*.5f,rig.Radius-.1f);
            }
            return workspace.PanelOrigin+Heading(workspace)*slot;
        }
    }
}
