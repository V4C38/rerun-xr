using System;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>One source-bound navigation goal, including pending delivery; delivery never implies arrival.</summary>
    public sealed class NavigationGoalMarker:MonoBehaviour
    {
        WorkspacePresenter owner;Mesh ring;Material material;MaterialPropertyBlock properties;string store;uint view;bool active;
        public bool Active=>active;
        public Bounds RootBounds=>ring!=null?ring.bounds:default;
        public Matrix4x4 SceneMatrix=>owner.points.SceneMatrixFor(view);
        public int TriangleCount=>ring!=null?ring.triangles.Length/3:0;
        public void Initialize(WorkspacePresenter value)
        {
            owner=value;material=new Material(Resources.Load<Shader>("WorkspaceDataStroke"));properties=new MaterialPropertyBlock();
            ring=new Mesh{name="Acknowledged goal ring"};
        }
        public void Clear(){active=false;}
        public bool Present(PickResult hit)
        {
            var entity=owner.Session?.Scene.Representations.FirstOrDefault(e=>e.view_id==hit.Key.ViewId);
            if(entity==null)return false;
            var context=ViewContext.Read(entity.Parameters);
            if(context.Origin!=hit.SpaceOrigin)return false;
            var fromRoot=RoboticsMeshRenderer.Matrix(context.ViewFromRoot);
            if(Mathf.Abs(fromRoot.determinant)<1e-12f)return false;
            var rootFromOrigin=fromRoot.inverse;var p=hit.Position;
            var center=rootFromOrigin.MultiplyPoint3x4(new Vector3((float)p[0],(float)p[1],(float)p[2]));
            var up=rootFromOrigin.MultiplyVector((context.Recorded?WorkspacePresenter.Axes(context.Coordinates):owner.points.wireToUnity).inverse.MultiplyVector(Vector3.up)).normalized;
            var tangent=Vector3.Cross(up,Mathf.Abs(up.y)<.9f?Vector3.up:Vector3.right).normalized;var bitangent=Vector3.Cross(up,tangent);
            const int segments=48;var vertices=new Vector3[segments*2];var triangles=new int[segments*6];
            for(var i=0;i<segments;i++){var angle=i*(Mathf.PI*2/segments);var direction=tangent*Mathf.Cos(angle)+bitangent*Mathf.Sin(angle);vertices[2*i]=center+direction*.10f+up*.002f;vertices[2*i+1]=center+direction*.085f+up*.002f;var next=(i+1)%segments;var t=6*i;triangles[t]=2*i;triangles[t+1]=2*next;triangles[t+2]=2*i+1;triangles[t+3]=2*i+1;triangles[t+4]=2*next;triangles[t+5]=2*next+1;}
            ring.Clear();ring.vertices=vertices;ring.colors32=Enumerable.Repeat(new Color32(255,255,255,255),vertices.Length).ToArray();ring.triangles=triangles;ring.RecalculateBounds();store=(string)owner.Session.Recording?["store_id"];view=hit.Key.ViewId;active=true;return true;
        }
        void LateUpdate(){if(owner?.points?.SpatialViews==null)RenderPass();}
        public void RenderPass(Camera renderCamera=null,int renderLayer=0)
        {
            if(!active||owner==null||!owner.motion.ContentReady||owner.motion.Visibility==WorkspaceVisibility.Hidden||owner.Session==null||store!=(string)owner.Session.Recording?["store_id"]||!owner.points.Allows(view))return;
            var color=owner.theme.selection;color.a*=owner.motion.Opacity;material.color=color;owner.points.BindCircleClip(properties,renderCamera);
            var matrix=owner.points.SceneMatrixFor(view);var bounds=ring.bounds;var transformed=new Bounds(matrix.MultiplyPoint3x4(bounds.center),Vector3.one*10);
            Graphics.RenderMesh(new RenderParams(material){matProps=properties,camera=renderCamera!=null?renderCamera:owner.points.RenderCamera,layer=renderCamera!=null?renderLayer:owner.points.DrawLayer,worldBounds=transformed,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},ring,0,matrix);
        }
        void OnDestroy(){if(material!=null)Destroy(material);if(ring!=null)Destroy(ring);}
    }
}
