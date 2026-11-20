using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    public sealed class ExampleHero:MonoBehaviour
    {
        readonly PreviewRotation interaction=new PreviewRotation();
        readonly List<Mesh> meshes=new List<Mesh>();
        readonly List<Renderer> renderers=new List<Renderer>();
        readonly List<FeatureAnnotation> annotations=new List<FeatureAnnotation>();
        NarrativeScreen screen;RerunTheme theme;Transform model;Material material;
        ResearchVehiclePresentation vehicle;float opacity,age;bool shown;
#if UNITY_EDITOR
        public Pose? EditorCapturePose { get; set; }
        public float EditorCaptureScale { get; set; } = 1;
        public Func<int, string> EditorCaptureLabel { get; set; }
        public Func<int, Vector3, Vector3> EditorCaptureLabelOffset { get; set; }
        public bool EditorCaptureReady => opacity >= .999f && annotations.TrueForAll(label => label.IsPresented);
#endif
        public bool Captured=>interaction.Captured;
        public bool Visible=>opacity>.001f;
        public void Initialize(NarrativeScreen narration,RerunTheme colors){screen=narration;theme=colors;material=new Material(Resources.Load<Shader>("TutorialRobot"));}
        public void Show(ExampleIntroduction value)
        {
            value=ExampleIntroduction.For(value.Id=="local"?null:value.Id);HideImmediately();model=new GameObject(value.Id+" introduction model").transform;model.SetParent(transform,false);
            if(value.HeroResource=="SensorVehicle"){vehicle=ResearchVehiclePresentation.Create(model);renderers.AddRange(vehicle.GetComponentsInChildren<Renderer>());}else if(value.HeroResource!=null){var mesh=ExampleModelResource.LoadMesh(value.HeroResource);meshes.Add(mesh);var node=new GameObject("Recorded model",typeof(MeshFilter),typeof(MeshRenderer));node.transform.SetParent(model,false);node.GetComponent<MeshFilter>().sharedMesh=mesh;AddRenderer(node.GetComponent<Renderer>());}
            for(int i=0;i<value.Features.Count;i++)
            {
                int index=i;
                var feature=value.Features[index];
                var node=new GameObject("Feature "+feature.Title);
                node.transform.SetParent(transform,false);
                var annotation=node.AddComponent<FeatureAnnotation>();
                annotation.NarrateOnPresentation=false;
                string description=feature.Description;
                string title=feature.Title;
#if UNITY_EDITOR
                if(EditorCaptureLabelOffset!=null)description=null;
                if(EditorCaptureLabel!=null)title=EditorCaptureLabel(index);
#endif
                annotation.Initialize(screen.View,theme,title,description,
                    ()=>model.TransformPoint(feature.Position),feature.Radius,()=>LabelOffset(index,model.TransformPoint(feature.Position)));
                annotations.Add(annotation);
            }
            interaction.Reset(value.InitialYaw);shown=true;age=0;
        }
        Vector3 LabelOffset(int index,Vector3 target)
        {
#if UNITY_EDITOR
            if(EditorCaptureLabelOffset!=null)return EditorCaptureLabelOffset(index,target);
#endif
            return screen.transform.right*(index%2==0?-.48f:.18f)-screen.transform.up*.07f;
        }
        void AddRenderer(Renderer renderer){renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;renderers.Add(renderer);}
        Bounds Bounds(){var bounds=new Bounds(model.position,Vector3.zero);foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);return bounds;}
        public bool TryNear(Vector3 tip,Transform head,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;if(!shown||opacity<.99f||model==null)return false;distance=Vector3.Distance(Bounds().ClosestPoint(tip),tip);ray=new Ray(tip-head.forward*.3f,head.forward);return distance<.06f;}
        internal bool TryPointerHit(Ray ray,out float distance)
        {
            distance=0;
            return shown&&opacity>.99f&&model!=null&&Bounds().IntersectRay(ray,out distance);
        }
        public bool Pointer(Ray ray,bool held,Transform head)=>shown&&opacity>.99f&&model!=null&&interaction.Pointer(ray,held,Bounds(),head);
        public void CancelInteraction()=>interaction.Cancel();
        public void Hide(){shown=false;interaction.Cancel();foreach(var annotation in annotations)annotation.Hide();}
        public void HideImmediately(){Hide();opacity=0;foreach(var annotation in annotations)if(annotation!=null){annotation.gameObject.SetActive(false);Destroy(annotation.gameObject);}annotations.Clear();foreach(var mesh in meshes)Destroy(mesh);meshes.Clear();renderers.Clear();if(model!=null){model.gameObject.SetActive(false);Destroy(model.gameObject);}model=null;vehicle=null;}
        void LateUpdate(){if(model==null)return;float dt=PresentationTime.DeltaTime;age+=dt;interaction.Advance(dt);bool reveal=shown&&age>=.6f;opacity=Mathf.MoveTowards(opacity,reveal?1:0,dt/.7f);material.SetFloat("_Opacity",opacity);vehicle?.SetOpacity(opacity);var pose=new Pose(screen.HeroPosition,screen.transform.rotation);
#if UNITY_EDITOR
            if(EditorCapturePose.HasValue)pose=EditorCapturePose.Value;
#endif
            model.SetPositionAndRotation(pose.position,pose.rotation*Quaternion.Euler(0,interaction.Yaw,0));float scale=.75f*Mathf.SmoothStep(0,1,opacity)*interaction.HoverScale;
#if UNITY_EDITOR
            if(EditorCapturePose.HasValue)scale*=EditorCaptureScale;
#endif
            model.localScale=Vector3.one*scale;for(int i=0;i<annotations.Count;i++)if(shown&&age>=1.3f+i*.15f)annotations[i].Show();}
        void OnDestroy(){HideImmediately();if(material!=null)Destroy(material);}
    }
}
