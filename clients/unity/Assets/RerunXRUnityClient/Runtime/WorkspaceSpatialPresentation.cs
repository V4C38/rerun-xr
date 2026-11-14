using UnityEngine;

namespace RerunXR.Presentation
{
    public enum WorkspaceGrabRegion { Center, Edge }

    public readonly struct WorkspaceCircleClipSnapshot
    {
        public static readonly WorkspaceCircleClipSnapshot Disabled=default;
        public readonly Vector3 Center, Normal;
        public readonly float Radius;
        public readonly bool Enabled;
        public readonly long Revision;
        public WorkspaceCircleClipSnapshot(Vector3 center,Vector3 normal,float radius,bool enabled,long revision)
        {Center=center;Normal=normal;Radius=radius;Enabled=enabled;Revision=revision;}
        public bool ContainsWorldPoint(Vector3 point)=>!Enabled||Vector3.ProjectOnPlane(point-Center,Normal).sqrMagnitude<=Radius*Radius;
    }

    /// <summary>Owns requested platform/content placement. MotionSystem evaluates the
    /// platform pose and content scale; every consumer shares the resulting snapshot.</summary>
    public sealed class WorkspaceSpatialPresentation
    {
        public bool Initialized {get;private set;}
        public bool HasAcceptedInteraction {get;private set;}
        public Vector3 PlatformCenter {get;private set;}
        public float PlatformYaw {get;private set;}
        public float RadiusMultiplier {get;private set;}=1;
        public Vector3 ContentOffset {get;private set;}
        public float ContentYaw {get;private set;}
        public float ContentScale {get;private set;}=1;
        public float DefaultRadius {get;private set;}=.3f;
        public Vector3 BottomPivot {get;private set;}
        public WorkspaceCircleClipSnapshot PresentedClip {get;private set;}
        float defaultContentScale=1,presentedRadius=.3f,preview,shownPreview;
        WorkspaceGrabRegion previewRegion;
        long revision;Quaternion presentedPlatformRotation=Quaternion.identity;

        public void Initialize(Vector3 platformCenter,float yaw,float radius,Vector3 bottomPivot,float contentScale)
        {
            Initialized=true;HasAcceptedInteraction=false;PlatformCenter=platformCenter;PlatformYaw=yaw;DefaultRadius=Mathf.Max(.01f,radius);
            BottomPivot=bottomPivot;defaultContentScale=ContentScale=Mathf.Max(.000001f,contentScale);
            ContentOffset=Vector3.zero;ContentYaw=0;RadiusMultiplier=1;preview=shownPreview=0;presentedRadius=DefaultRadius;
            PresentedClip=new WorkspaceCircleClipSnapshot(platformCenter,Vector3.up,DefaultRadius,false,++revision);
        }
        public void Reset(){Initialized=HasAcceptedInteraction=false;preview=shownPreview=0;PresentedClip=new WorkspaceCircleClipSnapshot(Vector3.zero,Vector3.up,0,false,++revision);}
        public void AcceptInteraction()=>HasAcceptedInteraction=true;
        public void RestoreDefaultSizes(){RadiusMultiplier=1;ContentScale=defaultContentScale;preview=shownPreview=0;}
        public void SetPlatformPose(Vector3 center,float yaw){PlatformCenter=center;PlatformYaw=yaw;}
        public void SetContentPose(Vector3 offset,float yaw){ContentOffset=new Vector3(offset.x,0,offset.z);ContentYaw=yaw;}
        public void SetRadiusMultiplier(float value)=>RadiusMultiplier=Mathf.Clamp(value,.01f/DefaultRadius,2.5f);
        public void SetContentScale(float value)=>ContentScale=Mathf.Max(.000001f,value);
        public void ClearPreview()=>preview=0;
        public void SetPreview(WorkspaceGrabRegion region,float value){previewRegion=region;preview=Mathf.Clamp(value,-.08f,.08f);}
        public void ApplyRequested(MotionSystem motion)
        {
            if(!Initialized)return;
            motion.targetPosition=PlatformCenter;motion.targetYaw=PlatformYaw;motion.targetScale=ContentScale;
        }
        public Vector3 ContentOriginForScale(float scale,Quaternion contentRotation)
        {
            var platform=presentedPlatformRotation;
            return PresentedClip.Center+platform*ContentOffset-contentRotation*(BottomPivot*scale);
        }
        public void Evaluate(Vector3 center,Quaternion platformRotation,float scale,float dt,bool immediate,bool visible,float modelPreviewRatio,out Vector3 contentPosition,out Quaternion contentRotation,out float contentSize)
        {
            presentedPlatformRotation=platformRotation;
            shownPreview=Mathf.MoveTowards(shownPreview,preview,Mathf.Max(0,dt)*.08f/(preview==0?.35f:.12f));
            float wanted=DefaultRadius*RadiusMultiplier;
            presentedRadius=immediate?wanted:Mathf.Lerp(presentedRadius,wanted,1-Mathf.Exp(-Mathf.Max(0,dt)/.12f));
            float radius=Mathf.Clamp(presentedRadius*(previewRegion==WorkspaceGrabRegion.Edge?1+shownPreview:1),.01f,DefaultRadius*2.5f);
            var normal=platformRotation*Vector3.up;
            if(PresentedClip.Center!=center||PresentedClip.Normal!=normal||Mathf.Abs(PresentedClip.Radius-radius)>.000001f||PresentedClip.Enabled!=visible)
                PresentedClip=new WorkspaceCircleClipSnapshot(center,normal,radius,visible,++revision);
            contentRotation=platformRotation*Quaternion.Euler(0,ContentYaw,0);
            contentSize=scale*(previewRegion==WorkspaceGrabRegion.Center?1+shownPreview*modelPreviewRatio:1);
            contentPosition=center+platformRotation*ContentOffset-contentRotation*(BottomPivot*contentSize);
        }
    }
}
