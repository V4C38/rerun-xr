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
        bool frozen,freezeRequested,havePresentation,presentedPinned,frozenPinned;
        Vector3 presentedSubjectAnchor,frozenSubjectAnchor,frozenContentOffset,frozenCenter;
        Quaternion frozenPlatformRotation=Quaternion.identity;
        float frozenContentYaw,frozenContentSize,frozenRadius;

        /// <summary>Latch the last rendered content, independently of source/PIN targets that continue to advance.</summary>
        public void FreezePresentation(bool value)
        {
            freezeRequested=value;
            if(value==frozen||value&&!havePresentation)return;
            frozen=value;
            if(!value)return;
            frozenSubjectAnchor=presentedSubjectAnchor;frozenPinned=presentedPinned;
            frozenContentOffset=presentedContentOffset;frozenContentYaw=presentedContentYaw;
            frozenCenter=PresentedClip.Center;frozenPlatformRotation=presentedPlatformRotation;
            frozenContentSize=lastContentSize;frozenRadius=PresentedClip.Radius;
        }

        public void Initialize(Vector3 platformCenter,float yaw,float radius,Vector3 bottomPivot,float contentScale)
        {
            // A rejected source admission must never inherit another recording's fallback pose.
            Reset();
            if(!Finite(platformCenter)||!Finite(yaw)||!Finite(radius)||radius<=0||!Finite(bottomPivot))return;
            BottomPivot=bottomPivot;
            if(!TryTransform(platformCenter,yaw,Vector3.zero,0,contentScale,bottomPivot,false,out _,out var origin)){Reset();return;}
            Initialized=true;PlatformCenter=platformCenter;PlatformYaw=yaw;DefaultRadius=Mathf.Max(.01f,radius);
            defaultContentScale=ContentScale=contentScale;subjectAnchor=presentedSubjectAnchor=bottomPivot;presentedRadius=DefaultRadius;
            lastContentOrigin=origin;lastContentSize=contentScale;lastContentRotation=presentedPlatformRotation=Quaternion.Euler(0,yaw,0);
            PresentedClip=new WorkspaceCircleClipSnapshot(platformCenter,Vector3.up,DefaultRadius,false,++revision);
        }
        public void Reset()
        {
            Initialized=HasAcceptedInteraction=SubjectPinned=frozen=freezeRequested=havePresentation=presentedPinned=frozenPinned=false;
            PlatformCenter=ContentOffset=BottomPivot=subjectAnchor=presentedSubjectAnchor=presentedContentOffset=lastContentOrigin=Vector3.zero;
            PlatformYaw=ContentYaw=presentedContentYaw=preview=shownPreview=0;ContentScale=defaultContentScale=lastContentSize=RadiusMultiplier=1;
            DefaultRadius=presentedRadius=.3f;lastContentRotation=presentedPlatformRotation=Quaternion.identity;
            PresentedClip=new WorkspaceCircleClipSnapshot(Vector3.zero,Vector3.up,0,false,++revision);
        }
        public void AcceptInteraction()=>HasAcceptedInteraction=true;
        public void RestoreDefaultSizes(){if(!TrySetContentState(ContentOffset,ContentYaw,defaultContentScale,SubjectPinned))return;RadiusMultiplier=1;preview=shownPreview=0;}
        public bool CanSetPlatformPose(Vector3 center,float yaw)=>TryTransform(center,yaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out _,out _);
        public bool CanSetContentState(Vector3 offset,float yaw,float scale,bool pinned)=>TryTransform(PlatformCenter,PlatformYaw,offset,yaw,scale,subjectAnchor,pinned,out _,out _);
        public void SetPlatformPose(Vector3 center,float yaw){if(!TryTransform(center,yaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out _,out _))return;PlatformCenter=center;PlatformYaw=yaw;}
        public void SetContentPose(Vector3 offset,float yaw){TrySetContentPoseAndPin(offset,yaw,SubjectPinned);}
        public bool TrySetContentPoseAndPin(Vector3 offset,float yaw,bool pinned)=>TrySetContentState(offset,yaw,ContentScale,pinned);
        /// <summary>Commit an entire gesture/tool update, or preserve every requested property on rejection.</summary>
        public bool TrySetContentState(Vector3 offset,float yaw,float scale,bool pinned)
        {
            if(!TryTransform(PlatformCenter,PlatformYaw,offset,yaw,scale,subjectAnchor,pinned,out var accepted,out _))return false;
            ContentOffset=accepted;ContentYaw=yaw;ContentScale=scale;SubjectPinned=pinned;return true;
        }
        public void SetSubjectAnchor(Vector3 localAnchor,bool pinned){if(!TryTransform(PlatformCenter,PlatformYaw,ContentOffset,ContentYaw,ContentScale,localAnchor,pinned,out var accepted,out _))return;subjectAnchor=localAnchor;SubjectPinned=pinned;ContentOffset=accepted;}
        public void SetSubjectPin(bool pinned){SetSubjectAnchor(subjectAnchor,pinned);}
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
        public void SetRadiusMultiplier(float value){if(Finite(value))RadiusMultiplier=Mathf.Clamp(value,.01f/DefaultRadius,2.5f);}
        public void SetContentScale(float value){TrySetContentState(ContentOffset,ContentYaw,value,SubjectPinned);}
        public void ClearPreview()=>preview=0;
        public void SetPreview(WorkspaceGrabRegion region,float value){if(!Finite(value))return;previewRegion=region;preview=Mathf.Clamp(value,-.08f,.08f);}
        public void ApplyRequested(MotionSystem motion)
        {
            if(!Initialized)return;
            motion.targetPosition=PlatformCenter;motion.targetYaw=PlatformYaw;motion.targetScale=ContentScale;
        }
        public Vector3 ContentOriginForScale(float scale,Quaternion contentRotation)
        {
            var platform=presentedPlatformRotation;
            var pinned=frozen&&havePresentation?frozenPinned:presentedPinned;var subject=frozen&&havePresentation?frozenSubjectAnchor:presentedSubjectAnchor;
            var offset=pinned?-(Quaternion.Inverse(platform)*contentRotation*((subject-BottomPivot)*scale)):(frozen&&havePresentation?frozenContentOffset:presentedContentOffset);
            offset.y=0;
            var result=PresentedClip.Center+platform*offset-contentRotation*(BottomPivot*scale);
            return Finite(result)&&Finite(scale)&&scale>0?result:lastContentOrigin;
        }
        public void Evaluate(Vector3 center,Quaternion platformRotation,float scale,float dt,bool immediate,bool visible,float modelPreviewRatio,out Vector3 contentPosition,out Quaternion contentRotation,out float contentSize)
        {
            if(frozen&&havePresentation){
                center=frozenCenter;platformRotation=frozenPlatformRotation;presentedPlatformRotation=platformRotation;
                contentRotation=platformRotation*Quaternion.Euler(0,frozenContentYaw,0);contentSize=frozenContentSize;
                if(!TryTransform(center,platformRotation,frozenContentOffset,frozenContentYaw,contentSize,frozenSubjectAnchor,frozenPinned,out _,out contentPosition))contentPosition=lastContentOrigin;
                if(PresentedClip.Enabled!=visible)PresentedClip=new WorkspaceCircleClipSnapshot(center,Vector3.up,frozenRadius,visible,++revision);
                return;
            }
            float nextPreview=Mathf.MoveTowards(shownPreview,preview,Mathf.Max(0,dt)*.08f/(preview==0?.35f:.12f));
            float wanted=DefaultRadius*RadiusMultiplier;
            float nextRadius=immediate?wanted:Mathf.Lerp(presentedRadius,wanted,1-Mathf.Exp(-Mathf.Max(0,dt)/.12f));
            float radius=Mathf.Clamp(nextRadius*(previewRegion==WorkspaceGrabRegion.Edge?1+nextPreview:1),.01f,DefaultRadius*2.5f);
            float blend=immediate?1:1-Mathf.Exp(-Mathf.Max(0,dt)/.12f);
            var nextOffset=presentedContentOffset*(1-blend)+ContentOffset*blend;
            float nextYaw=Mathf.LerpAngle(presentedContentYaw,ContentYaw,blend);
            contentRotation=platformRotation*Quaternion.Euler(0,nextYaw,0);
            contentSize=scale*(previewRegion==WorkspaceGrabRegion.Center?1+nextPreview*modelPreviewRatio:1);
            if(!TryTransform(center,platformRotation,nextOffset,nextYaw,contentSize,subjectAnchor,SubjectPinned,out var offset,out contentPosition)){
                // Decorative preview must never turn an accepted scale into overflow.
                contentSize=scale;
                if(!TryTransform(center,platformRotation,nextOffset,nextYaw,contentSize,subjectAnchor,SubjectPinned,out offset,out contentPosition)){
                    contentPosition=lastContentOrigin;contentRotation=lastContentRotation;contentSize=lastContentSize;return;
                }
            }
            presentedPlatformRotation=platformRotation;presentedContentOffset=SubjectPinned?offset:nextOffset;presentedContentYaw=nextYaw;
            presentedSubjectAnchor=subjectAnchor;presentedPinned=SubjectPinned;shownPreview=nextPreview;presentedRadius=nextRadius;
            if(PresentedClip.Center!=center||Mathf.Abs(PresentedClip.Radius-radius)>.000001f||PresentedClip.Enabled!=visible)
                PresentedClip=new WorkspaceCircleClipSnapshot(center,Vector3.up,radius,visible,++revision);
            lastContentOrigin=contentPosition;lastContentRotation=contentRotation;lastContentSize=contentSize;havePresentation=true;if(freezeRequested)FreezePresentation(true);
        }
    }
}
