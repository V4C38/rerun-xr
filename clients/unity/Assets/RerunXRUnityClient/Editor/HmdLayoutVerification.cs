using System;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    public static class HmdLayoutVerification
    {
        static void VerifyInitialArc()
        {
            var root=new GameObject("Arc verification");var headObject=new GameObject("Arc head",typeof(Camera));headObject.tag="MainCamera";
            var objects=new System.Collections.Generic.List<GameObject>();var windows=new System.Collections.Generic.List<PanelGrabAnchor>();
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var camera=headObject.GetComponent<Camera>();camera.enabled=false;camera.transform.position=new Vector3(0,1.65f,0);
            try
            {
                var workspace=root.AddComponent<MotionSystem>();workspace.enabled=false;workspace.theme=theme;workspace.requested=workspace.ContentReady=true;workspace.SetReducedMotion(true);workspace.Place(new Vector3(0,1,.9f),0);workspace.EvaluateAt(1);
                for(int i=0;i<5;i++)
                {
                    var panel=new GameObject("Arc panel "+i,typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));objects.Add(panel);
                    panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;panel.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Image,"Panel "+i,new Vector2(720,540));
                    var driver=PanelMotion.Apply(panel.transform,workspace,Vector3.one,Quaternion.identity,.001f,true,i);driver.enabled=false;driver.SetReducedMotion(true);
                    var anchor=panel.GetComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetMethod("OnEnable",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(anchor,null);typeof(PanelGrabAnchor).GetField("head",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(anchor,camera);anchor.ResetFacing();anchor.SetPersistenceIdentity("arc-verification","panel-"+i);windows.Add(anchor);
                }
                var rectangles=new System.Collections.Generic.List<Rect>();
                foreach(var anchor in windows)
                {
                    typeof(PanelGrabAnchor).GetMethod("BeforeRender",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(anchor,null);
                    var driver=anchor.GetComponent<MotionSystem>();driver.EvaluateAt(3);
                    if(Vector3.Dot(anchor.transform.forward,(anchor.transform.position-camera.transform.position).normalized)<.999f)throw new InvalidOperationException("Initial panel does not face viewer");
                    var corners=new Vector3[4];anchor.GetComponent<RectTransform>().GetWorldCorners(corners);var projected=corners.Select(camera.WorldToViewportPoint).ToArray();
                    var rect=Rect.MinMaxRect(projected.Min(p=>p.x),projected.Min(p=>p.y),projected.Max(p=>p.x),projected.Max(p=>p.y));
                    foreach(var other in rectangles)if(rect.Overlaps(other))throw new InvalidOperationException("Initial arc panels overlap: "+rect+" vs "+other+" at "+anchor.transform.position+" scale "+anchor.transform.localScale);rectangles.Add(rect);
                }
                Debug.Log("RERUN_XR_INITIAL_ARC_PASS five disjoint viewer-facing panels");
            }
            finally{foreach(var obj in objects)UnityEngine.Object.DestroyImmediate(obj);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(headObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
        public static void Run()
        {
            HandOcclusionVerification.Check();
            VerifyInitialArc();
            var bounds=TimelinePanel.ControlBounds.Where(p=>p.Value.width>0&&p.Value.height>0).ToArray();
            foreach(var item in bounds)
            {
                if(!TimelinePanel.PanelRect.Contains(item.Value.min)||!TimelinePanel.PanelRect.Contains(item.Value.max-Vector2.one*.001f))throw new InvalidOperationException("Timeline target outside panel: "+item.Key);
                foreach(var other in bounds)if(item.Key!=other.Key&&item.Value.Overlaps(other.Value))throw new InvalidOperationException("Overlapping targets: "+item.Key+" / "+other.Key);
            }
            if(TimelinePanel.PanelSize.y!=210)throw new InvalidOperationException("Timeline height regression");
            Debug.Log("RERUN_XR_HMD_LAYOUT_PASS "+bounds.Length+" disjoint controls");
            PanelWindowVerification.Run();
        }
    }
}
