using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter { internal long GeometryPickEpoch=>pickingEpoch; internal long GeometryPickInputGeneration=>pickInputGeneration; }
    /// <summary>A material point from a completed visible source draw, never a disk or bounds proxy.</summary>
    public sealed class RecordingGeometryGrabHit
    {
        public readonly Vector3 WorldPoint,ContentLocalPoint;
        public readonly Matrix4x4 ContentLocalToWorld;
        public readonly float RayDistance;
        public readonly PresentationKey Key;
        public readonly PickPrimitiveKind Kind;
        public readonly ulong BlobId;
        public readonly uint PrimitiveIndex,PoseIndex;
        public readonly long SampleTime;
        public readonly Ray Ray;
        public readonly WorkspaceCircleClipSnapshot Clip;
        public long SourceGeneration {get;internal set;}
        public long SourcePresentationRequest {get;internal set;}
        public long SceneRevision {get;internal set;}
        internal RerunXRSession Session;
        internal long InputGeneration;
        internal double ResolvedAt;
        public RecordingGeometryGrabHit(Vector3 world,Vector3 material,Matrix4x4 frame,float distance,PresentationKey key,PickPrimitiveKind kind,ulong blob,long sample,Ray ray,WorkspaceCircleClipSnapshot clip,uint primitive=0,uint pose=0)
        {PrimitiveIndex=primitive;PoseIndex=pose;WorldPoint=world;ContentLocalPoint=material;ContentLocalToWorld=frame;RayDistance=distance;Key=key;Kind=kind;BlobId=blob;SampleTime=sample;Ray=ray;Clip=clip;}
    }
    /// <summary>Separate admission owner over PickPass read-only queries. Cancelling never cancels selection or releases GPU resources early.</summary>
    public sealed class RecordingGeometryGrabResolver:MonoBehaviour
    {
        WorkspacePresenter owner;
        long token;
        bool pending,observing;
        ulong geometryRequestId;
        readonly VolumeGeometryGrabQuery volumeQuery=new VolumeGeometryGrabQuery();
        Func<bool> held,validity;
        Action<RecordingGeometryGrabHit> continuation;
        double deadline,nextHover;
        RecordingGeometryGrabHit cached;
        bool haveMiss;Ray missRay;double missTime;RerunXRSession missSession;
        long missGeneration,missRequest,missInput,missRevision;Matrix4x4 missFrame;WorkspaceCircleClipSnapshot missClip;
        public bool Pending=>pending;
        public bool LastResultWasMiss {get;private set;}
        public static RecordingGeometryGrabResolver Ensure(WorkspacePresenter presenter)
        {if(presenter==null)return null;var value=presenter.GetComponent<RecordingGeometryGrabResolver>();if(value==null)value=presenter.gameObject.AddComponent<RecordingGeometryGrabResolver>();value.owner=presenter;return value;}
        public void Cancel(){LastResultWasMiss=false;token++;pending=observing=false;held=validity=null;continuation=null;var request=geometryRequestId;geometryRequestId=0;owner?.picking?.CancelGeometryCapture(request);volumeQuery.Cancel();}
        public bool Current(RecordingGeometryGrabHit hit)
        {
            if(hit==null||owner==null||!owner.Ready||owner.Session==null||owner.Session!=hit.Session||owner.Session.SourceGeneration!=hit.SourceGeneration||owner.SourcePresentationRequest!=hit.SourcePresentationRequest||owner.GeometryPickInputGeneration!=hit.InputGeneration||owner.TimelineSeekPending||owner.motion==null||!owner.motion.Interactive||!owner.motion.ContentReady)return false;
            if(!owner.Session.Scene.Representations.Any(entity=>entity.Key.Equals(hit.Key)))return false;
            if(owner.WorkspacePanels!=null&&(!owner.WorkspacePanels.VisibleViews.Contains(hit.Key.ViewId)||!owner.WorkspacePanels.SourceVisible(hit.Key.EntityIndex)))return false;
            var spatial=owner.motion.SpatialPresentation;if(spatial!=null&&(spatial.PresentedClip.Enabled!=hit.Clip.Enabled||spatial.PresentedClip.Revision!=hit.Clip.Revision))return false;
            // A delayed result cannot seed a different rendered content pose.
            var current=owner.motion.transform.localToWorldMatrix;for(int i=0;i<16;i++)if(Mathf.Abs(current[i]-hit.ContentLocalToWorld[i])>.00001f)return false;
            var input=owner.GetComponent<TimelinePointerInput>();return input==null||input.NearestUiDistance(hit.Ray)>hit.RayDistance+.0001f;
        }
        RecordingGeometryGrabHit Rebase(RecordingGeometryGrabHit hit)
        {
            var frame=owner.motion.transform.localToWorldMatrix;var point=frame.MultiplyPoint3x4(hit.ContentLocalPoint);
            float depth=Vector3.Dot(point-hit.Ray.origin,hit.Ray.direction.normalized);
            if(!Finite(point)||!float.IsFinite(depth)||depth<=0||depth>(owner.theme?.grabRayDistance??5)||Vector3.Distance(point,hit.Ray.GetPoint(depth))>Mathf.Max(.01f,depth*.017455f))return null;
            var clip=owner.motion.SpatialPresentation?.PresentedClip??hit.Clip;
            if(!clip.ContainsWorldPoint(point))return null;
            return new RecordingGeometryGrabHit(point,hit.ContentLocalPoint,frame,depth,hit.Key,hit.Kind,hit.BlobId,hit.SampleTime,hit.Ray,clip,hit.PrimitiveIndex,hit.PoseIndex){Session=hit.Session,SourceGeneration=hit.SourceGeneration,SourcePresentationRequest=hit.SourcePresentationRequest,SceneRevision=hit.SceneRevision,InputGeneration=hit.InputGeneration,ResolvedAt=hit.ResolvedAt};
        }
        public bool TryGetCurrentHit(Ray ray,out RecordingGeometryGrabHit hit)
        {hit=cached;if(hit==null||Time.realtimeSinceStartupAsDouble-hit.ResolvedAt>.2||Vector3.Distance(ray.origin,hit.Ray.origin)>.003f||Vector3.Angle(ray.direction,hit.Ray.direction)>1||!Current(hit)){hit=null;return false;}return true;}
        public bool TryGetCurrentMiss(Ray ray)
        {
            if(!haveMiss||owner==null||!owner.Ready||owner.Session!=missSession||missSession==null||owner.Session.SourceGeneration!=missGeneration||owner.SourcePresentationRequest!=missRequest||owner.GeometryPickInputGeneration!=missInput||owner.Session.PresentationSceneRevision!=missRevision||owner.TimelineSeekPending||owner.motion==null||!owner.motion.Interactive||!owner.motion.ContentReady||Time.realtimeSinceStartupAsDouble-missTime>.2||Vector3.Distance(ray.origin,missRay.origin)>.003f||Vector3.Angle(ray.direction,missRay.direction)>1)return false;
            var clip=owner.motion.SpatialPresentation?.PresentedClip??default;if(clip.Enabled!=missClip.Enabled||clip.Revision!=missClip.Revision)return false;
            var frame=owner.motion.transform.localToWorldMatrix;for(int i=0;i<16;i++)if(Mathf.Abs(frame[i]-missFrame[i])>.00001f)return false;
            return true;
        }
        public void ObserveRay(Ray ray)
        {
            if(pending||Time.realtimeSinceStartupAsDouble<nextHover)return;nextHover=Time.realtimeSinceStartupAsDouble+.1;
            if(Request(ray,()=>true,hit=>{if(hit!=null)cached=hit;}))observing=pending;
        }
        public bool Request(Ray ray,Func<bool> stillHeld,Action<RecordingGeometryGrabHit> completed)
        {
            if(pending&&observing)Cancel();
            if(pending||owner==null||owner.picking?.Busy==true||!owner.Ready||owner.Session==null||owner.motion==null||!owner.motion.Interactive||owner.motion.manipulating||owner.TimelineSeekPending)return false;
            if(!Finite(ray.origin)||!Finite(ray.direction)||ray.direction.sqrMagnitude<.000001f)return false;
            uint view=owner.points?.SpatialViews?.HeroView??0;
            // Query only the hero tabletop view. Physical recorded-view panels keep their own UI owner; nearest-UI validation below rejects a front panel.
            var source=owner.Session.Scene.Representations.FirstOrDefault(entity=>entity.view_id==view&&(owner.WorkspacePanels?.SourceVisible(entity.entity_idx)??true));if(source==null)return false;
            var context=ViewContext.Read(source.Parameters);var session=owner.Session;long generation=session.SourceGeneration,request=owner.SourcePresentationRequest,inputGeneration=owner.GeometryPickInputGeneration,revision=session.PresentationSceneRevision;
            var serial=++token;held=stillHeld??(()=>true);continuation=completed;pending=true;deadline=Time.realtimeSinceStartupAsDouble+2.1;
            bool Valid()=>pending&&token==serial&&held()!=false&&owner!=null&&owner.Session==session&&session.SourceGeneration==generation&&owner.SourcePresentationRequest==request&&owner.GeometryPickInputGeneration==inputGeneration&&!owner.TimelineSeekPending&&owner.motion!=null&&owner.motion.Interactive&&owner.motion.ContentReady&&!owner.motion.manipulating;
            validity=Valid;
            int outstanding=2;bool allMiss=true,geometryMiss=false;RecordingGeometryGrabHit nearest=null;
            void Complete(RecordingGeometryGrabHit hit,bool definitiveMiss)
            {
                if(!Valid())return;
                allMiss&=hit==null&&definitiveMiss;
                if(hit!=null){hit.Session=session;hit.SourceGeneration=generation;hit.SourcePresentationRequest=request;hit.InputGeneration=inputGeneration;hit=Rebase(hit);if(hit!=null){hit.ResolvedAt=Time.realtimeSinceStartupAsDouble;if(!Current(hit))hit=null;}}
                if(hit!=null&&(nearest==null||hit.RayDistance<nearest.RayDistance))nearest=hit;
                if(--outstanding!=0)return;
                if(nearest!=null){nearest=Rebase(nearest);if(nearest!=null&&!Current(nearest))nearest=null;}
                var done=continuation;Cancel();LastResultWasMiss=nearest==null&&allMiss&&session.PresentationSceneRevision==revision;
                haveMiss=LastResultWasMiss;if(haveMiss){missSession=session;missGeneration=generation;missRequest=request;missInput=inputGeneration;missRevision=revision;missRay=ray;missTime=Time.realtimeSinceStartupAsDouble;missFrame=owner.motion.transform.localToWorldMatrix;missClip=owner.motion.SpatialPresentation?.PresentedClip??default;}
                if(nearest!=null)cached=nearest;done?.Invoke(nearest);
            }
            if(owner.picking!=null){geometryRequestId=owner.picking.RequestGeometryCapture(view,context.Origin,RoboticsMeshRenderer.Matrix(context.ViewFromRoot),ray,session.Scene.Cursor??session.Timeline.Current.t,Valid,hit=>Complete(hit,geometryMiss),owner.GeometryPickEpoch,miss=>geometryMiss=miss);if(geometryRequestId==0)Complete(null,false);}else Complete(null,false);
            float maximum=owner.theme?.grabRayDistance??5;var input=owner.GetComponent<TimelinePointerInput>();if(input!=null)maximum=Mathf.Min(maximum,input.NearestUiDistance(ray));
            if(!volumeQuery.Request(owner,ray,maximum,hit=>Complete(hit,volumeQuery.LastResultWasMiss)))Complete(null,owner.volumes==null||!owner.volumes.Visible.Any());
            return true;
        }
        void Update(){if(pending&&(validity?.Invoke()==false||owner==null||!owner.Ready||Time.realtimeSinceStartupAsDouble>deadline)){var done=continuation;Cancel();done?.Invoke(null);}}
        void OnDisable(){Cancel();cached=null;haveMiss=false;}
        void OnDestroy(){Cancel();volumeQuery.Dispose();}
        static bool Finite(Vector3 value)=>float.IsFinite(value.x)&&float.IsFinite(value.y)&&float.IsFinite(value.z);
    }
}
