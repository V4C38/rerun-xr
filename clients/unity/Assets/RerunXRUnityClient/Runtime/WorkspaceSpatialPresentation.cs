using UnityEngine;

namespace RerunXR.Presentation
{
    public enum WorkspaceGrabRegion { Center, Edge }

    public readonly struct WorkspaceCircleClipSnapshot
    {
        public static readonly WorkspaceCircleClipSnapshot Disabled=default;
        public readonly Vector3 Center, Normal;
        public readonly float Radius;
        public readonly bool Enabled, FloorEnabled;
        public readonly long Revision;
        public WorkspaceCircleClipSnapshot(Vector3 center,Vector3 normal,float radius,bool enabled,long revision,bool floorEnabled=false)
        {FloorEnabled=floorEnabled;Center=center;Normal=Vector3.up;Radius=radius;Enabled=enabled;Revision=revision;}
        public bool ContainsWorldPoint(Vector3 point)=>!Enabled||(!FloorEnabled||point.y>=Center.y-.0001f)&&Vector3.ProjectOnPlane(point-Center,Vector3.up).sqrMagnitude<=Radius*Radius;
    }

    /// <summary>Owns requested platform/content placement. MotionSystem evaluates the
    /// platform pose and content scale; every consumer shares the resulting snapshot.</summary>
    public sealed class WorkspaceSpatialPresentation
    {
        bool floorOcclusion,frozenPreserveHeight,presentedPreserveHeight;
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
        bool contentGrabActive,platformGrabActive,preserveContentHeight,contentGrabFull3D;
        Vector3 contentGrabRelative,contentGrabTarget,presentedContentGrabTarget,platformGrabRelative,platformGrabTarget,presentedPlatformGrabTarget;
        float contentGrabReferenceScale,platformGrabReferenceRadius;
        public float PresentedContentScale=>havePresentation?lastContentSize:ContentScale;
        public float PresentedContentYaw=>havePresentation?presentedContentYaw:ContentYaw;
        public float PresentedPlatformYaw=>havePresentation?Vector3.SignedAngle(Vector3.forward,presentedPlatformRotation*Vector3.forward,Vector3.up):PlatformYaw;
        /// <summary>Acquire the rendered frame; outstanding automatic targets never enter a new grab.</summary>
        public void AcquirePresentedPose(bool full3D)
        {
            if(havePresentation){PlatformCenter=PresentedClip.Center;PlatformYaw=PresentedPlatformYaw;ContentOffset=presentedContentOffset;ContentYaw=presentedContentYaw;ContentScale=lastContentSize;SubjectPinned=presentedPinned;subjectAnchor=presentedSubjectAnchor;preserveContentHeight=presentedPreserveHeight;RadiusMultiplier=PresentedClip.Radius/DefaultRadius;presentedRadius=PresentedClip.Radius;}
            if(full3D){preserveContentHeight=true;SubjectPinned=presentedPinned=false;}
            contentGrabActive=platformGrabActive=false;preview=shownPreview=0;
        }
        public bool TryCurrentContentGrabPoint(out Vector3 point){
            point=presentedPlatformGrabTarget;
            if(contentGrabActive){
                double ratio=(double)lastContentSize/contentGrabReferenceScale;
                double x=contentGrabRelative.x*ratio,y=contentGrabRelative.y*ratio,z=contentGrabRelative.z*ratio;
                if(!Representable(x)||!Representable(y)||!Representable(z))return false;
                point=lastContentOrigin+lastContentRotation*(BottomPivot*lastContentSize+new Vector3((float)x,(float)y,(float)z));
            }
            return (contentGrabActive||platformGrabActive)&&Finite(point);
        }
        public bool TryCaptureContentGrab(Vector3 worldPoint,out Vector3 relative,out float referenceScale)
        {
            var platform=havePresentation?presentedPlatformRotation:Quaternion.Euler(0,PlatformYaw,0);
            var center=havePresentation?PresentedClip.Center:PlatformCenter;var offset=havePresentation?presentedContentOffset:ContentOffset;
            relative=Quaternion.Inverse(Quaternion.Euler(0,PresentedContentYaw,0))*(Quaternion.Inverse(platform)*(worldPoint-center)-offset);
            referenceScale=PresentedContentScale;return Finite(relative)&&Finite(referenceScale)&&referenceScale>0;
        }
        public bool TryPresentedGrabPoint(out Vector3 point)
        {
            point=contentGrabActive?presentedContentGrabTarget:presentedPlatformGrabTarget;
            return contentGrabActive||platformGrabActive;
        }
        public void SetContentGrabAnchor(Vector3 relative,float referenceScale,Vector3 worldPoint,bool full3D=false)
        {
            if(!Finite(relative)||!Finite(referenceScale)||referenceScale<=0||!Finite(worldPoint))return;
            if(!contentGrabActive)presentedContentGrabTarget=worldPoint;
            contentGrabActive=true;platformGrabActive=false;contentGrabFull3D=full3D;if(full3D)preserveContentHeight=true;contentGrabRelative=relative;contentGrabReferenceScale=referenceScale;contentGrabTarget=worldPoint;
        }
        public void SetPlatformGrabAnchor(Vector3 relative,float referenceRadius,Vector3 worldPoint)
        {
            if(!Finite(relative)||!Finite(referenceRadius)||referenceRadius<=0||!Finite(worldPoint))return;
            if(!platformGrabActive)presentedPlatformGrabTarget=worldPoint;
            platformGrabActive=true;contentGrabActive=false;platformGrabRelative=relative;platformGrabReferenceRadius=referenceRadius;platformGrabTarget=worldPoint;
        }
        /// <summary>Horizontal grab compensation; base height remains independently anchored.</summary>
        public static bool TryGrabContentOffset(Vector3 point,Vector3 relative,float yaw,float referenceScale,float scale,out Vector3 offset,bool full3D=false)
        {
            offset=Vector3.zero;if(!Finite(point)||!Finite(relative)||!Finite(yaw)||!Finite(referenceScale)||referenceScale<=0||!Finite(scale)||scale<=0)return false;
            var rotated=Quaternion.Euler(0,yaw,0)*relative;double ratio=(double)scale/referenceScale;
            double x=(double)point.x-rotated.x*ratio,y=full3D?(double)point.y-rotated.y*ratio:0,z=(double)point.z-rotated.z*ratio;
            if(!Representable(x)||!Representable(y)||!Representable(z))return false;offset=new Vector3((float)x,(float)y,(float)z);return true;
        }
        public static bool TryGrabPlatformCenter(Vector3 point,Vector3 relative,float yaw,float referenceRadius,float radius,float height,out Vector3 center)
        {
            center=Vector3.zero;if(!Finite(point)||!Finite(relative)||!Finite(yaw)||!Finite(referenceRadius)||!Finite(radius)||!Finite(height))return false;
            double length=System.Math.Sqrt((double)relative.x*relative.x+(double)relative.z*relative.z);
            double ratio=length>0?(length+radius-referenceRadius)/length:1;
            if(ratio<0)return false;
            var rotated=Quaternion.Euler(0,yaw,0)*relative;double x=(double)point.x-rotated.x*ratio,z=(double)point.z-rotated.z*ratio;
            if(!Representable(x)||!Representable(z))return false;center=new Vector3((float)x,height,(float)z);return true;
        }
        static bool Representable(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value)&&System.Math.Abs(value)<=float.MaxValue;

