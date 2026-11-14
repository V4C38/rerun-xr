#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
namespace RerunXR.Presentation.Editor
{
    public static class NarrativeCloudVerification
    {
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Narrative cloud: "+message);}
        public static void VerifyGeometry(NarrativeBrushVolume brush)
        {
            brush.RefreshVisibility();var filter=brush.GetComponentInChildren<MeshFilter>(true);Need(filter!=null,"cloud has no bounded geometry");
            var frame=brush.transform;var normal=Vector3.Cross(frame.TransformVector(Vector3.right),frame.TransformVector(Vector3.up));float length=normal.magnitude;Need(length>0,"UI plane is degenerate");normal/=length;if(Vector3.Dot(normal,frame.TransformVector(Vector3.forward))<0)normal=-normal;
            var near=filter.transform.TransformPoint(new Vector3(.5f,.5f,0));var far=filter.transform.TransformPoint(new Vector3(.5f,.5f,1));
            Need(Vector3.Distance(near,frame.position+normal*NarrativeBrushVolume.ClearanceMetres)<.00001f,"nearest surface is not exactly five world centimetres behind its UI: actual="+near+" expected="+(frame.position+normal*NarrativeBrushVolume.ClearanceMetres)+" scale="+frame.lossyScale);
            Need(Mathf.Abs(Vector3.Dot(far-near,normal)-NarrativeBrushVolume.ThicknessMetres)<.00001f,"cloud physical depth changed with its parent scale");
            var bounds=brush.RenderedBounds;bounds.Expand(.00001f);foreach(var vertex in filter.sharedMesh.vertices)Need(bounds.Contains(filter.transform.TransformPoint(vertex)),"render bounds omit part of the cloud");
        }
        public static void VerifyScaleIndependence()
        {
            var root=new GameObject("Physical cloud clearance proof",typeof(RectTransform),typeof(Canvas));root.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            try{
                root.transform.position=Vector3.forward;var source=NarrativeBackdrop.Create(root.transform,new Rect(-230,-90,460,180));var brush=source.GetComponent<NarrativeBrushVolume>();
                foreach(var scale in new[]{new Vector3(.001f,.001f,.001f),new Vector3(.0006f,.0006f,.0006f),new Vector3(.002f,.0007f,.0012f),new Vector3(.000985f,.000985f,.000985f)}){
                    root.transform.localScale=scale;root.transform.rotation=Quaternion.Euler(12,31,4);source.transform.localRotation=Quaternion.Euler(7,23,11);VerifyGeometry(brush);
                }
            }finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void Run()
        {
            try{EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);VerifyScaleIndependence();var theme=ScriptableObject.CreateInstance<RerunTheme>();try{RenderingRegressionVerification.VerifyNarrativeForeground(theme);}finally{UnityEngine.Object.DestroyImmediate(theme);}Debug.Log("RERUN_XR_NARRATIVE_CLOUD_PASS physical clearance and thickness, conservative render bounds, repeated renders, independent foreground");EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
