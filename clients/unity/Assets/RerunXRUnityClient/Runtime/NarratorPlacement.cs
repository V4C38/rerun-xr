using System;
using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Persistent view-relative motion, swept UI avoidance and bounded route planning. Background geometry may overlap.</summary>
    public sealed class NarratorPlacement
    {
        readonly List<Vector3> candidates=new List<Vector3>(256);
        readonly List<Rect> leftExclusions=new List<Rect>(64),rightExclusions=new List<Rect>(64);
        readonly Vector3[] corners=new Vector3[8],uiCorners=new Vector3[4];
        static readonly Vector2[] subjectOffsets={new Vector2(.12f,.10f),new Vector2(-.12f,.10f),new Vector2(.12f,-.10f),new Vector2(-.12f,-.10f),new Vector2(.22f,0),new Vector2(-.22f,0)};
        static readonly Vector2[] sideOffsets={new Vector2(.55f,.22f),new Vector2(-.55f,.22f),new Vector2(.55f,-.25f),new Vector2(-.55f,-.25f),new Vector2(0,-.3f)};
        const int Width=17,Height=13,NodeCount=Width*Height;
        public const float ProjectionDepth=1.25f;
        const float Depth=ProjectionDepth;
        public const float CalmMaximumSpeed=.16f,CalmMaximumAcceleration=.35f;
        const float CalmDeadband=.12f,CalmRetargetDwell=1.4f;
        readonly Vector3[] grid=new Vector3[NodeCount];
        readonly bool[] legal=new bool[NodeCount],closed=new bool[NodeCount];
        readonly float[] costs=new float[NodeCount];
        readonly int[] previous=new int[NodeCount];
        readonly List<Vector3> route=new List<Vector3>(NodeCount);
        Vector3 localPosition,velocity,routeGoal;
        bool initialized,wasFrozen;Vector3 heldPosition;int previousCandidate=-1;float replanAge;
        bool calmInitialized,hadCalmSubject;Vector3 calmGoal,calmAnchor,pendingGoal;float pendingAge;
        public bool LastPlacementClear{get;private set;}
        public bool AtResolvedTarget{get;private set;}
        public float SafetyScale{get;private set;}=1;
        public bool Relocated=>false;
        public Vector3 LocalVelocity=>velocity;
        public void Reset(){initialized=calmInitialized=hadCalmSubject=wasFrozen=false;velocity=Vector3.zero;previousCandidate=-1;pendingAge=0;route.Clear();}
        public Vector3 Resolve(Camera camera,Vector3? subject,IReadOnlyList<RectTransform> protectedUi,float footprintRadius,bool frozen,float dt,Bounds? inspectedSubject=null,bool preferExactSubject=false,bool immediateRetarget=false)
        {
            var head=camera.transform;var idle=new Vector3(-.42f,-.13f,Depth);
            if(!initialized){localPosition=Visible(camera,head.TransformPoint(idle),footprintRadius)?idle:new Vector3(0,0,Depth);initialized=true;}
            dt=Mathf.Clamp(dt,0,.08f);replanAge+=dt;
            // UI overlap is permitted; do not launch avoidance flights as panels animate.
            CollectExclusions(camera,Array.Empty<RectTransform>(),null);
            var position=head.TransformPoint(localPosition);
            if(frozen&&!wasFrozen)heldPosition=localPosition;wasFrozen=frozen;
            candidates.Clear();Vector3? sourceAnchor=null;
            if(subject.HasValue){var anchor=head.InverseTransformPoint(subject.Value);if(anchor.z>.25f){anchor*=Depth/anchor.z;sourceAnchor=anchor;if(preferExactSubject)candidates.Add(anchor);foreach(var offset in subjectOffsets)candidates.Add(anchor+new Vector3(offset.x,offset.y,0));}}
            int anchorCount=candidates.Count;
            candidates.Add(idle);candidates.Add(new Vector3(-.42f,-.13f,Depth));
            foreach(var offset in sideOffsets)candidates.Add(new Vector3(offset.x,offset.y,Depth));
            int chosen=-1;float best=float.PositiveInfinity;SafetyScale=1;
            for(int i=0;i<candidates.Count;i++){
                var world=head.TransformPoint(candidates[i]);if(!Visible(camera,world,footprintRadius)||!Clear(camera,world,footprintRadius))continue;
                float score=preferExactSubject?(i==0?-10:0)+(candidates[i]-localPosition).sqrMagnitude*.1f+i*.025f+(i==previousCandidate?-.015f:0)+(anchorCount>0&&i>=anchorCount?2:0):
                    (candidates[i]-localPosition).sqrMagnitude+i*.0005f+(anchorCount>0&&i>=anchorCount?1:0);
                if(score<best){best=score;chosen=i;}
            }
            if(chosen<0){
                // Search the usable view, retaining a visible peripheral fallback even when UI fills it.
                for(int y=1;y<=Height;y++)for(int x=1;x<=Width;x++){
                    var world=camera.ViewportToWorldPoint(new Vector3(x/18f,y/14f,Depth));if(!Visible(camera,world,footprintRadius))continue;
                    var candidate=head.InverseTransformPoint(world);bool clear=Clear(camera,world,footprintRadius);
                    float edge=Mathf.Min(Mathf.Min(x/18f,1-x/18f),Mathf.Min(y/14f,1-y/14f));
                    float score=(clear?0:100+Overlap(camera,world,footprintRadius)*100)+(preferExactSubject?edge+(candidate-localPosition).sqrMagnitude*.05f:edge*.02f+(candidate-localPosition).sqrMagnitude);
                    if(score<best){best=score;chosen=candidates.Count;candidates.Add(candidate);}
                }
            }
            var goal=frozen&&Visible(camera,head.TransformPoint(heldPosition),footprintRadius)&&Clear(camera,head.TransformPoint(heldPosition),footprintRadius)?heldPosition:chosen>=0?candidates[chosen]:idle;previousCandidate=chosen;
            bool urgent=!Visible(camera,position,footprintRadius)||!Clear(camera,position,footprintRadius);
            if(preferExactSubject){calmInitialized=hadCalmSubject=false;pendingAge=0;}
            else goal=CalmGoal(camera,goal,sourceAnchor,footprintRadius,frozen,immediateRetarget,urgent,dt);
            bool directlyClear=SegmentClear(camera,localPosition,goal,footprintRadius);
            if(directlyClear)route.Clear();
            else if(replanAge>=.25f&&(route.Count==0||Vector3.Distance(routeGoal,goal)>.03f||!SegmentClear(camera,localPosition,route[0],footprintRadius))||route.Count==0&&Vector3.Distance(routeGoal,goal)>.03f){BuildRoute(camera,goal,footprintRadius);routeGoal=goal;replanAge=0;}
            while(route.Count>0&&Vector3.Distance(localPosition,route[0])<.014f)route.RemoveAt(0);
            var waypoint=route.Count>0?route[0]:goal;
            // Reading retains its existing controller. Other travel has a slower, softer arrival;
            // newly unsafe view/UI geometry bypasses dwell and uses the established safety response.
            float maximumSpeed=preferExactSubject?.65f:urgent?.4f:CalmMaximumSpeed;
            float maximumAcceleration=preferExactSubject?2.5f:urgent?1.2f:CalmMaximumAcceleration;
            float attraction=preferExactSubject||urgent?64:16,damping=preferExactSubject||urgent?16:8;
            float remaining=dt;
            while(remaining>0){float step=Mathf.Min(.01f,remaining);remaining-=step;
                var acceleration=Vector3.ClampMagnitude((waypoint-localPosition)*attraction-velocity*damping,maximumAcceleration);
                bool currentClear=Clear(camera,head.TransformPoint(localPosition),footprintRadius);
                float speed=velocity.magnitude;
                var stop=localPosition+(speed>.0001f?velocity/speed:Vector3.zero)*(speed*speed/(2*maximumAcceleration)+speed*.04f+.008f);
                if(!Visible(camera,head.TransformPoint(stop),footprintRadius)||currentClear&&!SegmentClear(camera,localPosition,stop,footprintRadius)||!preferExactSubject&&!urgent&&speed>maximumSpeed)acceleration=-velocity.normalized*maximumAcceleration;
                // Do not snap a fast reading/safety velocity to the calm cap when the mode changes.
                var nextVelocity=Vector3.ClampMagnitude(velocity+acceleration*step,Mathf.Max(maximumSpeed,speed));
                localPosition+=nextVelocity*step;velocity=nextVelocity;
            }
            position=head.TransformPoint(localPosition);
            LastPlacementClear=Visible(camera,position,footprintRadius)&&Clear(camera,position,footprintRadius);AtResolvedTarget=Vector3.Distance(localPosition,goal)<.085f;return position;
        }
        Vector3 CalmGoal(Camera camera,Vector3 proposed,Vector3? anchor,float radius,bool frozen,bool immediate,bool unsafeNow,float dt)
        {
            bool Legal(Vector3 point)=>Visible(camera,camera.transform.TransformPoint(point),radius)&&Clear(camera,camera.transform.TransformPoint(point),radius);
            void Accept(Vector3 point){calmGoal=point;calmAnchor=anchor??point;calmInitialized=true;pendingAge=0;pendingGoal=point;}
            if(frozen&&Legal(heldPosition)){Accept(heldPosition);hadCalmSubject=anchor.HasValue;return calmGoal;}
            if(!anchor.HasValue)
            {
                // Finishing/retiring a cue does not summon a return flight to a preferred idle slot.
                if(!calmInitialized||hadCalmSubject||!Legal(calmGoal)&&Legal(localPosition))Accept(localPosition);
                hadCalmSubject=false;
                if(!Legal(localPosition)&&Legal(proposed))Accept(proposed);
                return calmGoal;
            }
            hadCalmSubject=true;
            if(!calmInitialized||immediate||unsafeNow||!Legal(calmGoal)){Accept(proposed);return calmGoal;}
            // Keep a valid subject-side location while the subject and layout merely jitter around it.
            if(Vector3.Distance(anchor.Value,calmAnchor)<=CalmDeadband||Vector3.Distance(proposed,calmGoal)<=CalmDeadband){pendingAge=0;return calmGoal;}
            if(pendingAge==0||Vector3.Distance(proposed,pendingGoal)>.18f){pendingGoal=proposed;pendingAge=dt;}
            else{pendingGoal=proposed;pendingAge+=dt;}
            if(pendingAge>=CalmRetargetDwell)Accept(proposed);
            return calmGoal;
        }
        float Overlap(Camera camera,Vector3 point,float radius)
        {
            float total=0;for(int e=0;e<(camera.stereoEnabled?2:1);e++){var eye=Eye(camera,e);var footprint=Footprint(camera,point,radius,eye);foreach(var rect in eye==Camera.MonoOrStereoscopicEye.Right?rightExclusions:leftExclusions){float w=Mathf.Max(0,Mathf.Min(rect.xMax,footprint.xMax)-Mathf.Max(rect.xMin,footprint.xMin));float h=Mathf.Max(0,Mathf.Min(rect.yMax,footprint.yMax)-Mathf.Max(rect.yMin,footprint.yMin));total+=w*h;}}return total;
        }
        bool SegmentClear(Camera camera,Vector3 a,Vector3 b,float radius)
        {
            var first=camera.transform.TransformPoint(a);var last=camera.transform.TransformPoint(b);
            if(!Visible(camera,first,radius)||!Visible(camera,last,radius))return false;
            for(int e=0;e<(camera.stereoEnabled?2:1);e++){
                var eye=Eye(camera,e);var fa=Footprint(camera,first,radius,eye);var fb=Footprint(camera,last,radius,eye);
                foreach(var rect in eye==Camera.MonoOrStereoscopicEye.Right?rightExclusions:leftExclusions){
                    var expanded=Rect.MinMaxRect(rect.xMin-Mathf.Max(fa.width,fb.width)*.5f,rect.yMin-Mathf.Max(fa.height,fb.height)*.5f,rect.xMax+Mathf.Max(fa.width,fb.width)*.5f,rect.yMax+Mathf.Max(fa.height,fb.height)*.5f);
                    if(Intersects(fa.center,fb.center,expanded))return false;
                }
            }return true;
        }
        static bool Intersects(Vector2 a,Vector2 b,Rect rect)
        {
            var delta=b-a;float low=0,high=1;
            bool Axis(float start,float step,float min,float max){if(Mathf.Abs(step)<.000001f)return start>=min&&start<=max;float one=(min-start)/step,two=(max-start)/step;if(one>two){float swap=one;one=two;two=swap;}low=Mathf.Max(low,one);high=Mathf.Min(high,two);return low<=high;}
            return Axis(a.x,delta.x,rect.xMin,rect.xMax)&&Axis(a.y,delta.y,rect.yMin,rect.yMax);
        }
        void BuildRoute(Camera camera,Vector3 goal,float radius)
        {
            route.Clear();int start=-1,end=-1;float startDistance=float.PositiveInfinity,endDistance=float.PositiveInfinity;
            bool escaping=!Clear(camera,camera.transform.TransformPoint(localPosition),radius);
            for(int i=0;i<NodeCount;i++){
                grid[i]=camera.transform.InverseTransformPoint(camera.ViewportToWorldPoint(new Vector3((i%Width+1)/18f,(i/Width+1)/14f,Depth)));
                var world=camera.transform.TransformPoint(grid[i]);legal[i]=Visible(camera,world,radius)&&Clear(camera,world,radius);costs[i]=float.PositiveInfinity;closed[i]=false;previous[i]=-1;if(!legal[i])continue;
                float a=(grid[i]-localPosition).sqrMagnitude,b=(grid[i]-goal).sqrMagnitude;
                if(a<startDistance&&(escaping||SegmentClear(camera,localPosition,grid[i],radius))){start=i;startDistance=a;}
                if(b<endDistance&&SegmentClear(camera,grid[i],goal,radius)){end=i;endDistance=b;}
            }
            if(start<0||end<0)return;costs[start]=0;
            for(int pass=0;pass<NodeCount;pass++){
                int current=-1;float best=float.PositiveInfinity;for(int i=0;i<NodeCount;i++)if(legal[i]&&!closed[i]){float score=costs[i]+Vector3.Distance(grid[i],grid[end]);if(score<best){best=score;current=i;}}
                if(current<0)return;if(current==end){route.Add(goal);for(int i=end;i>=0;i=previous[i])route.Add(grid[i]);route.Reverse();return;}closed[current]=true;
                int cx=current%Width,cy=current/Width;
                for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++){
                    int nx=cx+x,ny=cy+y;if(x==0&&y==0||nx<0||nx>=Width||ny<0||ny>=Height)continue;int next=ny*Width+nx;
                    if(!legal[next]||closed[next]||!SegmentClear(camera,grid[current],grid[next],radius))continue;
                    float cost=costs[current]+Vector3.Distance(grid[current],grid[next]);if(cost<costs[next]){costs[next]=cost;previous[next]=current;}
                }
            }
        }
        static Camera.MonoOrStereoscopicEye Eye(Camera camera,int index)=>!camera.stereoEnabled?Camera.MonoOrStereoscopicEye.Mono:index==0?Camera.MonoOrStereoscopicEye.Left:Camera.MonoOrStereoscopicEye.Right;
        static Rect Footprint(Camera camera,Vector3 point,float radius,Camera.MonoOrStereoscopicEye eye)
        {
            var center=camera.WorldToViewportPoint(point,eye);var corner=camera.WorldToViewportPoint(point+(camera.transform.right+camera.transform.up)*radius,eye);
            float x=Mathf.Abs(corner.x-center.x),y=Mathf.Abs(corner.y-center.y);return new Rect(center.x-x,center.y-y,x*2,y*2);
        }
        static bool Visible(Camera camera,Vector3 point,float radius)
        {
            for(int i=0;i<(camera.stereoEnabled?2:1);i++){var eye=Eye(camera,i);var center=camera.WorldToViewportPoint(point,eye);var bounds=Footprint(camera,point,radius,eye);if(center.z<.6f||bounds.xMin<.06f||bounds.xMax>.94f||bounds.yMin<.08f||bounds.yMax>.92f)return false;}return true;
        }
        bool Clear(Camera camera,Vector3 point,float radius)
        {
            for(int i=0;i<(camera.stereoEnabled?2:1);i++){var eye=Eye(camera,i);var sphere=Footprint(camera,point,radius,eye);foreach(var rect in eye==Camera.MonoOrStereoscopicEye.Right?rightExclusions:leftExclusions)if(sphere.Overlaps(rect))return false;}return true;
        }
        void CollectExclusions(Camera camera,IReadOnlyList<RectTransform> protectedUi,Bounds? inspected)
        {
            leftExclusions.Clear();rightExclusions.Clear();
            for(int e=0;e<(camera.stereoEnabled?2:1);e++){var eye=Eye(camera,e);
                var list=eye==Camera.MonoOrStereoscopicEye.Right?rightExclusions:leftExclusions;
                foreach(var rect in protectedUi){if(rect==null||!rect.gameObject.activeInHierarchy)continue;rect.GetWorldCorners(uiCorners);Project(camera,eye,uiCorners,4,list);}
                if(inspected.HasValue){var bounds=inspected.Value;for(int i=0;i<8;i++)corners[i]=new Vector3((i&1)==0?bounds.min.x:bounds.max.x,(i&2)==0?bounds.min.y:bounds.max.y,(i&4)==0?bounds.min.z:bounds.max.z);Project(camera,eye,corners,8,list);}
            }
        }
        static void Project(Camera camera,Camera.MonoOrStereoscopicEye eye,Vector3[] points,int count,List<Rect> list)
        {
            float left=float.PositiveInfinity,right=float.NegativeInfinity,bottom=float.PositiveInfinity,top=float.NegativeInfinity;bool front=false;
            for(int i=0;i<count;i++){var v=camera.WorldToViewportPoint(points[i],eye);if(v.z<=0)continue;front=true;left=Mathf.Min(left,v.x);right=Mathf.Max(right,v.x);bottom=Mathf.Min(bottom,v.y);top=Mathf.Max(top,v.y);}
            if(front)list.Add(Rect.MinMaxRect(left-.012f,bottom-.012f,right+.012f,top+.012f));
        }
    }
}