        /// <summary>Latch the last rendered content, independently of source/PIN targets that continue to advance.</summary>
        public void FreezePresentation(bool value)
        {
            freezeRequested=value;
            if(value==frozen||value&&!havePresentation)return;
            frozen=value;
            if(!value)return;
            frozenSubjectAnchor=presentedSubjectAnchor;frozenPinned=presentedPinned;
            frozenContentOffset=presentedContentOffset;frozenContentYaw=presentedContentYaw;frozenPreserveHeight=presentedPreserveHeight;
            frozenCenter=PresentedClip.Center;frozenPlatformRotation=presentedPlatformRotation;
            frozenContentSize=lastContentSize;frozenRadius=PresentedClip.Radius;
        }

        public void Initialize(Vector3 platformCenter,float yaw,float radius,Vector3 bottomPivot,float contentScale,bool clipFloor=false)
        {
            // A rejected source admission must never inherit another recording's fallback pose.
            Reset();
            if(!Finite(platformCenter)||!Finite(yaw)||!Finite(radius)||radius<=0||!Finite(bottomPivot))return;
            BottomPivot=bottomPivot;floorOcclusion=clipFloor;
            if(!TryTransform(platformCenter,yaw,Vector3.zero,0,contentScale,bottomPivot,false,out _,out var origin)){Reset();return;}
            Initialized=true;PlatformCenter=platformCenter;PlatformYaw=yaw;DefaultRadius=Mathf.Max(.01f,radius);
            defaultContentScale=ContentScale=contentScale;subjectAnchor=presentedSubjectAnchor=bottomPivot;presentedRadius=DefaultRadius;
            lastContentOrigin=origin;lastContentSize=contentScale;lastContentRotation=presentedPlatformRotation=Quaternion.Euler(0,yaw,0);
            PresentedClip=new WorkspaceCircleClipSnapshot(platformCenter,Vector3.up,DefaultRadius,false,++revision,floorOcclusion);
        }
        public void Reset()
        {
            Initialized=HasAcceptedInteraction=SubjectPinned=frozen=freezeRequested=havePresentation=presentedPinned=frozenPinned=contentGrabActive=platformGrabActive=false;
            preserveContentHeight=contentGrabFull3D=presentedPreserveHeight=frozenPreserveHeight=false;
            PlatformCenter=ContentOffset=BottomPivot=subjectAnchor=presentedSubjectAnchor=presentedContentOffset=lastContentOrigin=Vector3.zero;
            PlatformYaw=ContentYaw=presentedContentYaw=preview=shownPreview=0;ContentScale=defaultContentScale=lastContentSize=RadiusMultiplier=1;
            DefaultRadius=presentedRadius=.3f;lastContentRotation=presentedPlatformRotation=Quaternion.identity;
            PresentedClip=new WorkspaceCircleClipSnapshot(Vector3.zero,Vector3.up,0,false,++revision);
        }
        public void AcceptInteraction()=>HasAcceptedInteraction=true;
        public void RestoreDefaultSizes(){if(!TrySetContentState(ContentOffset,ContentYaw,defaultContentScale,SubjectPinned))return;RadiusMultiplier=1;preview=shownPreview=0;}
        public bool CanSetPlatformPose(Vector3 center,float yaw)=>TryTransform(center,yaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out _,out _);
        public bool CanSetContentState(Vector3 offset,float yaw,float scale,bool pinned)=>TryTransform(PlatformCenter,PlatformYaw,offset,yaw,scale,subjectAnchor,pinned,out _,out _);
        public void SetPlatformPose(Vector3 center,float yaw){TrySetPlatformState(center,yaw,RadiusMultiplier);}
        public float ConstrainRadiusMultiplier(float value)=>Finite(value)?Mathf.Clamp(value,.01f/DefaultRadius,2.5f):float.NaN;
        public bool TrySetPlatformState(Vector3 center,float yaw,float radiusMultiplier,bool preserveGrabAnchor=false)
        {
            var radius=ConstrainRadiusMultiplier(radiusMultiplier);
            if(!Finite(radius)||!TryTransform(center,yaw,ContentOffset,ContentYaw,ContentScale,subjectAnchor,SubjectPinned,out _,out _))return false;
            PlatformCenter=center;PlatformYaw=yaw;RadiusMultiplier=radius;contentGrabActive=false;if(!preserveGrabAnchor)platformGrabActive=false;return true;
        }
        public void SetContentPose(Vector3 offset,float yaw){if(TrySetContentPoseAndPin(offset,yaw,SubjectPinned))contentGrabActive=platformGrabActive=false;}
        public bool TrySetContentPoseAndPin(Vector3 offset,float yaw,bool pinned)=>TrySetContentState(offset,yaw,ContentScale,pinned);
        /// <summary>Commit an entire gesture/tool update, or preserve every requested property on rejection.</summary>
        public bool TrySetContentState(Vector3 offset,float yaw,float scale,bool pinned,bool preserveGrabAnchor=false)
        {
            if(!TryTransform(PlatformCenter,PlatformYaw,offset,yaw,scale,subjectAnchor,pinned,out var accepted,out _))return false;
            ContentOffset=accepted;ContentYaw=yaw;ContentScale=scale;SubjectPinned=pinned;if(pinned||!preserveGrabAnchor)contentGrabActive=false;platformGrabActive=false;return true;
        }
        public void SetSubjectAnchor(Vector3 localAnchor,bool pinned){if(!TryTransform(PlatformCenter,PlatformYaw,ContentOffset,ContentYaw,ContentScale,localAnchor,pinned,out var accepted,out _,pinned?false:(bool?)null))return;if(pinned)preserveContentHeight=false;subjectAnchor=localAnchor;SubjectPinned=pinned;ContentOffset=accepted;if(pinned)contentGrabActive=false;}
        public void SetSubjectPin(bool pinned){SetSubjectAnchor(subjectAnchor,pinned);}
        bool TryTransform(Vector3 center,float platformYaw,Vector3 offset,float yaw,float size,Vector3 subject,bool pinned,out Vector3 acceptedOffset,out Vector3 origin,bool? keepHeight=null)
        {
            if(!Finite(platformYaw)){acceptedOffset=offset;origin=Vector3.zero;return false;}
            return TryTransform(center,Quaternion.Euler(0,platformYaw,0),offset,yaw,size,subject,pinned,out acceptedOffset,out origin,keepHeight);
        }
        bool TryTransform(Vector3 center,Quaternion platform,Vector3 offset,float yaw,float size,Vector3 subject,bool pinned,out Vector3 acceptedOffset,out Vector3 origin,bool? keepHeight=null)
        {
            acceptedOffset=offset;origin=Vector3.zero;
            if(!Finite(center)||!Finite(offset)||!Finite(yaw)||!Finite(size)||size<=0||!Finite(subject))return false;
            var rotation=platform*Quaternion.Euler(0,yaw,0);
            var bottom=BottomPivot*size;var relative=(subject-BottomPivot)*size;
            if(!Finite(bottom)||!Finite(relative))return false;
            if(pinned){acceptedOffset=-(Quaternion.Euler(0,yaw,0)*relative);if(!Finite(acceptedOffset))return false;}
            if(!(keepHeight??preserveContentHeight)||pinned)acceptedOffset.y=0;
            var worldOffset=platform*acceptedOffset;var worldBottom=rotation*bottom;
            if(!Finite(worldOffset)||!Finite(worldBottom)||!Finite(center+worldOffset))return false;
            origin=center+worldOffset-worldBottom;return Finite(origin);
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        public void SetRadiusMultiplier(float value){if(Finite(value)){RadiusMultiplier=ConstrainRadiusMultiplier(value);platformGrabActive=false;}}
        public void SetContentScale(float value){if(TrySetContentState(ContentOffset,ContentYaw,value,SubjectPinned))contentGrabActive=false;}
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
            if(!(frozen&&havePresentation?frozenPreserveHeight:preserveContentHeight)||pinned)offset.y=0;
            var result=PresentedClip.Center+platform*offset-contentRotation*(BottomPivot*scale);
            return Finite(result)&&Finite(scale)&&scale>0?result:lastContentOrigin;
        }
        public void Evaluate(Vector3 center,Quaternion platformRotation,float scale,float dt,bool immediate,bool visible,float modelPreviewRatio,out Vector3 contentPosition,out Quaternion contentRotation,out float contentSize)
        {
            if(frozen&&havePresentation){
                center=frozenCenter;platformRotation=frozenPlatformRotation;presentedPlatformRotation=platformRotation;
                contentRotation=platformRotation*Quaternion.Euler(0,frozenContentYaw,0);contentSize=frozenContentSize;
                if(!TryTransform(center,platformRotation,frozenContentOffset,frozenContentYaw,contentSize,frozenSubjectAnchor,frozenPinned,out _,out contentPosition,frozenPreserveHeight))contentPosition=lastContentOrigin;
                if(PresentedClip.Enabled!=visible)PresentedClip=new WorkspaceCircleClipSnapshot(center,Vector3.up,frozenRadius,visible,++revision,floorOcclusion);
                return;
            }
            float nextPreview=Mathf.MoveTowards(shownPreview,preview,Mathf.Max(0,dt)*.08f/(preview==0?.35f:.12f));
            float wanted=DefaultRadius*RadiusMultiplier;
            float nextRadius=immediate?wanted:Mathf.Lerp(presentedRadius,wanted,1-Mathf.Exp(-Mathf.Max(0,dt)/.12f));
            float radius=Mathf.Clamp(nextRadius*(previewRegion==WorkspaceGrabRegion.Edge?1+nextPreview:1),.01f,DefaultRadius*2.5f);
            float blend=immediate?1:1-Mathf.Exp(-Mathf.Max(0,dt)/.12f);
            if(platformGrabActive){
                presentedPlatformGrabTarget=presentedPlatformGrabTarget*(1-blend)+platformGrabTarget*blend;
                // The local handle offset is fixed-width while disk radius changes.
                var direction=platformRotation*Vector3.forward;
                float angle=Vector3.SignedAngle(Vector3.forward,direction,Vector3.up);
                if(TryGrabPlatformCenter(presentedPlatformGrabTarget,platformGrabRelative,angle,platformGrabReferenceRadius,radius,center.y,out var anchoredCenter))center=anchoredCenter;
            }
            var nextOffset=presentedContentOffset*(1-blend)+ContentOffset*blend;
            float nextYaw=Mathf.LerpAngle(presentedContentYaw,ContentYaw,blend);
            contentRotation=platformRotation*Quaternion.Euler(0,nextYaw,0);
            contentSize=scale*(previewRegion==WorkspaceGrabRegion.Center?1+nextPreview*modelPreviewRatio:1);
            if(contentGrabActive&&!SubjectPinned){
                presentedContentGrabTarget=presentedContentGrabTarget*(1-blend)+contentGrabTarget*blend;
                var local=Quaternion.Inverse(platformRotation)*(presentedContentGrabTarget-center);
                if(!TryGrabContentOffset(local,contentGrabRelative,nextYaw,contentGrabReferenceScale,contentSize,out nextOffset,contentGrabFull3D)){
                    contentPosition=lastContentOrigin;contentRotation=lastContentRotation;contentSize=lastContentSize;return;
                }
            }
            if(!TryTransform(center,platformRotation,nextOffset,nextYaw,contentSize,subjectAnchor,SubjectPinned,out var offset,out contentPosition)){
                // Decorative preview must never turn an accepted scale into overflow.
                contentSize=scale;
                if(!TryTransform(center,platformRotation,nextOffset,nextYaw,contentSize,subjectAnchor,SubjectPinned,out offset,out contentPosition)){
                    contentPosition=lastContentOrigin;contentRotation=lastContentRotation;contentSize=lastContentSize;return;
                }
            }
            presentedPlatformRotation=platformRotation;presentedContentOffset=SubjectPinned?offset:nextOffset;presentedContentYaw=nextYaw;
            presentedSubjectAnchor=subjectAnchor;presentedPinned=SubjectPinned;presentedPreserveHeight=preserveContentHeight;shownPreview=nextPreview;presentedRadius=nextRadius;
            if(PresentedClip.Center!=center||Mathf.Abs(PresentedClip.Radius-radius)>.000001f||PresentedClip.Enabled!=visible)
                PresentedClip=new WorkspaceCircleClipSnapshot(center,Vector3.up,radius,visible,++revision,floorOcclusion);
            lastContentOrigin=contentPosition;lastContentRotation=contentRotation;lastContentSize=contentSize;havePresentation=true;if(freezeRequested)FreezePresentation(true);
        }
    }
}
