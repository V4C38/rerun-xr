using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Target-only, per-eye silhouette masks from the completed production mesh/point draws.</summary>
    [DefaultExecutionOrder(2200)]
    public sealed class TutorialSilhouette : MonoBehaviour
    {
        WorkspacePresenter owner;RenderTexture left,right;Material mask,outline;GameObject quad;public float Progress;public bool Visible;public RenderTexture MaskTexture=>left;public uint? SourceEntity;
        public void Initialize(WorkspacePresenter p){owner=p;mask=new Material(Resources.Load<Shader>("TutorialMask"));outline=new Material(Resources.Load<Shader>("TutorialSilhouette"));left=Target("Left tutorial silhouette");right=Target("Right tutorial silhouette");quad=new GameObject("Spatial silhouette outline",typeof(RectTransform),typeof(Canvas),typeof(CanvasRenderer),typeof(RawImage));quad.transform.SetParent(owner.view.transform,false);quad.transform.localPosition=Vector3.forward*.25f;quad.transform.localRotation=Quaternion.identity;quad.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var image=quad.GetComponent<RawImage>();image.material=outline;image.raycastTarget=false;outline.SetTexture("_LeftMask",left);outline.SetTexture("_RightMask",right);}
        static RenderTexture Target(string name){var rt=new RenderTexture(768,768,16,RenderTextureFormat.ARGB32){name=name,filterMode=FilterMode.Bilinear};rt.Create();return rt;}
        void LateUpdate(){
            if(owner==null||quad==null)return;quad.SetActive(Visible&&SourceEntity.HasValue&&owner.Ready&&owner.motion.ContentReady);if(!quad.activeSelf)return;
            var camera=owner.view;float height=2*.25f*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f);quad.GetComponent<RectTransform>().sizeDelta=new Vector2(height*Mathf.Max(camera.aspect,1.5f)*1.5f,height*1.5f);
            // A playing source replaces/clears its draw inventory each frame.
            // Populate the same final hero draw list before its mask consumes it;
            // the camera callback reuses this per-render submission.
            owner.RenderSpatialPresentation();
            Render(left,Camera.StereoscopicEye.Left);if(camera.stereoEnabled)Render(right,Camera.StereoscopicEye.Right);else Graphics.Blit(left,right);
            outline.SetColor("_Accent",owner.theme.tutorialAccent);outline.SetFloat("_Progress",Progress);float stroke=Mathf.Tan(owner.theme.tutorialStrokeDegrees*Mathf.Deg2Rad*.5f)/Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f);outline.SetVector("_StrokeUV",new Vector4(stroke/Mathf.Max(.1f,camera.aspect),stroke,0,0));
            var center=camera.WorldToViewportPoint(owner.MapBase.Center);outline.SetVector("_Center",new Vector4(center.x,center.y,0,0));
        }
        void Render(RenderTexture target,Camera.StereoscopicEye eye){
            var camera=owner.view;var projection=camera.stereoEnabled?camera.GetStereoProjectionMatrix(eye):camera.projectionMatrix;var view=camera.stereoEnabled?camera.GetStereoViewMatrix(eye):camera.worldToCameraMatrix;
            var cmd=CommandBufferPool.Get("Tutorial silhouette source mask");cmd.SetRenderTarget(target);cmd.ClearRenderTarget(true,true,Color.clear);uint id=owner.points.SpatialViews?.HeroView??0;
            void Draw(PickDraw draw,bool points){var props=new MaterialPropertyBlock();WorkspaceCircleClipBinding.Bind(props,owner.motion.SpatialPresentation?.PresentedClip??WorkspaceCircleClipSnapshot.Disabled);props.SetBuffer("_Geometry",draw.Buffer);props.SetMatrix("_Scene",draw.Scene*draw.RootFromGeometry);props.SetMatrix("_ViewProjection",GL.GetGPUProjectionMatrix(projection,true)*view);props.SetInt("_Kind",points?0:1);props.SetInt("_Offset",draw.BaseOffset);props.SetInt("_Count",points?draw.Count:draw.Mesh.Vertices);props.SetFloat("_Radius",points?Mathf.Max(.001f,draw.MaxWorldRadius):0);props.SetMatrix("_InverseView",view.inverse);if(!points){props.SetInt("_IndicesOffset",draw.Mesh.IndicesOffset);props.SetInt("_UvOffset",draw.Mesh.TexcoordsOffset);props.SetInt("_HasTexture",draw.Texture!=null?1:0);props.SetTexture("_SurfaceTexture",draw.Texture??Texture2D.whiteTexture);}cmd.DrawProcedural(Matrix4x4.identity,mask,0,MeshTopology.Triangles,draw.Count*(points?6:3),1,props);}
            try{foreach(var draw in owner.points.PickDraws(id))if(SourceEntity.HasValue&&draw.Entity.entity_idx==SourceEntity.Value)Draw(draw,true);foreach(var draw in owner.meshes.PickDraws(id))if(SourceEntity.HasValue&&draw.Entity.entity_idx==SourceEntity.Value)Draw(draw,false);Graphics.ExecuteCommandBuffer(cmd);}
            finally{CommandBufferPool.Release(cmd);}
        }
        void OnDestroy(){if(quad!=null)Destroy(quad);if(left!=null){left.Release();Destroy(left);}if(right!=null){right.Release();Destroy(right);}if(mask!=null)Destroy(mask);if(outline!=null)Destroy(outline);}
    }
}
