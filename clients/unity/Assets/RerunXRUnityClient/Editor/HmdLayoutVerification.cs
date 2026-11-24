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
                var workspace=root.AddComponent<MotionSystem>();workspace.enabled=false;workspace.theme=theme;workspace.requested=workspace.ContentReady=true;workspace.TimelineRequired=false;workspace.SetReducedMotion(true);workspace.Place(new Vector3(0,1,.9f),0);workspace.EvaluateAt(1);
                var seats=new[]{PanelSeat.Entities,PanelSeat.PrimaryImage,PanelSeat.Overview,PanelSeat.Auxiliary,PanelSeat.Auxiliary};
                for(int i=0;i<5;i++)
                {
                    var panel=new GameObject("Arc panel "+i,typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));objects.Add(panel);
                    panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;panel.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Image,"Panel "+i,new Vector2(720,540));
                    PanelMotion.SetPersistenceKey(panel.transform,"panel-"+i,seats[i]);
                    var driver=PanelMotion.Apply(panel.transform,workspace,Vector3.one,Quaternion.identity,.001f,true,i);driver.enabled=false;driver.SetReducedMotion(true);
                    var anchor=panel.GetComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetMethod("OnEnable",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(anchor,null);typeof(PanelGrabAnchor).GetField("head",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(anchor,camera);anchor.ResetFacing();anchor.SetPersistenceIdentity("arc-verification","panel-"+i);windows.Add(anchor);
                }
                var rectangles=new System.Collections.Generic.List<Rect>();
                foreach(var anchor in windows)
                {
                    typeof(PanelGrabAnchor).GetMethod("BeforeRender",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(anchor,null);
                    var driver=anchor.GetComponent<MotionSystem>();driver.EvaluateAt(3);
                    if(Vector3.Dot(anchor.transform.forward,Vector3.ProjectOnPlane(anchor.transform.position-camera.transform.position,Vector3.up).normalized)<.7f)throw new InvalidOperationException("Initial panel does not face viewer");
                    var corners=new Vector3[4];anchor.GetComponent<RectTransform>().GetWorldCorners(corners);var projected=corners.Select(camera.WorldToViewportPoint).ToArray();
                    var rect=Rect.MinMaxRect(projected.Min(p=>p.x),projected.Min(p=>p.y),projected.Max(p=>p.x),projected.Max(p=>p.y));
                    foreach(var other in rectangles)if(rect.Overlaps(other))throw new InvalidOperationException("Initial arc panels overlap: "+rect+" vs "+other+" at "+anchor.transform.position+" scale "+anchor.transform.localScale);rectangles.Add(rect);
                }
                var before=windows.Select(a=>a.GetComponent<MotionSystem>().targetPosition).ToArray();var sizes=windows.Select(a=>a.GetComponent<MotionSystem>().targetScale).ToArray();
                workspace.targetYaw+=90;workspace.EvaluateAt(4);
                for(int i=0;i<windows.Count;i++){typeof(PanelGrabAnchor).GetMethod("BeforeRender",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(windows[i],null);if(Vector3.Distance(before[i],windows[i].GetComponent<MotionSystem>().targetPosition)>.001f)throw new InvalidOperationException("Plate yaw moved panels");}
                workspace.LayoutYaw+=45;
                for(int i=0;i<windows.Count;i++){typeof(PanelGrabAnchor).GetMethod("BeforeRender",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(windows[i],null);if(Vector3.Distance(before[i],windows[i].GetComponent<MotionSystem>().targetPosition)>.001f)throw new InvalidOperationException("Handle yaw moved columns");}
                workspace.PanelAnchorReferenceScale=1;workspace.targetScale=3;
                if(Mathf.Abs(workspace.CircleScaleRatio-1)>.0001f)throw new InvalidOperationException("Content scale changed circle scale");
                for(int i=0;i<windows.Count;i++){typeof(PanelGrabAnchor).GetMethod("BeforeRender",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(windows[i],null);if(Mathf.Abs(sizes[i]-windows[i].GetComponent<MotionSystem>().targetScale)>.000001f)throw new InvalidOperationException("Recording scale changed panel size");}
                Debug.Log("RERUN_XR_LAYOUT_TRANSFORMS_PASS independent plate/rim yaw and fixed panel size");
                Debug.Log("RERUN_XR_INITIAL_ARC_PASS five disjoint viewer-facing panels in three production columns");
            }
            finally{foreach(var obj in objects)UnityEngine.Object.DestroyImmediate(obj);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(headObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
        static void VerifyBrowserStartup()
        {
            var root=new GameObject("Browser startup proof");var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try{var browser=root.AddComponent<ReplayWorkspacePanels>();browser.Initialize(theme);browser.Release();
                var catalog=Newtonsoft.Json.Linq.JObject.Parse("{\"store_id\":\"browser-proof\",\"entities\":[{\"entity_idx\":1,\"path\":\"/arbitrary\"},{\"entity_idx\":2,\"path\":\"/world/text\"}]}");
                browser.Apply(null,catalog,new[]{new RerunXR.Client.SceneEntity{entity_idx=1,kind="mesh"},new RerunXR.Client.SceneEntity{entity_idx=2,kind="text_document"}});
                if(browser.VisibleRowCount!=2)throw new InvalidOperationException("Recorded entity browser omitted a representation kind");
                for(int i=0;i<browser.VisibleRowCount;i++)if(browser.SourceRowRect(i)!=browser.SourceVisibilityRect(i))throw new InvalidOperationException("Entity visibility target does not fill its row");
                browser.SetSourceVisible(1,false);browser.Release();
                if(browser.VisibleRowCount!=2||browser.SourceVisible(1)||!browser.SourceVisible(2))throw new InvalidOperationException("Release changed recorded rows or source visibility");
                typeof(PanelWindowController).GetField("standalone",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(browser.Chrome.GetComponent<PanelWindowController>(),true);
                var canvas=browser.Chrome.GetComponent<Canvas>();canvas.enabled=true;browser.Chrome.GetComponent<CanvasGroup>().alpha=1;
                var frame=browser.Chrome.transform;
                Ray At(Vector2 point)=>new Ray(frame.TransformPoint(new Vector3(point.x,point.y,-1)),frame.forward);
                var rowRay=At(browser.SourceRowRect(0).center);
                var fills=(System.Collections.Generic.List<RoundedPanelGraphic>)typeof(ReplayWorkspacePanels)
                    .GetField("rowFills",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                    .GetValue(browser);
                var secondRowRay=At(browser.SourceRowRect(1).center);
                browser.UpdateHover(new[]{
                    new ControlHover.Pointer(rowRay,false,float.PositiveInfinity),
                    new ControlHover.Pointer(secondRowRay,false,float.PositiveInfinity)
                });
                if(fills[0].color!=theme.hover||fills[1].color!=theme.hover)
                    throw new InvalidOperationException("Two pointers did not hover different recorded entity rows.");
                browser.UpdateHover(new[]{new ControlHover.Pointer(secondRowRay,false,float.PositiveInfinity)});
                if(fills[0].color==theme.hover||fills[1].color!=theme.hover)
                    throw new InvalidOperationException("A departed entity hover left stale row feedback.");
                browser.UpdateHover(Array.Empty<ControlHover.Pointer>());
                if(fills[1].color==theme.hover)
                    throw new InvalidOperationException("Recorded entity hover persisted after all pointers departed.");
                browser.Pointer(rowRay,true,true);browser.Pointer(At(new Vector2(10000,10000)),false,false);
                if(browser.SourceVisible(1)||browser.Captured)throw new InvalidOperationException("Release outside entity row toggled visibility or retained capture");
                browser.Pointer(rowRay,true,true);browser.Pointer(rowRay,false,false);
                if(!browser.SourceVisible(1)||browser.Captured)throw new InvalidOperationException("Full-row click failed to toggle visibility and release capture");
                browser.Pointer(rowRay,true,true);browser.Release();browser.Pointer(rowRay,false,false);
                if(!browser.SourceVisible(1))throw new InvalidOperationException("Canceled entity press toggled visibility");
                Debug.Log("RERUN_XR_BROWSER_STARTUP_PASS all representation kinds, full-row visibility, release preserves rows and visibility");}
            finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
        public static void Run()
        {
            MultiPointerVerification.Check();DockPolicyVerification.Check();UiHandDragVerification.Check();SpatialColumnVerification.Check();InteractionRecoveryVerification.Check();InteractionRecoveryVerification.CheckPanels();
            HandOcclusionVerification.Check();
            VerifyBrowserStartup();
            VerifyInitialArc();
            var bounds=TimelinePanel.ControlBounds.Where(p=>p.Value.width>0&&p.Value.height>0).ToArray();
            foreach(var item in bounds)
            {
                if(!TimelinePanel.PanelRect.Contains(item.Value.min)||!TimelinePanel.PanelRect.Contains(item.Value.max-Vector2.one*.001f))throw new InvalidOperationException("Timeline target outside panel: "+item.Key);
                foreach(var other in bounds)if(item.Key!=other.Key&&item.Value.Overlaps(other.Value))throw new InvalidOperationException("Overlapping targets: "+item.Key+" / "+other.Key);
            }
            if(TimelinePanel.PanelSize!=new Vector2(960,290)||TimelinePanel.PanelRect.size!=TimelinePanel.PanelSize)throw new InvalidOperationException("Timeline size regression");
            Debug.Log("RERUN_XR_HMD_LAYOUT_PASS "+bounds.Length+" disjoint controls");
            PanelWindowVerification.Run();
        }
    }
}
