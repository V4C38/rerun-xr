using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class TrackedHandPresentation : MonoBehaviour
    {
        GameObject left,right;Material material;
        void Start()
        {
            var head=Camera.main;if(head==null)return;
            material=new Material(Resources.Load<Shader>("XRHands/HandOverlay"));
            left=Create("Left Hand Tracking",head.transform.parent);right=Create("Right Hand Tracking",head.transform.parent);
        }
        GameObject Create(string name,Transform origin)
        {
            var prefab=Resources.Load<GameObject>("XRHands/"+name);if(prefab==null)return null;
            var value=Instantiate(prefab,origin,false);value.transform.localPosition=Vector3.zero;value.transform.localRotation=Quaternion.identity;
            foreach(var renderer in value.GetComponentsInChildren<Renderer>(true))renderer.sharedMaterial=material;return value;
        }
        void OnDestroy(){if(left!=null)Destroy(left);if(right!=null)Destroy(right);if(material!=null)Destroy(material);}
    }
}
