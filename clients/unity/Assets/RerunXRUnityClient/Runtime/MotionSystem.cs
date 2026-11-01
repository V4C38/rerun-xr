using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    public enum WorkspaceVisibility { Hidden, Opening, Shown, Closing }
    public enum MotionRole { Workspace, Panel, Timeline, Wrist }
    /// <summary>The sole writer of an animated anchor's position, rotation and scale.</summary>
    public sealed class MotionSystem : MonoBehaviour
    {
        public RerunTheme theme;
        public Vector3 targetPosition;
        public float targetYaw, targetScale = 1;
        public float PanelAnchorReferenceScale;public float PanelDiscRadius;
        public bool HasScalePivot;public Vector3 ScalePivotLocal;bool settlingScalePivot;
        public bool HasLayoutCenter;public Vector3 LayoutCenter;
        public Vector3 PanelOrigin=>HasLayoutCenter?LayoutCenter:transform.position;
        public float LayoutYaw;public bool LayoutYawInitialized;
        public float CircleScaleRatio => PanelAnchorReferenceScale>0 ? (targetScale/PanelAnchorReferenceScale+1)*.5f : 1;
        public bool requested, manipulating, reducedMotion;
        // Panels follow positional manipulation directly while their facing turn settles independently.
        public bool smoothRotationWhileManipulating;bool havePresentedPose;
        public bool ContentReady=true;
        public MotionRole role;
        public Quaternion targetRotation=Quaternion.identity;
        bool fullRotation;
        readonly QuaternionSpring rotation=new QuaternionSpring();
        public int order, panelCount;
        public float Opacity => (float)fade.Value;
        public WorkspaceVisibility Visibility => requested
            ? (fade.AtRest && fade.Value >= .999 ? WorkspaceVisibility.Shown : WorkspaceVisibility.Opening)
            : (fade.AtRest && fade.Value <= .001 ? WorkspaceVisibility.Hidden : WorkspaceVisibility.Closing);
        public bool PoseAtRest => x.AtRest && y.AtRest && z.AtRest && yaw.AtRest && scale.AtRest && (!fullRotation || rotation.AtRest);
        public bool RotationAtRest => !fullRotation || rotation.AtRest;
        public bool Interactive => requested && Opacity > .05f;
        readonly Spring x = new Spring(), y = new Spring(), z = new Spring(), yaw = new Spring(), scale = new Spring(1), fade = new Spring();
        double last, transition;
        bool initialized, observedRequest;
        public void ConfigureChoreography(MotionRole value, int index = 0, int count = 0) { role=value; order=Mathf.Max(0,index); panelCount=Mathf.Max(0,count); }
        public void SetReducedMotion(bool value) { reducedMotion=value; }
        public void SetTargetPose(Vector3 position, float angle, float size) { targetPosition=position; targetYaw=angle; targetScale=size; fullRotation=false; }
        public void SetFullPose(Vector3 position,Quaternion orientation,float size){targetPosition=position;targetRotation=orientation;targetYaw=orientation.eulerAngles.y;targetScale=size;fullRotation=true;}
        public void SnapFacing(Quaternion facing){targetRotation=facing;fullRotation=true;rotation.Reset(facing);transform.rotation=facing;}
        public void SetInitialScale(float value)
        {
            targetScale=value;
            if (!initialized || Visibility==WorkspaceVisibility.Hidden) {scale.Value=scale.Target=value;scale.Velocity=0;}
        }
        /// <summary>Prepare a newly resident scene while its renderers are still disabled.
        /// The separate base anchor keeps its existing loading presentation.</summary>
        public void PrepareContentReveal()
        {
            var orientation=fullRotation?targetRotation:Quaternion.Euler(0,targetYaw,0);
            var offset=reducedMotion || theme==null?Vector3.zero:role==MotionRole.Panel?orientation*Vector3.forward*theme.motionPanelDistance:role==MotionRole.Workspace?Vector3.down*theme.motionAppearY:Vector3.zero;
            var size=reducedMotion || theme==null?1:role==MotionRole.Panel?theme.motionPanelScale:theme.motionAppearScale;
            var position=targetPosition+offset;
            x.Value=x.Target=position.x;y.Value=y.Target=position.y;z.Value=z.Target=position.z;
            yaw.Value=yaw.Target=targetYaw;scale.Value=scale.Target=targetScale*size;
            x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;
            fade.Value=fade.Target=fade.Velocity=0;
            rotation.Reset(targetRotation);initialized=true;
            last=transition=Time.realtimeSinceStartupAsDouble;observedRequest=requested;
            transform.SetPositionAndRotation(position,fullRotation?rotation.Value:orientation);
            transform.localScale=Vector3.one*(float)scale.Value;
        }
        void OnEnable() { last=Time.realtimeSinceStartupAsDouble; Application.onBeforeRender+=Advance; }
        void OnDisable() { Application.onBeforeRender-=Advance; }
        public void HideImmediately(){requested=observedRequest=false;fade.Value=fade.Target=fade.Velocity=0;manipulating=false;}
        public void SnapPose(Vector3 position,Quaternion facing,float size)
        {
            SetFullPose(position,facing,size);x.Value=x.Target=position.x;y.Value=y.Target=position.y;z.Value=z.Target=position.z;yaw.Value=yaw.Target=targetYaw;scale.Value=scale.Target=size;
            x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;rotation.Reset(facing);initialized=true;havePresentedPose=true;last=Time.realtimeSinceStartupAsDouble;
            transform.SetPositionAndRotation(position,facing);transform.localScale=Vector3.one*size;
        }
        public void Place(Vector3 position, float angle)
        {
            targetPosition=position;targetYaw=angle;if(role==MotionRole.Workspace&&!LayoutYawInitialized){LayoutYaw=angle;LayoutYawInitialized=true;}
            if (initialized && Visibility!=WorkspaceVisibility.Hidden) return;
            var start=position;
            if(theme!=null && !reducedMotion)start+=role==MotionRole.Panel ? (fullRotation?targetRotation:Quaternion.Euler(0,angle,0))*Vector3.forward*theme.motionPanelDistance : role==MotionRole.Workspace ? Vector3.down*theme.motionAppearY : Vector3.zero;
            x.Value=start.x;x.Target=position.x;y.Value=start.y;y.Target=position.y;z.Value=start.z;z.Target=position.z;
            yaw.Value=yaw.Target=angle;x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=0;
            if(fullRotation)rotation.Reset(targetRotation);
            initialized=true;
        }
        void LateUpdate() { Advance(); }
        [BeforeRenderOrder(100)]
        void Advance() { EvaluateAt(Time.realtimeSinceStartupAsDouble); }
        /// <summary>Deterministic clock entry point for editor verification and before-render evaluation.</summary>
        public void EvaluateAt(double now)
        {
            if(theme==null)return;
            if(now<last)last=now;
            var dt=System.Math.Min(now-last,.1);last=now;
            if(requested!=observedRequest){observedRequest=requested;transition=now;}
            if(!initialized){Place(targetPosition,targetYaw);scale.Value=scale.Target=targetScale;scale.Velocity=0;rotation.Reset(targetRotation);}
            var delay=reducedMotion?0:requested
                ? (role==MotionRole.Panel ? order*theme.motionPanelStagger : role==MotionRole.Timeline ? Mathf.Max(0,panelCount-1)*theme.motionPanelStagger+theme.motionTimelineDelay : 0)
                : role==MotionRole.Workspace ? theme.motionMapExitDelay : 0;
            var active=now-transition>=delay;
            if(active)fade.Target=requested?1:0;
            var response=manipulating ? .55f : role==MotionRole.Wrist?theme.motionManipulate:requested?(role==MotionRole.Panel||role==MotionRole.Timeline?1.2f:theme.settle):theme.exit;
            var f=(float)fade.Value;
            var orientation=fullRotation?targetRotation:Quaternion.Euler(0,targetYaw,0);
            var offset=Vector3.zero;var size=1f;
            if(!reducedMotion)
            {
                if(requested)
                {
                    offset=role==MotionRole.Panel ? orientation*Vector3.forward*(theme.motionPanelDistance*(1-f)) : role==MotionRole.Workspace ? Vector3.down*(theme.motionAppearY*(1-f)) : Vector3.zero;
                    size=Mathf.Lerp(role==MotionRole.Panel?theme.motionPanelScale:theme.motionAppearScale,1,f);
                }
                else {offset=orientation*Vector3.forward*(theme.motionExitDistance*(1-f));size=Mathf.Lerp(theme.motionExitScale,1,f);}
            }
            x.Target=targetPosition.x+offset.x;y.Target=targetPosition.y+offset.y;z.Target=targetPosition.z+offset.z;
            yaw.Target=yaw.Value+Mathf.DeltaAngle((float)yaw.Value,targetYaw);scale.Target=targetScale*size;
            if(role==MotionRole.Workspace&&manipulating&&Mathf.Abs((float)scale.Value-targetScale)>.000001f)settlingScalePivot=true;
            if(reducedMotion || manipulating)
            {
                // Reduced motion removes all decorative pose animation, including retarget easing.
                x.Value=x.Target;y.Value=y.Target;z.Value=z.Target;yaw.Value=yaw.Target;if(reducedMotion||role!=MotionRole.Workspace)scale.Value=scale.Target;else scale.Step(dt,Mathf.Lerp(.12f,.25f,Mathf.Clamp01((targetScale/Mathf.Max(.000001f,PanelAnchorReferenceScale)-1)/3)));
                x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=0;if(reducedMotion||role!=MotionRole.Workspace)scale.Velocity=0;
            }
            else {x.Step(dt,response);y.Step(dt,response);z.Step(dt,response);yaw.Step(dt,response);scale.Step(dt,response);}
            if(fullRotation){if(reducedMotion || manipulating&&!smoothRotationWhileManipulating)rotation.Reset(targetRotation);else rotation.Step(targetRotation,dt,role==MotionRole.Panel||role==MotionRole.Timeline?theme.panelFacingSettle:response);}
            fade.Step(dt,reducedMotion?theme.motionReduced:requested?theme.settle:theme.exit);
            var poseRotation=fullRotation?rotation.Value:Quaternion.Euler(0,(float)yaw.Value,0);var posePosition=new Vector3((float)x.Value,(float)y.Value,(float)z.Value);
            if(role==MotionRole.Workspace&&HasScalePivot&&settlingScalePivot){posePosition+=poseRotation*(ScalePivotLocal*(targetScale-(float)scale.Value));if(scale.AtRest)settlingScalePivot=false;}
            if(!reducedMotion&&havePresentedPose&&!manipulating&&(role==MotionRole.Panel||role==MotionRole.Timeline))posePosition=Vector3.MoveTowards(transform.position,posePosition,.8f*(float)dt);havePresentedPose=true;
            transform.SetPositionAndRotation(posePosition,poseRotation);
            transform.localScale=Vector3.one*(float)scale.Value;
        }
    }
}
