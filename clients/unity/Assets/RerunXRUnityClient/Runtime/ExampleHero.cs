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
        ExampleIntroduction profile;float opacity,age;bool shown;
        public bool Captured=>interaction.Captured;
        public bool Visible=>opacity>.001f;
        public void Initialize(NarrativeScreen narration,RerunTheme colors){screen=narration;theme=colors;material=new Material(Resources.Load<Shader>("TutorialRobot"));}
        public void Show(ExampleIntroduction value)
        {
            HideImmediately();profile=value;model=new GameObject(value.Id+" introduction model").transform;model.SetParent(transform,false);
            if(value.HeroResource!=null){var mesh=ExampleModelResource.LoadMesh(value.HeroResource);meshes.Add(mesh);var node=new GameObject("Recorded model",typeof(MeshFilter),typeof(MeshRenderer));node.transform.SetParent(model,false);node.GetComponent<MeshFilter>().sharedMesh=mesh;AddRenderer(node.GetComponent<Renderer>());}
            else if(value.Id=="arkit-scenes"){
                Part(PrimitiveType.Cube,new Vector3(0,.16f,0),new Vector3(.22f,.32f,.018f),new Color(.32f,.34f,.38f));
                Part(PrimitiveType.Cube,new Vector3(0,.16f,.011f),new Vector3(.2f,.30f,.004f),new Color(.055f,.07f,.1f));
                Part(PrimitiveType.Cube,new Vector3(-.06f,.264f,-.012f),new Vector3(.063f,.063f,.008f),new Color(.18f,.19f,.21f));
                foreach(var feature in value.Features)Part(PrimitiveType.Sphere,feature.Position,Vector3.one*.018f,new Color(.025f,.035f,.045f));
            }else if(value.Id=="dicom-mri"){
                for(int i=0;i<48;i++){float a=i*Mathf.PI*2/48;var node=Part(PrimitiveType.Cube,new Vector3(Mathf.Cos(a)*.17f,.24f+Mathf.Sin(a)*.17f,0),new Vector3(.065f,.055f,.20f),new Color(.75f,.79f,.82f));node.localRotation=Quaternion.Euler(0,0,a*Mathf.Rad2Deg);}
                Part(PrimitiveType.Cube,new Vector3(0,.08f,-.21f),new Vector3(.12f,.035f,.4f),new Color(.32f,.4f,.48f));Part(PrimitiveType.Cube,new Vector3(0,.035f,-.22f),new Vector3(.075f,.07f,.12f),new Color(.6f,.65f,.7f));
            }
            for(int i=0;i<value.Features.Count;i++){int index=i;var node=new GameObject("Feature "+value.Features[i].Title);node.transform.SetParent(transform,false);var annotation=node.AddComponent<FeatureAnnotation>();annotation.Initialize(screen.View,theme,value.Features[i].Title,value.Features[i].Description,()=>model.TransformPoint(profile.Features[index].Position),profile.Features[i].Radius,()=>screen.transform.TransformPoint(new Vector3(index%2==0?-550:240,profile.Features.Count==3?60-index*180:-80+index*100,0))-model.TransformPoint(profile.Features[index].Position));annotations.Add(annotation);}
            interaction.Reset(value.InitialYaw);shown=true;age=0;
        }
        Transform Part(PrimitiveType type,Vector3 position,Vector3 size,Color color){var node=GameObject.CreatePrimitive(type);node.transform.SetParent(model,false);node.transform.localPosition=position;node.transform.localScale=size;Destroy(node.GetComponent<Collider>());var renderer=node.GetComponent<Renderer>();AddRenderer(renderer);var block=new MaterialPropertyBlock();block.SetColor("_Tint",color);renderer.SetPropertyBlock(block);return node.transform;}
        void AddRenderer(Renderer renderer){renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;renderers.Add(renderer);}
        Bounds Bounds(){var bounds=new Bounds(model.position,Vector3.zero);foreach(var renderer in renderers)bounds.Encapsulate(renderer.bounds);return bounds;}
        public bool TryNear(Vector3 tip,Transform head,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;if(!shown||opacity<.99f||model==null)return false;distance=Vector3.Distance(Bounds().ClosestPoint(tip),tip);ray=new Ray(tip-head.forward*.3f,head.forward);return distance<.06f;}
        public bool Pointer(Ray ray,bool held,Transform head)=>shown&&opacity>.99f&&model!=null&&interaction.Pointer(ray,held,Bounds(),head);
        public void CancelInteraction()=>interaction.Cancel();
        public void Hide(){shown=false;interaction.Cancel();foreach(var annotation in annotations)annotation.Hide();}
        public void HideImmediately(){Hide();opacity=0;foreach(var annotation in annotations)if(annotation!=null){annotation.gameObject.SetActive(false);Destroy(annotation.gameObject);}annotations.Clear();foreach(var mesh in meshes)Destroy(mesh);meshes.Clear();renderers.Clear();if(model!=null){model.gameObject.SetActive(false);Destroy(model.gameObject);}model=null;}
        void LateUpdate(){if(model==null)return;float dt=PresentationTime.DeltaTime;age+=dt;interaction.Advance(dt);bool reveal=shown&&age>=.6f;opacity=Mathf.MoveTowards(opacity,reveal?1:0,dt/.7f);material.SetFloat("_Opacity",opacity);model.SetPositionAndRotation(screen.HeroPosition,screen.transform.rotation*Quaternion.Euler(0,interaction.Yaw,0));model.localScale=Vector3.one*(.75f*Mathf.SmoothStep(0,1,opacity)*interaction.HoverScale);for(int i=0;i<annotations.Count;i++)if(shown&&age>=1.3f+i*.15f)annotations[i].Show();}
        void OnDestroy(){HideImmediately();if(material!=null)Destroy(material);}
    }
}
