using System;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    internal static class WorkspacePanelLayout
    {
        sealed class Rig {public float Yaw,Velocity,Radius,RadiusVelocity,CenterHeight;public int Frame=-1;public readonly Dictionary<string,Vector3> Slots=new Dictionary<string,Vector3>();public int Left,Right,Center;public readonly Dictionary<string,float> Heights=new Dictionary<string,float>();}
        static readonly Dictionary<MotionSystem,Rig> rigs=new Dictionary<MotionSystem,Rig>();
        static Rig Get(MotionSystem workspace)
        {
            if(!rigs.TryGetValue(workspace,out var rig)){rig=new Rig();rigs[workspace]=rig;var camera=Camera.main;var away=workspace.PanelOrigin-(camera!=null?camera.transform.position:workspace.PanelOrigin-Vector3.forward);rig.Yaw=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;rig.Radius=Mathf.Max(1.1f,workspace.theme.baseRadius*workspace.CircleScaleRatio+.45f);}
            if(rig.Frame!=Time.frameCount){rig.Frame=Time.frameCount;rig.Radius=Mathf.SmoothDamp(rig.Radius,Mathf.Max(1,(workspace.PanelDiscRadius>0?workspace.PanelDiscRadius:workspace.theme.baseRadius*workspace.CircleScaleRatio)+.45f),ref rig.RadiusVelocity,.8f,Mathf.Infinity,Time.unscaledDeltaTime);var camera=Camera.main;if(camera!=null){var away=workspace.PanelOrigin-camera.transform.position;float target=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;if(workspace.reducedMotion)rig.Yaw=target;else if(Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))>3||Mathf.Abs(rig.Velocity)>.01f)rig.Yaw=Mathf.SmoothDampAngle(rig.Yaw,target,ref rig.Velocity,1.5f,20,Time.unscaledDeltaTime);}}
            return rig;
        }
        internal static Quaternion Orientation(PanelGrabAnchor anchor){var id=anchor.PreferenceIdentity.ToLowerInvariant();bool center=anchor.ReservedSlot||anchor.ContentRole=="image"||anchor.ContentRole=="video"||anchor.ContentRole=="depth";return Heading(anchor.Workspace)*Quaternion.Euler(0,center?0:id.Contains("entities")?-25:25,0);}
        internal static Quaternion Heading(MotionSystem workspace)=>Quaternion.Euler(0,Get(workspace).Yaw,0);
        internal static void Reset(MotionSystem workspace){rigs.Remove(workspace);}
        internal static Vector3 Resolve(PanelGrabAnchor anchor)
        {
            if(!anchor.TargetVisible)return anchor.SourcePosition;var workspace=anchor.Workspace;var rig=Get(workspace);
            if(!rig.Slots.TryGetValue(anchor.DockGroup??anchor.PersistenceKey,out var slot))
            {
                var identity=anchor.PreferenceIdentity.ToLowerInvariant();var size=anchor.PhysicalSize;
                bool center=anchor.ReservedSlot||anchor.ContentRole=="image"||anchor.ContentRole=="video"||anchor.ContentRole=="depth";
                if(center){slot=new Vector3(0,.23f+rig.CenterHeight+size.y*.5f,rig.Radius);if(!anchor.ReservedSlot)rig.CenterHeight+=size.y+.08f;}
                else {bool left=identity.Contains("entities");int index=left?rig.Left++:rig.Right++;int row=index%2,column=index/2;string columnKey=(left?"left:":"right:")+column;rig.Heights.TryGetValue(columnKey,out float height);rig.Heights[columnKey]=height+size.y+.08f;float width=Mathf.Max(.6f,size.x+.08f);var side=Quaternion.Euler(0,left?-25:25,0);slot=new Vector3((left?-1:1)*(.33f+width*.5f),.23f+height+size.y*.5f,rig.Radius-.1f)+side*Vector3.right*((left?-1:1)*column*width);}
                slot.z-=rig.Radius;slot.y=Mathf.Max(slot.y,.23f+size.y*.5f);rig.Slots[anchor.DockGroup??anchor.PersistenceKey]=slot;
            }
            if(anchor.ReservedSlot)slot.y=Mathf.Max(.93f,.23f+rig.CenterHeight+anchor.PhysicalSize.y*.5f);
            if(anchor.PreferenceIdentity.ToLowerInvariant().Contains("entities"))slot.y=Mathf.Max(.9f,slot.y);
            return workspace.PanelOrigin+Heading(workspace)*(slot+Vector3.forward*rig.Radius);
        }
    }
}
