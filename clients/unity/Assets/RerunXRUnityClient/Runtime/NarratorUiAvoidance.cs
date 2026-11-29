using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Stable world-space destinations around the actual presented UI rectangles. Never consumes a head pose.</summary>
    public sealed class NarratorUiAvoidance
    {
        public const float Gap=.025f;
        struct Surface { public Transform Context;public Matrix4x4 LocalToWorld,WorldToLocal;public Rect Bounds;public float ScaleX,ScaleY;public bool Reserved; }
        readonly List<Surface> surfaces=new List<Surface>();
        readonly Dictionary<int,Surface> reservations=new Dictionary<int,Surface>();
        readonly Dictionary<int,Surface> recordingSlots=new Dictionary<int,Surface>();
        Transform authoredText;
        Vector3 localSeat,routeStart,routeEnd;bool boundedSeat,routing;
        public const float MaximumSeatAdjustment=.65f;
        public void SetAuthoredText(Transform frame){authoredText=frame;}
        public void ResetContext(){haveTarget=haveWaypoint=leftOnly=boundedSeat=false;candidates.Clear();visited.Clear();}
        readonly List<int> retiredReservations=new List<int>();
        readonly List<Canvas> canvases=new List<Canvas>();
        readonly HashSet<Canvas> windowCanvases=new HashSet<Canvas>();
        readonly Dictionary<Canvas,Transform> windowOwners=new Dictionary<Canvas,Transform>();
        readonly List<Graphic> graphics=new List<Graphic>();
        readonly List<RectTransform> protectedUi=new List<RectTransform>();
        readonly List<NarrativeScreen> screens=new List<NarrativeScreen>();
        readonly List<Vector3> candidates=new List<Vector3>();
        readonly HashSet<Vector3Int> visited=new HashSet<Vector3Int>();
        readonly Vector3[] corners=new Vector3[4];
        Vector3 requested,safeTarget;
        bool haveTarget;
        bool haveWaypoint;Vector3 waypoint,waypointGoal;
        public const float RouteMargin=.14f;
        float groupHalfWidth,groupBottom;
        bool leftOnly;Vector3 leftOrigin,leftRight;float leftLimit;
        public void SetGroup(Vector2 captionSize,bool skipVisible){groupHalfWidth=Mathf.Max(NarratorOrbPresenter.ReservedClearanceRadius,captionSize.x*.5f,skipVisible?.09f:0);groupBottom=(skipVisible?-.226f:-NarratorOrbPresenter.ReservedClearanceRadius-NarratorCaptionPresenter.SphereGap)-captionSize.y;}
        public void SetLeftBoundary(bool enabled,Vector3 origin=default,Vector3 right=default,float limit=0){leftOnly=enabled;leftOrigin=origin;leftRight=right;leftLimit=limit;}
        public int SurfaceCount=>surfaces.Count;
        public bool LastClear{get;private set;}=true;
        public void Refresh(Transform owner,RectTransform caption,RectTransform skip)
        {
            surfaces.Clear();canvases.Clear();windowCanvases.Clear();windowOwners.Clear();owner.GetComponentsInChildren(false,canvases);
            // Window chrome is intentionally a separate world root so it can
            // survive content scaling/minimizing. Include that presented canvas too.
            foreach(var window in PanelWindowController.Windows)if(window!=null&&window.Target!=null&&(window.Target==owner||window.Target.IsChildOf(owner))&&window.ControlFrame!=null){var canvas=window.ControlFrame.GetComponent<Canvas>();if(canvas!=null){windowCanvases.Add(canvas);windowOwners[canvas]=window.Target;if(!canvases.Contains(canvas))canvases.Add(canvas);}}
            foreach(var canvas in canvases){
                if(!canvas.isActiveAndEnabled||canvas.renderMode!=RenderMode.WorldSpace||canvas.transform==caption||skip!=null&&skip.IsChildOf(canvas.transform)||canvas.GetComponentInParent<NarrativeScreen>()!=null)continue;
                graphics.Clear();canvas.GetComponentsInChildren(false,graphics);bool visible=false,interactive=false;Vector2 min=Vector2.one*float.PositiveInfinity,max=Vector2.one*float.NegativeInfinity;
                foreach(var graphic in graphics){
                    if(graphic.canvas!=canvas||!graphic.isActiveAndEnabled||graphic.color.a*graphic.canvasRenderer.GetInheritedAlpha()<=.01f)continue;
                    var frame=graphic.rectTransform;if(Mathf.Abs(frame.rect.width*frame.lossyScale.x*frame.rect.height*frame.lossyScale.y)<1e-9f)continue;
                    frame.GetWorldCorners(corners);foreach(var corner in corners){var local=(Vector2)canvas.transform.InverseTransformPoint(corner);min=Vector2.Min(min,local);max=Vector2.Max(max,local);}visible=true;interactive|=graphic.raycastTarget||graphic.GetComponent<ButtonActivationGuard>()!=null;
                }
                // Decorative backdrops have no controls. Actual window fills,
                // buttons and content canvases retain their complete visible extent.
                if(visible&&(interactive||windowCanvases.Contains(canvas)||canvas.GetComponentInChildren<RerunPanelChrome>()!=null))Add(canvas.transform,Rect.MinMaxRect(min.x,min.y,max.x,max.y),windowOwners.TryGetValue(canvas,out var context)?context:canvas.transform);
            }
            screens.Clear();owner.GetComponentsInChildren(false,screens);protectedUi.Clear();foreach(var screen in screens)screen.CollectNarrationProtectedUi(protectedUi);
            foreach(var frame in protectedUi)if(frame!=null&&frame.gameObject.activeInHierarchy&&!(authoredText!=null&&frame.IsChildOf(authoredText)&&frame.name=="Narration glyph protection"))Add(frame,frame.rect);
            retiredReservations.Clear();foreach(var pair in reservations){if(pair.Value.Context==null||!pair.Value.Context.gameObject.activeInHierarchy)retiredReservations.Add(pair.Key);else surfaces.Add(pair.Value);}foreach(var key in retiredReservations)reservations.Remove(key);
        }
        public void Reserve(Transform context,Rect bounds,Matrix4x4 world,bool intended){
            if(context==null)return;int key=context.GetInstanceID();
            float x=world.MultiplyVector(Vector3.right).magnitude,y=world.MultiplyVector(Vector3.up).magnitude;if(x<1e-7f||y<1e-7f)return;
            var surface=new Surface{Context=context,Bounds=bounds,LocalToWorld=world,WorldToLocal=world.inverse,ScaleX=x,ScaleY=y,Reserved=true};
            // Keep the logical recording slot through loading/minimization/hiding.
            // A destroyed owner is the only reason to retire it. Visible surfaces
            // still override this reservation with their actual presented bounds.
            if(context.GetComponent<PanelGrabAnchor>()!=null&&(intended||recordingSlots.ContainsKey(key)))recordingSlots[key]=surface;
            if(intended)reservations[key]=surface;else reservations.Remove(key);
        }
        public bool RevealReady(Transform context,Vector3 current,Vector3 route,float radius){if(context==null||!reservations.TryGetValue(context.GetInstanceID(),out var surface))return true;return !Blocks(current,radius+Gap,surface)&&!SegmentBlocked(current,route,radius+Gap,surface);}
        void Add(Transform frame,Rect bounds,Transform context=null)
        {
            float x=frame.TransformVector(Vector3.right).magnitude,y=frame.TransformVector(Vector3.up).magnitude;
            if(x<1e-7f||y<1e-7f)return;
            surfaces.Add(new Surface{Context=context??frame,LocalToWorld=frame.localToWorldMatrix,WorldToLocal=frame.worldToLocalMatrix,Bounds=bounds,ScaleX=x,ScaleY=y});
        }
        public bool TryMenuAnchor(Transform menu,out Vector3 anchor,out Vector3 right,out float limit){
            right=Vector3.ProjectOnPlane(menu.right,Vector3.up).normalized;if(right.sqrMagnitude<.5f)right=Vector3.right;
            float left=float.PositiveInfinity,top=float.NegativeInfinity;bool found=false;
            foreach(var surface in surfaces)if(surface.Context==menu||surface.Context.IsChildOf(menu))for(int i=0;i<4;i++){var point=surface.LocalToWorld.MultiplyPoint3x4(new Vector3((i&1)==0?surface.Bounds.xMin:surface.Bounds.xMax,(i&2)==0?surface.Bounds.yMin:surface.Bounds.yMax,0))-menu.position;left=Mathf.Min(left,Vector3.Dot(point,right));top=Mathf.Max(top,point.y);found=true;}
            float width=Mathf.Max(groupHalfWidth,NarratorOrbPresenter.ReservedClearanceRadius)*(Mathf.Abs(right.x)+Mathf.Abs(right.z));limit=left-width-.025f;
            anchor=found?menu.position+right*limit+Vector3.up*(top-NarratorOrbPresenter.ReservedClearanceRadius):Vector3.zero;return found;
        }
        public bool TryTextAnchor(Transform frame,Rect bounds,out Vector3 anchor,out Vector3 right,out float limit){
            right=Vector3.ProjectOnPlane(frame.right,Vector3.up).normalized;if(right.sqrMagnitude<.5f)right=Vector3.right;
            float left=float.PositiveInfinity,top=float.NegativeInfinity;
            for(int i=0;i<4;i++){var point=frame.TransformPoint(new Vector3((i&1)==0?bounds.xMin:bounds.xMax,(i&2)==0?bounds.yMin:bounds.yMax,0))-frame.position;left=Mathf.Min(left,Vector3.Dot(point,right));top=Mathf.Max(top,point.y);}
            limit=left-Mathf.Max(groupHalfWidth,NarratorOrbPresenter.ReservedClearanceRadius)*(Mathf.Abs(right.x)+Mathf.Abs(right.z))-.025f;
            anchor=frame.position+right*limit+Vector3.up*(top-NarratorOrbPresenter.ReservedClearanceRadius);return float.IsFinite(anchor.sqrMagnitude);
        }
        public bool TryRecordingAnchor(MotionSystem workspace,out Transform frame,out Vector3 anchor,out Vector3 right,out float limit){
            frame=null;anchor=default;right=Vector3.right;limit=0;if(workspace==null)return false;
            var panels=workspace.GetComponentsInChildren<PanelGrabAnchor>(true);
            bool auxiliary=false;
            foreach(var panel in panels)if(Eligible(panel)&&panel.Seat==PanelSeat.Auxiliary)auxiliary=true;
            PanelGrabAnchor reference=null;
            foreach(var panel in panels)if(Eligible(panel)&&(auxiliary?panel.Seat==PanelSeat.Auxiliary:panel.Seat!=PanelSeat.Entities)){reference=panel;break;}
            if(reference==null)return false;
            // This frame comes from a panel's actual presented pose, never the
            // head-following layout heading or the voice/focus target.
            frame=reference.transform;right=Vector3.ProjectOnPlane(frame.right,Vector3.up).normalized;if(right.sqrMagnitude<.5f)right=Vector3.right;
            var axis=right;var origin=workspace.PanelOrigin;float edge=float.NegativeInfinity,bottom=float.PositiveInfinity,top=float.NegativeInfinity;Vector3 outer=default;bool found=false;
            foreach(var panel in panels){if(!Eligible(panel)||(auxiliary?panel.Seat!=PanelSeat.Auxiliary:panel.Seat==PanelSeat.Entities))continue;
                bool presented=false;
                if(panel.TargetVisible&&panel.gameObject.activeInHierarchy)foreach(var surface in surfaces)if(!surface.Reserved&&(surface.Context==panel.transform||surface.Context.IsChildOf(panel.transform))){Include(surface);presented=true;}
                if(!presented){
                    if(recordingSlots.TryGetValue(panel.transform.GetInstanceID(),out var slot))Include(slot);
                    else if(panel.transform is RectTransform rect){
                        // First loading frame, before the reveal owner publishes.
                        var driver=panel.Driver;float scale=Mathf.Max(driver.targetScale,.000001f);var bounds=rect.rect;var window=panel.GetComponent<PanelWindowController>();
                        if(window!=null){bounds.xMin-=.03f/scale;bounds.xMax+=.03f/scale;bounds.yMin-=panel.DockBottomOutset/scale;bounds.yMax+=(.0375f*workspace.theme.controlDistanceMaximum+.006f)/scale;}
                        Include(new Surface{Context=panel.transform,Bounds=bounds,LocalToWorld=Matrix4x4.TRS(driver.targetPosition,driver.targetRotation,Vector3.one*scale)});
                    }
                }
            }
            if(!found)return false;
            limit=edge+Mathf.Max(groupHalfWidth,NarratorOrbPresenter.ReservedClearanceRadius)*(Mathf.Abs(right.x)+Mathf.Abs(right.z))+Gap;
            anchor=outer+right*(limit-Vector3.Dot(outer-origin,right))+Vector3.up*((bottom+top)*.5f-outer.y);return true;
            bool Eligible(PanelGrabAnchor panel)=>panel!=null&&panel.Workspace==workspace&&panel.Driver!=null&&panel.Driver.role==MotionRole.Panel;
            void Include(Surface surface){for(int i=0;i<4;i++){
                var point=surface.LocalToWorld.MultiplyPoint3x4(new Vector3((i&1)==0?surface.Bounds.xMin:surface.Bounds.xMax,(i&2)==0?surface.Bounds.yMin:surface.Bounds.yMax,0));
                float x=Vector3.Dot(point-origin,axis);if(x>edge){edge=x;outer=point;}bottom=Mathf.Min(bottom,point.y);top=Mathf.Max(top,point.y);found=true;
            }}
        }
        public Vector3 Resolve(Vector3 desired,float clearanceRadius)
        {
            localSeat=desired;boundedSeat=true;
            float radius=Mathf.Max(0,clearanceRadius)+Gap;
            // Once chosen, a clear destination remains fixed through head motion,
            // breathing scale changes, and small panel/target noise. A real obstacle
            // entering that destination or a changed semantic target replans it.
            if(haveTarget&&(desired-requested).sqrMagnitude<.00000001f&&Permitted(safeTarget)&&Clear(safeTarget,radius,out _)){LastClear=true;return safeTarget;}
            candidates.Clear();visited.Clear();Queue(desired);
            for(int count=0;count<128&&candidates.Count>0;count++){
                int best=0;float score=float.PositiveInfinity;
                for(int i=0;i<candidates.Count;i++){float value=(candidates[i]-desired).sqrMagnitude+(haveTarget?(candidates[i]-safeTarget).sqrMagnitude*.03f:0);if(value<score){score=value;best=i;}}
                var point=candidates[best];candidates.RemoveAt(best);
                if(Clear(point,radius,out var surface)){requested=desired;safeTarget=point;haveTarget=true;LastClear=true;return point;}
                var local=surface.WorldToLocal.MultiplyPoint3x4(point);LocalGroup(surface,point,radius,out var min,out var max);float x=.003f/surface.ScaleX,y=.003f/surface.ScaleY;
                Queue(surface.LocalToWorld.MultiplyPoint3x4(local+Vector3.right*(surface.Bounds.xMin-max.x-x)));
                Queue(surface.LocalToWorld.MultiplyPoint3x4(local+Vector3.right*(surface.Bounds.xMax-min.x+x)));
                Queue(surface.LocalToWorld.MultiplyPoint3x4(local+Vector3.up*(surface.Bounds.yMin-max.y-y)));
                Queue(surface.LocalToWorld.MultiplyPoint3x4(local+Vector3.up*(surface.Bounds.yMax-min.y+y)));
            }
            LastClear=false;haveTarget=false;return desired;
        }
        public bool IsClear(Vector3 centre,float clearanceRadius)=>Clear(centre,Mathf.Max(0,clearanceRadius)+Gap,out _);
        public Vector3 Route(Vector3 current,Vector3 goal,float clearanceRadius){
            routing=true;routeStart=current;routeEnd=goal;try {
            float radius=Mathf.Max(0,clearanceRadius)+Gap;
            if(haveWaypoint&&(goal-waypointGoal).sqrMagnitude<.0001f&&(current-waypoint).sqrMagnitude>.000625f&&Clear(waypoint,radius,out _)&&(!Clear(current,radius,out _)||PathClear(current,waypoint,radius)))return waypoint;
            haveWaypoint=false;
            if(!Clear(current,radius,out _)){
                // A newly reserved, still hidden surface can contain the group.
                // Escape smoothly before its existing reveal owner admits paint.
                var savedRequested=requested;var savedSafe=safeTarget;var savedSeat=localSeat;bool savedLeft=leftOnly,savedBounded=boundedSeat,savedHave=haveTarget,savedClear=LastClear;haveTarget=leftOnly=false;
                var escape=Resolve(current,clearanceRadius+RouteMargin);requested=savedRequested;safeTarget=savedSafe;localSeat=savedSeat;leftOnly=savedLeft;boundedSeat=savedBounded;haveTarget=savedHave;LastClear=savedClear;
                waypoint=escape;waypointGoal=goal;haveWaypoint=true;return escape;
            }
            if(PathClear(current,goal,radius))return goal;
            float best=float.PositiveInfinity;Vector3 chosen=current;
            foreach(var surface in surfaces){
                var local=surface.WorldToLocal.MultiplyPoint3x4(current);LocalGroup(surface,current,radius+RouteMargin,out var min,out var max);
                float left=surface.Bounds.xMin-(max.x-local.x)-.003f/surface.ScaleX,right=surface.Bounds.xMax-(min.x-local.x)+.003f/surface.ScaleX;
                float bottom=surface.Bounds.yMin-(max.y-local.y)-.003f/surface.ScaleY,top=surface.Bounds.yMax-(min.y-local.y)+.003f/surface.ScaleY;
                for(int i=0;i<4;i++){
                    var candidate=surface.LocalToWorld.MultiplyPoint3x4(new Vector3((i&1)==0?left:right,(i&2)==0?bottom:top,local.z));
                    if(!Permitted(candidate)||(candidate-current).sqrMagnitude<.000625f||!Clear(candidate,radius,out _)||!PathClear(current,candidate,radius))continue;
                    float score=Vector3.Distance(current,candidate)+Vector3.Distance(candidate,goal)+(PathClear(candidate,goal,radius)?0:.05f);
                    if(score<best){best=score;chosen=candidate;}
                }
            }
            waypoint=chosen;waypointGoal=goal;haveWaypoint=true;return chosen;
            }finally{routing=false;}
        }
        bool PathClear(Vector3 a,Vector3 b,float radius){foreach(var surface in surfaces)if(SegmentBlocked(a,b,radius,surface))return false;return true;}
        bool SegmentBlocked(Vector3 a,Vector3 b,float radius,Surface surface){
            var start=surface.WorldToLocal.MultiplyPoint3x4(a);var end=surface.WorldToLocal.MultiplyPoint3x4(b);LocalGroup(surface,a,radius,out var min,out var max);
            float left=surface.Bounds.xMin-(max.x-start.x),right=surface.Bounds.xMax-(min.x-start.x),bottom=surface.Bounds.yMin-(max.y-start.y),top=surface.Bounds.yMax-(min.y-start.y);
            float enter=0,exit=1;return Slab(start.x,end.x-start.x,left,right,ref enter,ref exit)&&Slab(start.y,end.y-start.y,bottom,top,ref enter,ref exit)&&enter<=exit;
        }
        static bool Slab(float origin,float direction,float min,float max,ref float enter,ref float exit){if(Mathf.Abs(direction)<1e-8f)return origin>=min&&origin<=max;float a=(min-origin)/direction,b=(max-origin)/direction;if(a>b){float swap=a;a=b;b=swap;}enter=Mathf.Max(enter,a);exit=Mathf.Min(exit,b);return enter<=exit;}
        bool Permitted(Vector3 point){
            if(routing){var segment=routeEnd-routeStart;float t=segment.sqrMagnitude>1e-8f?Mathf.Clamp01(Vector3.Dot(point-routeStart,segment)/segment.sqrMagnitude):0;return (point-(routeStart+segment*t)).sqrMagnitude<=(MaximumSeatAdjustment+RouteMargin)*(MaximumSeatAdjustment+RouteMargin);}
            return (!boundedSeat||(point-localSeat).sqrMagnitude<=MaximumSeatAdjustment*MaximumSeatAdjustment)&&(!leftOnly||Vector3.Dot(point-leftOrigin,leftRight)<=leftLimit+.00001f);
        }
        void Queue(Vector3 point){if(leftOnly){float excess=Vector3.Dot(point-leftOrigin,leftRight)-leftLimit;if(excess>0)point-=leftRight*excess;}if(!Permitted(point)||!float.IsFinite(point.sqrMagnitude)||!visited.Add(new Vector3Int(Mathf.RoundToInt(point.x*2000),Mathf.RoundToInt(point.y*2000),Mathf.RoundToInt(point.z*2000))))return;candidates.Add(point);}
        void LocalGroup(Surface surface,Vector3 centre,float radius,out Vector3 min,out Vector3 max){min=Vector3.one*float.PositiveInfinity;max=Vector3.one*float.NegativeInfinity;float extra=Mathf.Max(0,radius-NarratorOrbPresenter.ReservedClearanceRadius-Gap);float width=Mathf.Max(radius,groupHalfWidth+Gap+extra),bottom=Mathf.Min(-radius,groupBottom-Gap-extra);for(int i=0;i<8;i++){var point=surface.WorldToLocal.MultiplyPoint3x4(centre+new Vector3((i&1)==0?-width:width,(i&2)==0?bottom:radius,(i&4)==0?-width:width));min=Vector3.Min(min,point);max=Vector3.Max(max,point);}}
        bool Blocks(Vector3 centre,float radius,Surface surface){LocalGroup(surface,centre,radius,out var min,out var max);return min.x<=surface.Bounds.xMax&&max.x>=surface.Bounds.xMin&&min.y<=surface.Bounds.yMax&&max.y>=surface.Bounds.yMin;}
        bool Clear(Vector3 centre,float radius,out Surface blocked){foreach(var surface in surfaces)if(Blocks(centre,radius,surface)){blocked=surface;return false;}blocked=default;return true;}
    }
}
