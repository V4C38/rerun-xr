using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>One thin glass shell, one three-dimensional luminous core and one mesh of curved ribbons. Three passes.</summary>
    public sealed class NarratorOrbVisual : IDisposable
    {
        static readonly int Phase=Shader.PropertyToID("_Phase"),Envelope=Shader.PropertyToID("_Envelope"),Motion=Shader.PropertyToID("_Motion"),Activity=Shader.PropertyToID("_Activity"),Visibility=Shader.PropertyToID("_Visibility"),Hover=Shader.PropertyToID("_Hover");
        readonly Mesh[] meshes=new Mesh[3];readonly Material[] materials=new Material[3];readonly MeshRenderer[] renderers=new MeshRenderer[3];
        public Transform Root{get;}
        public int TriangleCount{get;}
        public bool RenderingReady
        {
            get{if(Root==null||!Root.gameObject.activeInHierarchy)return false;for(int i=0;i<renderers.Length;i++)if(renderers[i]==null||!renderers[i].enabled||materials[i]==null||meshes[i]==null)return false;return true;}
        }
        public NarratorOrbVisual(Transform parent)
        {
            var shell=Resources.Load<Shader>("AssistantOrb");var core=Resources.Load<Shader>("AssistantOrbCore");var ribbons=Resources.Load<Shader>("AssistantOrbWisps");
            if(shell==null||core==null||ribbons==null)throw new InvalidOperationException("Assistant narrator shaders are missing");
            var node=new GameObject("Assistant narrator");node.transform.SetParent(parent,false);Root=node.transform;
            meshes[0]=NarratorOrbGeometry.Sphere("Assistant glass shell",24,40,.5f);
            meshes[1]=NarratorOrbGeometry.GlowLayers();
            meshes[2]=NarratorOrbGeometry.Wisps();
            Shader[] shaders={shell,core,ribbons};
            for(int i=0;i<3;i++)
            {
                var part=i==0?node:new GameObject(i==1?"Assistant luminous core":"Assistant curved wisps");if(i!=0)part.transform.SetParent(Root,false);
                part.layer=NarrativeBackdropFeature.OrbLayer;
                part.AddComponent<MeshFilter>().sharedMesh=meshes[i];renderers[i]=part.AddComponent<MeshRenderer>();
                materials[i]=new Material(shaders[i]){name=meshes[i].name,enableInstancing=true};renderers[i].sharedMaterial=materials[i];
                renderers[i].shadowCastingMode=ShadowCastingMode.Off;renderers[i].receiveShadows=false;renderers[i].lightProbeUsage=LightProbeUsage.Off;renderers[i].reflectionProbeUsage=ReflectionProbeUsage.Off;
                TriangleCount+=meshes[i].triangles.Length/3;
            }
            SetWorldDiameter(NarratorOrbPresenter.ShellDiameter);Advance(0,0,1,0);
        }
        public void SetWorldDiameter(float diameter)
        {
            var inherited=Root.parent!=null?Root.parent.lossyScale:Vector3.one;
            Root.localScale=new Vector3(diameter/Mathf.Max(.000001f,Mathf.Abs(inherited.x)),diameter/Mathf.Max(.000001f,Mathf.Abs(inherited.y)),diameter/Mathf.Max(.000001f,Mathf.Abs(inherited.z)));
        }
        public void Advance(float phase,float envelope,float motion,float activity,float? interiorPhase=null,float hover=0)
        {
            for(int i=0;i<materials.Length;i++)
            {
                // Deliberately persistent: state changes alter light and shape, never an opacity/visibility animation.
                renderers[i].enabled=true;materials[i].SetFloat(Phase,i==0?phase:interiorPhase??phase);materials[i].SetFloat(Envelope,envelope);materials[i].SetFloat(Motion,motion);materials[i].SetFloat(Activity,activity);materials[i].SetFloat(Visibility,1);materials[i].SetFloat(Hover,hover);
            }
        }
        public void Dispose()
        {
            foreach(var mesh in meshes)Destroy(mesh);foreach(var material in materials)Destroy(material);if(Root!=null)Destroy(Root.gameObject);
        }
        static void Destroy(UnityEngine.Object value){if(value==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(value);else UnityEngine.Object.DestroyImmediate(value);}
    }
}
