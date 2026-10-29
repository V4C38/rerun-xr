using System;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    internal static class WorkspacePanelLayout
    {
        sealed class Rig {public float Yaw,Velocity,Radius;public int Frame=-1;public readonly Dictionary<string,Vector3> Slots=new Dictionary<string,Vector3>();public int Left,Right,Center;}
        static readonly Dictionary<MotionSystem,Rig> rigs=new Dictionary<MotionSystem,Rig>();
        static Rig Get(MotionSystem workspace)
        {
            if(!rigs.TryGetValue(workspace,out var rig)){rig=new Rig();rigs[workspace]=rig;var camera=Camera.main;var away=workspace.PanelOrigin-(camera!=null?camera.transform.position:workspace.PanelOrigin-Vector3.forward);rig.Yaw=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;rig.Radius=Mathf.Max(1.1f,workspace.theme.baseRadius*workspace.CircleScaleRatio+.45f);}
            if(rig.Frame!=Time.frameCount){rig.Frame=Time.frameCount;var camera=Camera.main;if(camera!=null){var away=workspace.PanelOrigin-camera.transform.position;float target=Mathf.Atan2(away.x,away.z)*Mathf.Rad2Deg;if(workspace.reducedMotion)rig.Yaw=target;else if(Mathf.Abs(Mathf.DeltaAngle(rig.Yaw,target))>3||Mathf.Abs(rig.Velocity)>.01f)rig.Yaw=Mathf.SmoothDampAngle(rig.Yaw,target,ref rig.Velocity,1,30,Time.unscaledDeltaTime);}}
            return rig;
        }
        internal static Quaternion Orientation(PanelGrabAnchor anchor){var id=anchor.PreferenceIdentity.ToLowerInvariant();bool center=anchor.ReservedSlot||id.Contains("image")||id.Contains("video")||id.Contains("depth");return Heading(anchor.Workspace)*Quaternion.Euler(0,center?0:id.Contains("entities")?-35:35,0);}
        internal static Quaternion Heading(MotionSystem workspace)=>Quaternion.Euler(0,Get(workspace).Yaw,0);
        internal static void Reset(MotionSystem workspace){rigs.Remove(workspace);}
        internal static Vector3 Resolve(PanelGrabAnchor anchor)
        {
            if(!anchor.TargetVisible)return anchor.SourcePosition;var workspace=anchor.Workspace;var rig=Get(workspace);
            if(!rig.Slots.TryGetValue(anchor.DockGroup??anchor.PersistenceKey,out var slot))
            {
                var identity=anchor.PreferenceIdentity.ToLowerInvariant();var size=anchor.PhysicalSize;
                bool center=anchor.ReservedSlot||identity.Contains("image")||identity.Contains("video")||identity.Contains("depth");
                if(center){int index=anchor.ReservedSlot?0:++rig.Center;slot=new Vector3(0,anchor.ReservedSlot?.93f:.45f-(index-1)*.45f,rig.Radius);}
                else {bool left=identity.Contains("entities");int index=left?rig.Left++:rig.Right++;int row=index%2,column=index/2;float width=Mathf.Max(.6f,size.x+.08f);var side=Quaternion.Euler(0,left?-35:35,0);slot=new Vector3((left?-1:1)*(.65f+width*.5f),.72f-row*Mathf.Max(.4f,size.y+.08f),rig.Radius-.24f)+side*Vector3.right*((left?-1:1)*column*width);}
                rig.Slots[anchor.DockGroup??anchor.PersistenceKey]=slot;
            }
            return workspace.PanelOrigin+Heading(workspace)*slot;
        }
    }
}
