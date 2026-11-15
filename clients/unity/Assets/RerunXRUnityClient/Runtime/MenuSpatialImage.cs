using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Curated source illustrations with matched baked depth in the existing UI aperture. Never alters the source texture or hit geometry.</summary>
    [DisallowMultipleComponent]
    public sealed class MenuSpatialImage : MonoBehaviour
    {
        [Serializable] sealed class Catalog { public Profile[] images; }
        [Serializable] sealed class Profile
        {
            public string source_resource,presentation_resource,depth_resource;
            public float max_depth_metres;
            [NonSerialized] public Texture2D source,presentation,depth;
        }
        sealed class MenuReference {public Vector3 Eye;}
        static readonly ConditionalWeakTable<Transform,MenuReference> references=new ConditionalWeakTable<Transform,MenuReference>();
        static Catalog catalog;
        static readonly int WorldToImage=Shader.PropertyToID("_WorldToImage"),ImageRect=Shader.PropertyToID("_ImageRect"),
            UvRect=Shader.PropertyToID("_UvRect"),ReferenceEye=Shader.PropertyToID("_ReferenceEye"),Depth=Shader.PropertyToID("_Depth");
        RawImage image;Material owned;Profile profile;Func<bool> reducedMotion;
        Transform referenceFrame;Vector3 referenceEye;bool haveReference;
        public bool SpatialEnabled { get; set; } = true;
        public float MaximumDepthMetres => profile?.max_depth_metres??0;

        public static void Attach(RawImage target,Func<bool> reduced=null)
        {
            if(target==null||target.texture==null)return;
            if(catalog==null){
                var entries=new System.Collections.Generic.List<Profile>();
                foreach(var resource in new[]{"RerunXR/MenuDepth/index","RerunXR/MenuDepth/banner"}){
                    var json=Resources.Load<TextAsset>(resource);if(json==null)continue;
                    var loaded=JsonUtility.FromJson<Catalog>(json.text);if(loaded?.images!=null)entries.AddRange(loaded.images);
                }
                catalog=new Catalog{images=entries.ToArray()};
            }
            if(catalog?.images==null)return;
            foreach(var entry in catalog.images){
                if(entry.source==null)entry.source=Resources.Load<Texture2D>(entry.source_resource);
                if(entry.presentation==null&&!string.IsNullOrEmpty(entry.presentation_resource))entry.presentation=Resources.Load<Texture2D>(entry.presentation_resource);
                if(!string.IsNullOrEmpty(entry.presentation_resource)&&entry.presentation==null)continue;
                if(target.texture!=entry.source&&target.texture!=entry.presentation)continue;
                if(entry.depth==null)entry.depth=Resources.Load<Texture2D>(entry.depth_resource);
                if(entry.depth==null)return;
                var shader=Resources.Load<Shader>("MenuSpatialImage");if(shader==null||!shader.isSupported)return;
                var effect=target.GetComponent<MenuSpatialImage>()??target.gameObject.AddComponent<MenuSpatialImage>();
                if(entry.presentation!=null)target.texture=entry.presentation;
                effect.image=target;effect.profile=entry;effect.reducedMotion=reduced;
                if(effect.owned==null){effect.owned=new Material(shader);var owner=target.GetComponent<OwnedUiMaterial>()??target.gameObject.AddComponent<OwnedUiMaterial>();owner.Value=effect.owned;}
                effect.owned.SetTexture("_DepthTex",entry.depth);target.material=effect.owned;return;
            }
        }
        void OnEnable(){haveReference=false;RenderPipelineManager.beginCameraRendering+=BeforeCamera;}
        void OnDisable(){RenderPipelineManager.beginCameraRendering-=BeforeCamera;}
        void BeforeCamera(ScriptableRenderContext context,Camera camera)
        {
            if(image==null||image.canvas==null||!image.canvas.isActiveAndEnabled||(camera.cullingMask&(1<<gameObject.layer))==0)return;
            if(camera.cameraType!=CameraType.Game)return;
            PrepareForCamera(camera);
        }
        /// <summary>Also used by deterministic render verification; reference follows the canvas, not world space.</summary>
        public void PrepareForCamera(Camera camera)
        {
            if(owned==null||image==null||camera==null)return;
            var rect=image.rectTransform;var bounds=rect.rect;var crop=image.uvRect;
            referenceFrame=image.canvas.rootCanvas.transform;
            var driver=referenceFrame.GetComponent<MotionSystem>();
            bool fullyOpen=!Application.isPlaying||driver==null||driver.role==MotionRole.Workspace||driver.RevealPhase>=.99999f;
            if(!haveReference&&fullyOpen){var shared=references.GetValue(referenceFrame,frame=>new MenuReference{Eye=frame.InverseTransformPoint(camera.transform.position)});referenceEye=shared.Eye;haveReference=true;}
            owned.SetMatrix(WorldToImage,rect.worldToLocalMatrix);
            owned.SetVector(ImageRect,new Vector4(bounds.x,bounds.y,bounds.width,bounds.height));
            owned.SetVector(UvRect,new Vector4(crop.x,crop.y,crop.width,crop.height));
            owned.SetVector(ReferenceEye,haveReference?rect.InverseTransformPoint(referenceFrame.TransformPoint(referenceEye)):rect.InverseTransformPoint(camera.transform.position));
            // Page-body enlargement must not change relief; uniform panel scaling still does.
            float bodyScale=Mathf.Abs(rect.lossyScale.z)/Mathf.Max(.000001f,Mathf.Abs(referenceFrame.lossyScale.z));
            owned.SetFloat(Depth,fullyOpen&&haveReference&&SpatialEnabled&&!(reducedMotion?.Invoke()??false)?profile.max_depth_metres/(.0006f*Mathf.Max(.000001f,bodyScale)):0);
        }
        public void ResetReference(){if(referenceFrame!=null)references.Remove(referenceFrame);haveReference=false;}
    }
}
