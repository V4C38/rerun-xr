#if UNITY_EDITOR
using System;
using System.Reflection;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Exercises the actual visibility owner with a deterministic monotonic clock.</summary>
    public static class ButtonActivationVerification
    {
        public static void Run(){Verify();}
        static void WindowBounds()
        {
            var root=new GameObject("Window action admission proof",typeof(RectTransform),typeof(Canvas));
            var cameraObject=new GameObject("Window action camera",typeof(Camera));var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try{
                root.transform.position=new Vector3(100,0,1);root.transform.localScale=Vector3.one*.001f;
                cameraObject.transform.position=new Vector3(100,0,0);
                var chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,"Admission",new Vector2(640,480));
                var window=root.GetComponent<PanelWindowController>();window.BindStandalone(root.transform,cameraObject.GetComponent<Camera>(),"button-admission",()=>{});
                var motion=root.GetComponent<MotionSystem>();motion.enabled=false;motion.reducedMotion=true;for(int frame=0;frame<=60;frame++)motion.EvaluateAt(frame*.02);
                EditModeLifecycle.Invoke(window,"Refresh");Canvas.ForceUpdateCanvases();
                var blocked=typeof(ButtonActivationGuard).GetMethod("BlocksAt",BindingFlags.Static|BindingFlags.NonPublic);
                bool Blocks(Ray ray,double now){Canvas.ForceUpdateCanvases();return (bool)blocked.Invoke(null,new object[]{ray,.2f,now});}
                void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException("Window button admission: "+reason);}
                Ray At(Vector2 local){var p=window.ControlFrame.TransformPoint(local);return new Ray(p-window.ControlFrame.forward*.2f,window.ControlFrame.forward);}
                foreach(var guard in window.ControlFrame.GetComponentsInChildren<ButtonActivationGuard>(true))EditModeLifecycle.Invoke(guard,"OnEnable");
                var hit=window.CloseRect;var ray=At(new Vector2(hit.xMin+.01f,hit.center.y));
                Need(window.Hit(ray,out var action,out _)&&action==PanelWindowController.Handle.Close,"padding is not canonical Close hit: action="+action+" bounds="+window.CloseRect+" ray="+ray+" frame="+window.ControlFrame.position+" scale="+window.ControlFrame.lossyScale);
                ButtonActivationGuard.RearmAll();Need(Blocks(ray,40)&&Blocks(ray,40.499)&&!Blocks(ray,40.5),"paint inset bypassed delay");
                chrome.Resize(new Vector2(1000,600));EditModeLifecycle.Invoke(window,"Refresh");hit=window.CloseRect;ray=At(new Vector2(hit.xMin+.01f,hit.center.y));
                Need(window.Hit(ray,out action,out _)&&action==PanelWindowController.Handle.Close,"resized padding is not Close hit");
                ButtonActivationGuard.RearmAll();Need(Blocks(ray,50)&&!Blocks(ray,50.5),"resized bounds lost canonical guard");
                window.ToggleMinimized();EditModeLifecycle.Invoke(window,"Refresh");ray=At(window.RestoreRect.center);
                Need(window.Hit(ray,out action,out _)&&action==PanelWindowController.Handle.Restore,"minimized strip is not Restore hit");
                // Normal runtime OnEnable registers the newly revealed strip; invoke it explicitly in this edit-mode gate.
                EditModeLifecycle.Invoke(window.ControlFrame.Find("Minimized panel").GetComponent<ButtonActivationGuard>(),"OnEnable");
                Need(Blocks(ray,60)&&Blocks(ray,60.499)&&!Blocks(ray,60.5),"Restore strip lacks appearance delay");
                window.ControlFrame.GetComponent<CanvasGroup>().alpha=0;Need(Blocks(ray,70),"invisible canonical action accepted a press");
                window.ControlFrame.GetComponent<CanvasGroup>().alpha=1;Need(Blocks(ray,71)&&!Blocks(ray,71.5),"invisible action reappeared without delay");
                Need(!Blocks(new Ray(new Vector3(1000,1000,-1),Vector3.forward),72),"non-hit canonical predicate blocked empty space");
                Debug.Log("RERUN_XR_WINDOW_BUTTON_ACTIVATION_PASS padding=guarded resized=live restore=.5");
            }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
        public static void Verify()
        {
            var root=new GameObject("Button admission proof",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            try{
                var node=new GameObject("Button",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image));node.transform.SetParent(root.transform,false);
                var image=node.GetComponent<Image>();image.rectTransform.sizeDelta=new Vector2(100,60);ButtonActivationGuard.Bind(image);
                var guard=node.GetComponent<ButtonActivationGuard>();
                // Edit-mode verifier does not receive the normal component enable lifecycle.
                EditModeLifecycle.Invoke(guard,"OnEnable");
                var ready=typeof(ButtonActivationGuard).GetMethod("Ready",BindingFlags.Instance|BindingFlags.NonPublic);
                bool At(double t){Canvas.ForceUpdateCanvases();return (bool)ready.Invoke(guard,new object[]{t});}
                void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException("Button admission: "+reason);}
                Need(!At(10),"new button accepted immediately");Need(!At(10.499),"button accepted before half second");Need(At(10.5),"button not admitted at exact half second");
                root.GetComponent<Canvas>().enabled=false;Need(!At(11),"hidden canvas admitted button");root.GetComponent<Canvas>().enabled=true;Need(!At(12)&&!At(12.499)&&At(12.5),"canvas reopen reused old clock");
                node.SetActive(false);Need(!At(13),"inactive button admitted");node.SetActive(true);Need(!At(14)&&At(14.5),"object reopen reused old clock");
                image.color=new Color(1,1,1,0);Need(!At(15),"transparent button admitted");image.color=Color.white;Need(!At(16)&&At(16.5),"transparent reopen reused old clock");
                root.GetComponent<CanvasGroup>().alpha=0;Need(!At(17),"transparent parent admitted button");root.GetComponent<CanvasGroup>().alpha=1;Need(!At(18)&&At(18.5),"parent reopen reused old clock");
                node.transform.localScale=new Vector3(0,0,1);Need(!At(19),"collapsed button admitted");node.transform.localScale=Vector3.one;Need(!At(20)&&At(20.5),"scale reopen reused old clock");
                ButtonActivationGuard.RearmAll();Need(!At(30)&&!At(30.499)&&At(30.5),"application resume reused old clock");
                WindowBounds();
                Debug.Log("RERUN_XR_BUTTON_ACTIVATION_PASS new=.5 canvas=reset object=reset alpha=reset parent=reset collapsed=reset resume=reset");
            }finally{UnityEngine.Object.DestroyImmediate(root);}
        }
    }
}
#endif
