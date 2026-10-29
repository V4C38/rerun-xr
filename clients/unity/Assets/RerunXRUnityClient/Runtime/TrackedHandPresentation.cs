using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Hands;
namespace RerunXR.Presentation
{
    // Invisible joint envelopes write depth; the displayed hands remain passthrough.
    public sealed class TrackedHandPresentation:MonoBehaviour
    {
        readonly List<XRHandSubsystem> systems=new List<XRHandSubsystem>();
        readonly Matrix4x4[] joints=new Matrix4x4[54],bones=new Matrix4x4[52];
        Mesh sphere,capsule;Material material;
        Mesh Primitive(PrimitiveType type){var obj=GameObject.CreatePrimitive(type);var mesh=obj.GetComponent<MeshFilter>().sharedMesh;obj.SetActive(false);Destroy(obj);return mesh;}
        void Start(){material=new Material(Resources.Load<Shader>("XRHands/HandOcclusion")){enableInstancing=true};sphere=Primitive(PrimitiveType.Sphere);capsule=Primitive(PrimitiveType.Capsule);}
        void LateUpdate()
        {
            var camera=Camera.main;if(camera==null||material==null)return;
            SubsystemManager.GetSubsystems(systems);var system=systems.Find(s=>s.running);if(system==null)return;
            int jointCount=0,boneCount=0;
            for(int side=0;side<2;side++)
            {
                var hand=side==0?system.leftHand:system.rightHand;if(!hand.isTracked)continue;
                if(hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm))
                {
                    float width=.075f,length=.09f;
                    if(hand.GetJoint(XRHandJointID.IndexProximal).TryGetPose(out var a)&&hand.GetJoint(XRHandJointID.LittleProximal).TryGetPose(out var b))width=Mathf.Clamp(Vector3.Distance(a.position,b.position),.055f,.11f);
                    if(hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist)&&hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middle))length=Mathf.Clamp(Vector3.Distance(wrist.position,middle.position),.065f,.13f);
                    var origin=camera.transform.parent;
                    joints[jointCount++]=Matrix4x4.TRS(origin.TransformPoint(palm.position),origin.rotation*palm.rotation,new Vector3(width*.9f,.018f,length*.9f));
                }
                for(int index=1;index<=26;index++)
                {
                    var joint=hand.GetJoint((XRHandJointID)index);if(!joint.TryGetPose(out var pose))continue;
                    var position=camera.transform.parent.TransformPoint(pose.position);
                    float radius=joint.TryGetRadius(out var measured)?Mathf.Clamp(measured,.004f,.018f):.007f;
                    joints[jointCount++]=Matrix4x4.TRS(position,Quaternion.identity,Vector3.one*(radius*1.5f));
                    int previous=index==3||index==7||index==12||index==17||index==22?1:index-1;
                    if(index<=2||!hand.GetJoint((XRHandJointID)previous).TryGetPose(out var before))continue;
                    var from=camera.transform.parent.TransformPoint(before.position);var delta=position-from;
                    bones[boneCount++]=Matrix4x4.TRS((from+position)*.5f,Quaternion.FromToRotation(Vector3.up,delta),new Vector3(radius*1.5f,delta.magnitude*.5f+radius*.5f,radius*1.5f));
                }
            }
            if(jointCount>0)Graphics.DrawMeshInstanced(sphere,0,material,joints,jointCount,null,ShadowCastingMode.Off,false,0,camera);
            if(boneCount>0)Graphics.DrawMeshInstanced(capsule,0,material,bones,boneCount,null,ShadowCastingMode.Off,false,0,camera);
        }
        void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
