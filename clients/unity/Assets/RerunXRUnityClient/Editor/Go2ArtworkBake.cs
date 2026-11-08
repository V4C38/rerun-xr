#if UNITY_EDITOR
using System.IO;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class Go2ArtworkBake
    {
        public static void Run(){var root=new GameObject("Go2 illustration source",typeof(MeshFilter),typeof(MeshRenderer));var mesh=ExampleModelResource.LoadMesh("Go2Robot");var material=new Material(Resources.Load<Shader>("TutorialRobot"));material.SetFloat("_Opacity",1);material.SetFloat("_Build",1);root.GetComponent<MeshFilter>().sharedMesh=mesh;root.GetComponent<MeshRenderer>().sharedMaterial=material;var go=new GameObject("Illustration camera",typeof(Camera));var camera=go.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.36f;camera.aspect=1.6f;camera.transform.position=new Vector3(.78f,.55f,.9f);camera.transform.LookAt(new Vector3(0,.2f,0));camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.clear;camera.nearClipPlane=.01f;camera.farClipPlane=10;var target=new RenderTexture(1024,640,24);target.Create();var pixels=new Texture2D(1024,640,TextureFormat.RGBA32,false);var old=RenderTexture.active;camera.targetTexture=target;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1024,640),0,0);pixels.Apply();File.WriteAllBytes("Assets/RerunXRUnityClient/Resources/RerunXR/Brand/Go2RobotIllustration.png",pixels.EncodeToPNG());RenderTexture.active=old;camera.targetTexture=null;target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(pixels);Object.DestroyImmediate(root);Object.DestroyImmediate(go);Object.DestroyImmediate(mesh);Object.DestroyImmediate(material);AssetDatabase.Refresh();Debug.Log("RERUN_XR_GO2_ILLUSTRATION_BAKED");}
    }
}
#endif
