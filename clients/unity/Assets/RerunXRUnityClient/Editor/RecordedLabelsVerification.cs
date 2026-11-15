using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class RecordedLabelsVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static void Verify(){
            const long first=1778055579617328896,last=1778055609548052736;
            var target=new RerunXR.Presentation.RecordedLabelTarget("/world/go2/body_axes","Unitree Go2","宇树 Go2",true,first,last);
            Need(!target.Contains(first-1)&&target.Contains(first)&&target.Contains(last)&&!target.Contains(last+1),"Recorded labels lost exact source lifetime boundaries");
            var affine=new JArray(1,0,0,0,1,0,0,0,1,2,-3,4);
            Need(RerunXR.Presentation.RecordedLabelTarget.TryOrigin(affine,out var point)&&point==new Vector3(2,-3,4),"Recorded label origin uses the wrong affine storage order");
            var world=Matrix4x4.TRS(new Vector3(10,0,0),Quaternion.Euler(0,90,0),Vector3.one*2).MultiplyPoint3x4(point);
            Need(Vector3.Distance(world,new Vector3(18,-6,-4))<.00001f,"Recorded label workspace rotation/scale lost source origin");
            Need(!RerunXR.Presentation.RecordedLabelTarget.TryOrigin(new JArray(1,2,3),out _),"Truncated label transform accepted");
            Need(RerunXR.Presentation.RecordedLabelTarget.TryAnchor(true,affine,Matrix4x4.TRS(new Vector3(10,0,0),Quaternion.Euler(0,90,0),Vector3.one*2),()=>throw new InvalidOperationException("Origin anchor requested generic bounds"),out var pose)&&Vector3.Distance(pose,world)<.00001f,"Origin anchor depends on rendered bounds");
            Need(!RerunXR.Presentation.RecordedLabelTarget.TryAnchor(false,null,Matrix4x4.identity,()=>null,out _),"Geometry label accepted missing source bounds");
            var geometryBounds=new Bounds(new Vector3(3,4,5),Vector3.one);
            Need(RerunXR.Presentation.RecordedLabelTarget.TryAnchor(false,null,Matrix4x4.identity,()=>geometryBounds,out var geometric)&&geometric==geometryBounds.center,"Geometry label did not use source bounds");
            affine[9]=double.NaN;Need(!RerunXR.Presentation.RecordedLabelTarget.TryOrigin(affine,out _),"Nonfinite label position accepted");
            affine[9]="2";Need(!RerunXR.Presentation.RecordedLabelTarget.TryOrigin(affine,out _),"String label position accepted");
            VerifyPinHit();
            Debug.Log("RECORDED_LABELS_VERIFIED source_lifetime affine workspace_scale invalid_anchors");
        }
        static void VerifyPinHit(){
            var cameraNode=new GameObject("Label pin camera",typeof(Camera));
            var node=new GameObject("Label pin regression");
            var theme=ScriptableObject.CreateInstance<RerunXR.Presentation.RerunTheme>();
            try{
                var annotation=node.AddComponent<RerunXR.Presentation.FeatureAnnotation>();bool pinned=false;
                annotation.Initialize(cameraNode.GetComponent<Camera>(),theme,"Estimated camera pose",null,()=>Vector3.forward,.009f,()=>Vector3.right*.1f);
                annotation.ConfigurePin(()=>pinned,()=>pinned=!pinned);annotation.Show();annotation.Advance(2);Canvas.ForceUpdateCanvases();
                var rect=node.transform.Find("Annotation label/Pin subject").GetComponent<RectTransform>();
                var center=rect.TransformPoint(rect.rect.center);var ray=new Ray(center-rect.forward*.2f,rect.forward);
                Need(RerunXR.Presentation.FeatureAnnotation.TryPinHit(ray,out var hit,out var distance)&&hit==annotation&&Mathf.Abs(distance-.2f)<.001f,"Label pin does not share its visible button bounds");
                annotation.ActivatePin();Need(pinned,"Label pin did not request a pin state change");
                node.SetActive(false);Need(!RerunXR.Presentation.FeatureAnnotation.TryPinHit(ray,out _,out _),"Hidden label intercepts workspace gestures");
            }finally{UnityEngine.Object.DestroyImmediate(node);UnityEngine.Object.DestroyImmediate(cameraNode);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
