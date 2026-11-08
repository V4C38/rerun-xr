using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    internal static class WorkspacePanelLayout
    {
        sealed class Rig {public float Yaw,Velocity,Radius,RadiusVelocity,CenterHeight,TargetYaw,QuietSince;public bool Following,Admitted;public int Frame=-1;public readonly Dictionary<string,Vector3> Slots=new Dictionary<string,Vector3>();public int Left,Right,Center;public readonly Dictionary<string,float> Heights=new Dictionary<string,float>();}
        static readonly Dictionary<MotionSystem,Rig> rigs=new Dictionary<MotionSystem,Rig>();
        static Rig Get(MotionSystem workspace)
        {
            if(!rigs.TryGetValue(workspace,out var rig)){rig=new Rig();rigs[workspace]=rig;var camera=Camera.main;var away=workspace.PanelOrigin-(camera!=null?camera.transform.position:workspace.PanelOrigin-Vector3.forward);rig.Yaw=rig.TargetYaw=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;rig.Radius=Mathf.Max(1.1f,workspace.theme.baseRadius*workspace.CircleScaleRatio+.45f);}
            if(rig.Frame!=Time.frameCount){rig.Frame=Time.frameCount;bool admitted=workspace.SurfaceRevealReady;if(!admitted||!rig.Admitted){var eye=Camera.main;var away=workspace.PanelOrigin-(eye!=null?eye.transform.position:workspace.PanelOrigin-Vector3.forward);rig.Yaw=rig.TargetYaw=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;rig.Velocity=rig.RadiusVelocity=0;rig.Following=false;rig.Radius=Mathf.Max(1,(workspace.PanelDiscRadius>0?workspace.PanelDiscRadius:workspace.theme.baseRadius*workspace.CircleScaleRatio)+.45f);}rig.Admitted=admitted;rig.Radius=Mathf.SmoothDamp(rig.Radius,Mathf.Max(1,(workspace.PanelDiscRadius>0?workspace.PanelDiscRadius:workspace.theme.baseRadius*workspace.CircleScaleRatio)+.45f),ref rig.RadiusVelocity,.8f,Mathf.Infinity,Time.unscaledDeltaTime);var camera=Camera.main;if(camera!=null){var away=workspace.PanelOrigin-camera.transform.position;float target=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;if(!rig.Following&&Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))>=15)rig.Following=true;if(rig.Following){if(Mathf.Abs(Mathf.DeltaAngle(rig.TargetYaw,target))>.05f)rig.QuietSince=Time.unscaledTime;rig.TargetYaw=target;if(workspace.reducedMotion)rig.Yaw=target;else rig.Yaw=Mathf.SmoothDampAngle(rig.Yaw,target,ref rig.Velocity,2,12,Time.unscaledDeltaTime);if(Time.unscaledTime-rig.QuietSince>.5f&&Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))<.5f&&Mathf.Abs(rig.Velocity)<.5f)rig.Following=false;}}}
            return rig;
        }
        internal static Quaternion Orientation(PanelGrabAnchor anchor){var id=anchor.PreferenceIdentity.ToLowerInvariant();bool center=anchor.DefaultStack==null&&(anchor.ReservedSlot||anchor.ContentRole=="image"||anchor.ContentRole=="video"||anchor.ContentRole=="depth");return Heading(anchor.Workspace)*Quaternion.Euler(0,center?0:id.Contains("entities")?-25:25,0);}
        internal static Quaternion Heading(MotionSystem workspace)=>Quaternion.Euler(0,Get(workspace).Yaw,0);
        internal static void Reset(MotionSystem workspace){rigs.Remove(workspace);}
        internal static Vector3 Resolve(PanelGrabAnchor anchor)
        {
            if(!anchor.TargetVisible)return anchor.SourcePosition;var workspace=anchor.Workspace;var rig=Get(workspace);
            if(anchor.DefaultStack!=null){
                var members=PanelGrabAnchor.Active.Where(a=>a!=null&&a.Workspace==workspace&&a.DefaultStack==anchor.DefaultStack&&a.TargetVisible).Append(anchor).Distinct().OrderBy(a=>a.DefaultStackOrder).ToArray();
                var key="stack:"+anchor.DefaultStack;
                if(!rig.Slots.TryGetValue(key,out var column)){
                    float width=Mathf.Max(.6f,members.Max(a=>a.PhysicalSize.x)+.08f);int index=(rig.Right+1)/2;rig.Right=index*2+2;
                    column=new Vector3(.414625f+width*.5f,0,-.1f)+Quaternion.Euler(0,25,0)*Vector3.right*(index*width);rig.Slots[key]=column;
                }
                float height=.15f;foreach(var member in members){float bottom=member.DockBottomOutset;var size=member.PhysicalSize;if(member==anchor)return workspace.PanelOrigin+Heading(workspace)*(column+new Vector3(0,height+bottom+size.y*.5f,rig.Radius));height+=bottom+size.y+.024f;}
            }
            if(anchor.PreferenceIdentity.ToLowerInvariant().Contains("entities")){
                var size=anchor.PhysicalSize;float x=-.414625f-Mathf.Max(.6f,size.x+.08f)/2;
                return workspace.PanelOrigin+Heading(workspace)*new Vector3(x,.15f+anchor.DockBottomOutset+size.y/2,rig.Radius-.1f);
            }
            if(!rig.Slots.TryGetValue(anchor.DockGroup??anchor.PersistenceKey,out var slot))
            {
                var identity=anchor.PreferenceIdentity.ToLowerInvariant();var size=anchor.PhysicalSize;float bottom=anchor.DockBottomOutset;
                bool center=anchor.DefaultStack==null&&(anchor.ReservedSlot||anchor.ContentRole=="image"||anchor.ContentRole=="video"||anchor.ContentRole=="depth");
                if(center){slot=new Vector3(0,.15f+bottom+rig.CenterHeight+size.y*.5f,rig.Radius);if(!anchor.ReservedSlot)rig.CenterHeight+=size.y+bottom+.024f;}
                else {bool left=identity.Contains("entities");int index=left?rig.Left++:rig.Right++;int row=index%2,column=index/2;string columnKey=(left?"left:":"right:")+column;rig.Heights.TryGetValue(columnKey,out float height);rig.Heights[columnKey]=height+size.y+bottom+.024f;float width=Mathf.Max(.6f,size.x+.08f);var side=Quaternion.Euler(0,left?-25:25,0);slot=new Vector3((left?-1:1)*(.414625f+width*.5f),.15f+bottom+height+size.y*.5f,rig.Radius-.1f)+side*Vector3.right*((left?-1:1)*column*width);}
                slot.z-=rig.Radius;slot.y=Mathf.Max(slot.y,.15f+bottom+size.y*.5f);rig.Slots[anchor.DockGroup??anchor.PersistenceKey]=slot;
            }
            slot.y=Mathf.Max(slot.y,.15f+anchor.DockBottomOutset+anchor.PhysicalSize.y*.5f);
            if(anchor.ReservedSlot)slot.y=.15f+anchor.DockBottomOutset+rig.CenterHeight+anchor.PhysicalSize.y*.5f;
            return workspace.PanelOrigin+Heading(workspace)*(slot+Vector3.forward*rig.Radius);
        }
    }
}
