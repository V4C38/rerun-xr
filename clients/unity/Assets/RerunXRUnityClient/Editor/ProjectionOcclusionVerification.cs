#if UNITY_EDITOR
using System;using System.IO;using System.Linq;using Newtonsoft.Json.Linq;using RerunXR.Presentation;using UnityEngine;
namespace RerunXR.Spikes.Editor {
 public static class ProjectionOcclusionVerification {
  public static void Check(string output){
   var source=UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).FirstOrDefault(renderer=>renderer.name=="Calibrated immutable image layer"&&renderer.sharedMaterial!=null&&renderer.sharedMaterial.shader.name=="RerunXR/ImagePlane"&&renderer.sharedMaterial.GetFloat("_ZWrite")==1);
   if(source==null||source.sharedMaterial.renderQueue>=2990)throw new Exception("Production camera raster did not use early opaque depth writes");
   var root=new GameObject("Camera plane depth oracle");var target=new RenderTexture(128,128,24);var pixels=new Texture2D(128,128,TextureFormat.RGBA32,false);var blue=new Texture2D(2,2,TextureFormat.RGBA32,false);blue.SetPixels(new[]{Color.blue,Color.blue,Color.blue,Color.blue});blue.Apply();
   var imageMaterial=new Material(source.sharedMaterial);imageMaterial.SetTexture("_MainTex",blue);imageMaterial.SetFloat("_Opacity",1);
   var green=new Material(Shader.Find("Universal Render Pipeline/Unlit"));green.SetColor("_BaseColor",Color.green);
   var circleMaterial=new Material(Shader.Find("RerunXR/MapBase"));circleMaterial.SetFloat("_Radius",1);circleMaterial.SetFloat("_Thickness",.002f);circleMaterial.SetFloat("_Opacity",1);circleMaterial.SetFloat("_GridVisible",0);circleMaterial.SetColor("_BaseColor",Color.magenta);circleMaterial.SetColor("_EdgeColor",Color.magenta);
   var circleMesh=new Mesh();circleMesh.vertices=new[]{new Vector3(-1,0,-1),new Vector3(1,0,-1),new Vector3(1,0,1),new Vector3(-1,0,1)};circleMesh.triangles=new[]{0,1,2,0,2,3};circleMesh.RecalculateBounds();
   GameObject Quad(string name,Vector3 position,Vector3 scale,Material material){var go=GameObject.CreatePrimitive(PrimitiveType.Quad);go.name=name;go.transform.SetParent(root.transform);go.layer=28;go.transform.position=position;go.transform.localScale=scale;go.GetComponent<MeshRenderer>().sharedMaterial=material;return go;}
   GameObject Circle(string name,Vector3 position,float size){var go=new GameObject(name,typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(root.transform);go.layer=28;go.transform.position=position;go.transform.rotation=Quaternion.Euler(90,0,0);go.transform.localScale=Vector3.one*size;go.GetComponent<MeshFilter>().sharedMesh=circleMesh;go.GetComponent<MeshRenderer>().sharedMaterial=circleMaterial;return go;}
   try{
    var camera=root.AddComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<28;camera.orthographic=true;camera.orthographicSize=1;camera.aspect=1;camera.nearClipPlane=.1f;camera.farClipPlane=5;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.targetTexture=target;target.Create();
    Quad("Recorded camera",new Vector3(0,0,1),new Vector3(1.8f,1.8f,1),imageMaterial);Circle("Circle behind camera",new Vector3(0,0,2),.9f);Quad("Near scene geometry",new Vector3(-.5f,0,.4f),new Vector3(.35f,.35f,1),green);Circle("Near circle",new Vector3(.5f,0,.4f),.18f);
    Color Sample(Vector3 point){var screen=camera.WorldToScreenPoint(point);return pixels.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));}
    void Render(){camera.Render();var old=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();RenderTexture.active=old;}
    foreach(float eye in new[]{-.03f,.03f}){camera.transform.position=new Vector3(eye,0,0);Render();var center=Sample(new Vector3(0,0,1));var front=Sample(new Vector3(-.5f,0,.4f));var circle=Sample(new Vector3(.5f,0,.4f));if(center.b<.8f||center.r>.1f||front.g<.8f||circle.r<.8f||circle.b<.8f)throw new Exception("Camera depth oracle: behind content leaked or nearer content was hidden");}
    File.WriteAllBytes(Path.Combine(output,"camera-plane-occlusion.png"),pixels.EncodeToPNG());
    imageMaterial.SetFloat("_Opacity",.5f);imageMaterial.SetFloat("_ZWrite",0);imageMaterial.renderQueue=3000;Render();var faded=Sample(new Vector3(0,0,1));if(faded.r<.2f||faded.b<.5f||Sample(new Vector3(.5f,0,.4f)).r<.8f)throw new Exception("Camera fade lost transparent compositing");
    File.WriteAllText(Path.Combine(output,"camera-plane-occlusion.json"),new JObject{{"result","passed"},{"production_material",true},{"behind_circle_occluded",true},{"near_geometry_and_circle_visible",true},{"two_eye_offsets",true},{"fade_blending",true},{"hardware_verified",false}}.ToString());
   }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(imageMaterial);UnityEngine.Object.DestroyImmediate(circleMaterial);UnityEngine.Object.DestroyImmediate(green);UnityEngine.Object.DestroyImmediate(circleMesh);target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(blue);}
  }
 }
}
#endif
