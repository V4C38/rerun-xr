using System;
using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Both-eye exclusion tests and stable candidate selection. Background geometry may overlap.</summary>
    public sealed class NarratorPlacement
    {
        readonly List<Vector3> candidates=new List<Vector3>(256);
        readonly List<Rect> leftExclusions=new List<Rect>(64),rightExclusions=new List<Rect>(64);
        readonly Vector3[] corners=new Vector3[8],uiCorners=new Vector3[4];
        static readonly Vector2[] subjectOffsets={new Vector2(.12f,.10f),new Vector2(-.12f,.10f),new Vector2(.12f,-.10f),new Vector2(-.12f,-.10f),new Vector2(.22f,0),new Vector2(-.22f,0)};
        static readonly Vector2[] sideOffsets={new Vector2(.55f,.22f),new Vector2(-.55f,.22f),new Vector2(.55f,-.25f),new Vector2(-.55f,-.25f),new Vector2(0,-.3f)};
        Vector3 position,velocity;bool initialized;int previousCandidate=-1;
        public bool LastPlacementClear{get;private set;}
        public float SafetyScale{get;private set;}=1;
        public bool Relocated{get;private set;}
        public void Reset(){initialized=false;velocity=Vector3.zero;previousCandidate=-1;}
        public Vector3 Resolve(Camera camera,Vector3? subject,IReadOnlyList<RectTransform> protectedUi,float footprintRadius,bool frozen,float dt,Bounds? inspectedSubject=null)
        {
            var head=camera.transform;float depth=1.25f;var idle=head.position+head.forward*depth+head.right*.42f-head.up*.13f;
            if(!initialized){position=idle;initialized=true;}
            Relocated=false;CollectExclusions(camera,protectedUi,inspectedSubject);
            if(frozen&&Visible(camera,position,footprintRadius*SafetyScale)&&Clear(camera,position,footprintRadius*SafetyScale)){LastPlacementClear=true;return position;}
            candidates.Clear();
            if(subject.HasValue){var local=head.InverseTransformPoint(subject.Value);if(local.z>.25f){float originalDepth=local.z;local.z=Mathf.Clamp(local.z,.8f,2);local.x*=local.z/originalDepth;local.y*=local.z/originalDepth;var anchor=head.TransformPoint(local);foreach(var offset in subjectOffsets)candidates.Add(anchor+head.right*offset.x+head.up*offset.y);}}
            int anchorCount=candidates.Count;
            candidates.Add(idle);candidates.Add(head.position+head.forward*depth-head.right*.42f-head.up*.13f);
            foreach(var offset in sideOffsets)candidates.Add(head.position+head.forward*depth+head.right*offset.x+head.up*offset.y);
            int preferredCount=candidates.Count;
            // Search the usable viewport when the preferred side slots are occupied.
            // Background geometry is allowed; text/UI and the inspected subject are hard exclusions.
            int chosen=-1;SafetyScale=1;
            for(int scaleStep=0;scaleStep<3&&chosen<0;scaleStep++){
                float scale=1-scaleStep*.15f;
                for(int pass=0;pass<2&&chosen<0;pass++){
                if(pass==1&&candidates.Count==preferredCount)for(int y=1;y<14;y++)for(int x=1;x<18;x++)candidates.Add(camera.ViewportToWorldPoint(new Vector3(x/18f,y/14f,depth)));
                float best=float.PositiveInfinity;
                for(int i=pass==0?0:preferredCount;i<(pass==0?preferredCount:candidates.Count);i++){
                    var candidate=candidates[i];if(!Visible(camera,candidate,footprintRadius*scale)||!Clear(camera,candidate,footprintRadius*scale))continue;
                    float score=Vector3.SqrMagnitude(candidate-position)+(i==previousCandidate?-.15f:0)+i*(anchorCount==0?.08f:.001f)+(anchorCount>0&&i>=anchorCount?.4f:0);
                    if(score<best){best=score;chosen=i;SafetyScale=scale;}
                }
                }
            }
            if(chosen<0){LastPlacementClear=false;velocity=Vector3.zero;return position;}
            var target=candidates[chosen];previousCandidate=chosen;float radius=footprintRadius*SafetyScale;
            // Test movement as well as the destination; never fly across protected text.
            bool pathClear=true;for(int step=0;step<=12;step++)if(!Clear(camera,Vector3.Lerp(position,target,step/12f),radius)){pathClear=false;break;}
            if(!pathClear||!Visible(camera,position,radius)){position=target;velocity=Vector3.zero;Relocated=true;}
            else position=Vector3.SmoothDamp(position,target,ref velocity,.4f,.65f,Mathf.Max(.001f,dt));
            LastPlacementClear=Visible(camera,position,radius)&&Clear(camera,position,radius);
            return position;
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
