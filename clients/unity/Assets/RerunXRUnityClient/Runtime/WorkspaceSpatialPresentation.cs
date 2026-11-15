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
        {Center=center;Normal=Vector3.up;Radius=radius;Enabled=enabled;Revision=revision;}
        public bool ContainsWorldPoint(Vector3 point)=>!Enabled||Vector3.ProjectOnPlane(point-Center,Vector3.up).sqrMagnitude<=Radius*Radius;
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
        public bool SubjectPinned {get;private set;}
        Vector3 subjectAnchor,presentedContentOffset,lastContentOrigin;float presentedContentYaw,lastContentSize=1;Quaternion lastContentRotation=Quaternion.identity;
        public WorkspaceCircleClipSnapshot PresentedClip {get;private set;}
        float defaultContentScale=1,presentedRadius=.3f,preview,shownPreview;
        WorkspaceGrabRegion previewRegion;
        long revision;Quaternion presentedPlatformRotation=Quaternion.identity;

        public void Initialize(Vector3 platformCenter,float yaw,float radius,Vector3 bottomPivot,float contentScale)
        {
            Initialized=true;HasAcceptedInteraction=false;PlatformCenter=platformCenter;PlatformYaw=yaw;DefaultRadius=Mathf.Max(.01f,radius);
            BottomPivot=bottomPivot;defaultContentScale=ContentScale=Finite(contentScale)&&contentScale>0&&Finite(bottomPivot*contentScale)?contentScale:1;
            ContentOffset=presentedContentOffset=Vector3.zero;ContentYaw=presentedContentYaw=0;SubjectPinned=false;subjectAnchor=bottomPivot;RadiusMultiplier=1;preview=shownPreview=0;presentedRadius=DefaultRadius;
            PresentedClip=new WorkspaceCircleClipSnapshot(platformCenter,Vector3.up,DefaultRadius,false,++revision);
        }
        public void Reset(){Initialized=HasAcceptedInteraction=SubjectPinned=false;preview=shownPreview=0;PresentedClip=new WorkspaceCircleClipSnapshot(Vector3.zero,Vector3.up,0,false,++revision);}
        public void AcceptInteraction()=>HasAcceptedInteraction=true;
        public void RestoreDefaultSizes(){RadiusMultiplier=1;ContentScale=defaultContentScale;preview=shownPreview=0;ApplySubjectPin();}
        public void SetPlatformPose(Vector3 center,float yaw){if(!TryTransform(center,yaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out _,out _))return;PlatformCenter=center;PlatformYaw=yaw;}
        public void SetContentPose(Vector3 offset,float yaw){TrySetContentPoseAndPin(offset,yaw,SubjectPinned);}
        public bool TrySetContentPoseAndPin(Vector3 offset,float yaw,bool pinned)
        {
            if(!TryTransform(PlatformCenter,PlatformYaw,offset,yaw,ContentScale,subjectAnchor,pinned,out var accepted,out _))return false;
            ContentOffset=accepted;ContentYaw=yaw;SubjectPinned=pinned;return true;
        }
        public void SetSubjectAnchor(Vector3 localAnchor,bool pinned){if(!TryTransform(PlatformCenter,PlatformYaw,ContentOffset,ContentYaw,ContentScale,localAnchor,pinned,out var accepted,out _))return;subjectAnchor=localAnchor;SubjectPinned=pinned;ContentOffset=accepted;}
        public void SetSubjectPin(bool pinned){SetSubjectAnchor(subjectAnchor,pinned);}
        void ApplySubjectPin(){if(TryTransform(PlatformCenter,PlatformYaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out var accepted,out _))ContentOffset=accepted;}
        bool TryTransform(Vector3 center,float platformYaw,Vector3 offset,float yaw,float size,Vector3 subject,bool pinned,out Vector3 acceptedOffset,out Vector3 origin)
        {
            if(!Finite(platformYaw)){acceptedOffset=offset;origin=Vector3.zero;return false;}
            return TryTransform(center,Quaternion.Euler(0,platformYaw,0),offset,yaw,size,subject,pinned,out acceptedOffset,out origin);
        }
        bool TryTransform(Vector3 center,Quaternion platform,Vector3 offset,float yaw,float size,Vector3 subject,bool pinned,out Vector3 acceptedOffset,out Vector3 origin)
        {
            acceptedOffset=offset;origin=Vector3.zero;
            if(!Finite(center)||!Finite(offset)||!Finite(yaw)||!Finite(size)||size<=0||!Finite(subject))return false;
            var rotation=platform*Quaternion.Euler(0,yaw,0);
            var bottom=BottomPivot*size;var relative=(subject-BottomPivot)*size;
            if(!Finite(bottom)||!Finite(relative))return false;
            if(pinned){acceptedOffset=-(Quaternion.Euler(0,yaw,0)*relative);if(!Finite(acceptedOffset))return false;}
            acceptedOffset.y=0;
            var worldOffset=platform*acceptedOffset;var worldBottom=rotation*bottom;
            if(!Finite(worldOffset)||!Finite(worldBottom)||!Finite(center+worldOffset))return false;
            origin=center+worldOffset-worldBottom;return Finite(origin);
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        public void SetRadiusMultiplier(float value)=>RadiusMultiplier=Mathf.Clamp(value,.01f/DefaultRadius,2.5f);
        public void SetContentScale(float value){
            if(!TryTransform(PlatformCenter,PlatformYaw,ContentOffset,ContentYaw,value,subjectAnchor,SubjectPinned,out var accepted,out _))return;
            ContentScale=value;ContentOffset=accepted;
        }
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
            var offset=SubjectPinned?-(Quaternion.Inverse(platform)*contentRotation*((subjectAnchor-BottomPivot)*scale)):presentedContentOffset;
            offset.y=0;
            var result=PresentedClip.Center+platform*offset-contentRotation*(BottomPivot*scale);
            return Finite(result)&&Finite(scale)&&scale>0?result:lastContentOrigin;
        }
        public void Evaluate(Vector3 center,Quaternion platformRotation,float scale,float dt,bool immediate,bool visible,float modelPreviewRatio,out Vector3 contentPosition,out Quaternion contentRotation,out float contentSize)
        {
            presentedPlatformRotation=platformRotation;
            shownPreview=Mathf.MoveTowards(shownPreview,preview,Mathf.Max(0,dt)*.08f/(preview==0?.35f:.12f));
            float wanted=DefaultRadius*RadiusMultiplier;
            presentedRadius=immediate?wanted:Mathf.Lerp(presentedRadius,wanted,1-Mathf.Exp(-Mathf.Max(0,dt)/.12f));
            float radius=Mathf.Clamp(presentedRadius*(previewRegion==WorkspaceGrabRegion.Edge?1+shownPreview:1),.01f,DefaultRadius*2.5f);
            var normal=Vector3.up;
            if(PresentedClip.Center!=center||PresentedClip.Normal!=normal||Mathf.Abs(PresentedClip.Radius-radius)>.000001f||PresentedClip.Enabled!=visible)
                PresentedClip=new WorkspaceCircleClipSnapshot(center,normal,radius,visible,++revision);
            float blend=immediate?1:1-Mathf.Exp(-Mathf.Max(0,dt)/.12f);
            presentedContentOffset=presentedContentOffset*(1-blend)+ContentOffset*blend;
            presentedContentYaw=Mathf.LerpAngle(presentedContentYaw,ContentYaw,blend);
            contentRotation=platformRotation*Quaternion.Euler(0,presentedContentYaw,0);
            contentSize=scale*(previewRegion==WorkspaceGrabRegion.Center?1+shownPreview*modelPreviewRatio:1);
            if(!TryTransform(center,platformRotation,presentedContentOffset,presentedContentYaw,contentSize,subjectAnchor,SubjectPinned,out var offset,out contentPosition)){
                // Decorative preview must never turn an accepted scale into overflow.
                contentSize=scale;
                if(!TryTransform(center,platformRotation,presentedContentOffset,presentedContentYaw,contentSize,subjectAnchor,SubjectPinned,out offset,out contentPosition)){
                    contentPosition=lastContentOrigin;contentRotation=lastContentRotation;contentSize=lastContentSize;return;
                }
            }
            if(SubjectPinned)presentedContentOffset=offset;
            lastContentOrigin=contentPosition;lastContentRotation=contentRotation;lastContentSize=contentSize;
        }
    }
}
