using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;
namespace RerunXR.Presentation
{
    /// <summary>One physical shallow cloud, including its pose, conservative bounds and opacity.</summary>
    public sealed class NarrativeBrushVolume:MonoBehaviour
    {
        public const float ClearanceMetres=.05f,ThicknessMetres=.035f;
        static readonly List<NarrativeBrushVolume> active=new List<NarrativeBrushVolume>();
        Mesh mesh;Material material;Transform geometry;MeshRenderer brushRenderer;Canvas canvas;
        Vector2 size;float progress=1;bool registered;
        readonly List<CanvasGroup> opacityGroups=new List<CanvasGroup>();
        public Material Material=>material;
        public Bounds RenderedBounds=>brushRenderer!=null?brushRenderer.bounds:default;
        public static bool HasVisibleClouds=>active.Exists(volume=>volume!=null&&volume.brushRenderer!=null&&volume.brushRenderer.enabled);
        // Existing callers observe the effect, not a second refraction material.
        public static bool RefractionVisible=>HasVisibleClouds;
        void Register(){if(registered)return;registered=true;active.Add(this);if(active.Count==1)RenderPipelineManager.beginCameraRendering+=PrepareCamera;}
        void Unregister(){if(!registered)return;registered=false;active.Remove(this);if(active.Count==0)RenderPipelineManager.beginCameraRendering-=PrepareCamera;}
        static void PrepareCamera(ScriptableRenderContext context,Camera camera){foreach(var volume in active)if(volume!=null)volume.Prepare();}
        void OnEnable(){Register();Prepare();}
        void OnDisable(){Unregister();if(brushRenderer!=null)brushRenderer.enabled=false;}
        public void Initialize(int seed,bool readable=false)
        {
            canvas=GetComponentInParent<Canvas>();
            var shader=Resources.Load<Shader>("StartupStrokes");
            // Cosmetic availability must never prevent the surrounding UI from being created.
            if(shader==null||!shader.isSupported){enabled=false;return;}
            material=new Material(shader){renderQueue=NarrativeBackdropFeature.CloudQueue,enableInstancing=true};
            material.SetFloat("_Seed",Mathf.Abs(seed%997)*.173f);material.SetFloat("_BlurStrength",readable?1:0);
            var node=new GameObject("Narrative cloud",typeof(MeshFilter),typeof(MeshRenderer));geometry=node.transform;geometry.SetParent(transform,false);node.layer=gameObject.layer;
            brushRenderer=node.GetComponent<MeshRenderer>();brushRenderer.sharedMaterial=material;brushRenderer.shadowCastingMode=ShadowCastingMode.Off;brushRenderer.receiveShadows=false;
            mesh=new Mesh{name="Narrative cloud unit bounds"};mesh.vertices=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,1,0),new Vector3(1,1,0),new Vector3(0,0,1),new Vector3(1,0,1),new Vector3(0,1,1),new Vector3(1,1,1)};
            mesh.triangles=new[]{0,2,1,1,2,3,4,5,6,5,7,6,0,1,4,1,5,4,2,6,3,3,6,7,0,4,2,2,4,6,1,3,5,3,7,5};mesh.RecalculateBounds();node.GetComponent<MeshFilter>().sharedMesh=mesh;
            Register();Prepare();
        }
        public void SetProgress(float value){progress=value;Prepare();}
        public void Resize(Vector2 value){size=value;Prepare();}
        void Prepare()
        {
            if(material==null||geometry==null)return;
            var axis=transform.TransformVector(Vector3.forward);
            // UI basis vectors are millimetres: normalizing their cross product
            // with Vector3.normalized incorrectly returns zero below Unity's 1e-5
            // threshold. The inverse-transpose is the geometric plane normal,
            // including nonuniform/sheared ancestors, without that underflow.
            var normal=transform.worldToLocalMatrix.transpose.MultiplyVector(Vector3.forward);float normalLength=normal.magnitude;
            normal=normalLength>0&&float.IsFinite(normalLength)?normal/normalLength:Vector3.zero;
            if(Vector3.Dot(normal,axis)<0)normal=-normal;
            float depthScale=Vector3.Dot(normal,axis);
            bool visible=isActiveAndEnabled&&gameObject.activeInHierarchy&&size.x>0&&size.y>0&&depthScale>1e-8f&&(canvas==null||canvas.isActiveAndEnabled);
            // The transparent RawImage is a layout marker, not the rendered cloud.
            // CanvasRenderer.GetInheritedAlpha also includes that marker's own zero
            // alpha after Canvas rebuild, which used to switch the separate mesh off.
            float alpha=visible?InheritedGroupOpacity():0;
            brushRenderer.enabled=alpha>.001f;
            // Convert metres through the actual parent axis, including inherited
            // scaling, startup pulses and reparented tutorial controls.
            if(depthScale>1e-8f){geometry.localPosition=new Vector3(-size.x*.5f,-size.y*.775f,0)+transform.InverseTransformVector(normal*ClearanceMetres);geometry.localScale=new Vector3(size.x,size.y*1.55f,ThicknessMetres/depthScale);}
            material.SetFloat("_Opacity",alpha);material.SetFloat("_TimeProgress",progress);
        }
        float InheritedGroupOpacity()
        {
            float alpha=1;
            for(var parent=transform;parent!=null;parent=parent.parent){
                parent.GetComponents(opacityGroups);bool stop=false;
                foreach(var group in opacityGroups){if(!group.isActiveAndEnabled)continue;alpha*=group.alpha;stop|=group.ignoreParentGroups;}
                if(stop)break;
            }
            return alpha;
        }
        public void RefreshVisibility()=>Prepare();
        void LateUpdate()=>Prepare();
        static void DestroyOwned(Object value){if(value==null)return;if(Application.isPlaying)Destroy(value);else DestroyImmediate(value);}
        void OnDestroy(){Unregister();DestroyOwned(mesh);DestroyOwned(material);}
    }
}
