#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Exercises production motion with an explicit clock, including the timeline's child canvas.</summary>
    public static class PanelRevealVerification
    {
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Panel reveal: "+message);}
        static Dictionary<uint,Vector3> VerifyCanonicalSeats(RerunTheme theme,bool reverse){
            var root=new GameObject("Canonical seats proof");var nodes=new Dictionary<uint,GameObject>();
            try{
                var workspace=root.AddComponent<MotionSystem>();workspace.enabled=false;workspace.theme=theme;workspace.SetReducedMotion(true);workspace.requested=workspace.ContentReady=true;for(int i=0;i<100;i++)workspace.EvaluateAt(i*.1);
                var definitions=new[]{new{Id=3u,Class="Depth",Role="depth"},new{Id=4u,Class="TimeSeries",Role="plot"},new{Id=5u,Class="Spatial2D",Role="image"},new{Id=6u,Class="TextDocument",Role="text"},new{Id=7u,Class="EntityTree",Role="entities"}};
                PanelMotion.SetPreferenceViews(new JObject{["views"]=new JArray(definitions.Select(d=>new JObject{["view_id"]=d.Id,["class"]=d.Class,["name"]=d.Role}))},3);
                foreach(var d in reverse?definitions.Reverse():definitions){
                    var node=new GameObject(d.Role,typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));node.transform.SetParent(root.transform,false);node.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Image,d.Role,new Vector2(640,480));nodes.Add(d.Id,node);
                    PanelMotion.SetViewPersistenceKey(node.transform,d.Id,d.Role);if(d.Id==6)PanelMotion.SetPersistenceKey(node.transform,"overview",PanelSeat.Overview);
                    var driver=PanelMotion.Apply(node.transform,workspace,Vector3.zero,Quaternion.identity,.001f,true);driver.enabled=false;
                }
                foreach(var node in nodes.Values)EditModeLifecycle.Invoke(node.GetComponent<PanelGrabAnchor>(),"BeforeRender");
                var facing=Quaternion.Inverse(nodes[3].GetComponent<MotionSystem>().targetRotation);var positions=nodes.ToDictionary(pair=>pair.Key,pair=>facing*(pair.Value.GetComponent<MotionSystem>().targetPosition-workspace.PanelOrigin));
                Need(Mathf.Abs(positions[3].x)<.001f&&Mathf.Abs(positions[6].x)<.001f&&positions[6].y>positions[3].y,"README and primary image must be the two centered windows");
                Need(positions[7].x<-.1f&&positions[4].x>.1f&&positions[5].x>.1f,"entity browser must be left and all auxiliary data, including other images, right");
                return positions;
            }finally{PanelMotion.SetPreferenceViews(null);UnityEngine.Object.DestroyImmediate(root);}
        }
        static void VerifyImageRole()
        {
            var root=new GameObject("Independent camera seat proof");
            try{
                var blueprint=new JObject{["views"]=new JArray(
                    new JObject{["view_id"]=2,["class"]="Spatial3D"},new JObject{["view_id"]=1,["class"]="Spatial2D"},new JObject{["view_id"]=3,["class"]="Depth"}),
                    ["containers"]=new JArray(new JObject{["kind"]="Tabs",["container_id"]=4,["children"]=new JArray(new JObject{["view_id"]=1},new JObject{["view_id"]=2},new JObject{["view_id"]=3})})};
                foreach(uint primary in new uint[]{2,3}){
                    PanelMotion.SetPreferenceViews(blueprint,primary);
                    foreach(uint id in new uint[]{1,2,3}){
                        var node=new GameObject("Role "+id);node.transform.SetParent(root.transform,false);PanelMotion.SetViewPersistenceKey(node.transform,id,id==2?"spatial":"image");
                        Need(node.GetComponent<PanelGrabAnchor>().Seat==(id==2?PanelSeat.Auxiliary:PanelSeat.PrimaryImage),"3D primary metadata or mixed tabs changed camera seat ownership");
                    }
                }
                PanelMotion.SetPreferenceViews(new JObject{["views"]=new JArray(new JObject{["view_id"]=2,["class"]="Spatial3D"})},2);
                var spatial=new GameObject("Only spatial source");spatial.transform.SetParent(root.transform,false);PanelMotion.SetViewPersistenceKey(spatial.transform,2,"spatial");
                Need(spatial.GetComponent<PanelGrabAnchor>().Seat==PanelSeat.Auxiliary,"recording without images invented a primary camera");
            }finally{PanelMotion.SetPreferenceViews(null);UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void Verify(RerunTheme theme){
            VerifyImageRole();
            var reservedProof=new GameObject("Reserved UI reveal proof",typeof(RectTransform),typeof(Canvas));
            try{
                var driver=reservedProof.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.ConfigureChoreography(MotionRole.Panel);driver.SetFullPose(new Vector3(.2f,1,1),Quaternion.identity,.001f);driver.requested=true;
                driver.SetUiSurfaceRevealReady(false);driver.EvaluateAt(0);
                for(int i=1;i<=100;i++)driver.EvaluateAt(i*.01);
                Need(driver.requested&&driver.UiSurfaceRevealHeld&&driver.RevealPhase==0&&driver.Opacity==0&&!driver.Interactive,"reserved incoming panel painted or admitted input before clearance");
                Need(Vector3.Distance(driver.targetPosition,new Vector3(.2f,1,1))<.000001f,"reservation replaced the intended panel seat");
                driver.SetUiSurfaceRevealReady(true);for(int i=101;i<=200;i++)driver.EvaluateAt(i*.01);
                Need(driver.Visibility==WorkspaceVisibility.Shown&&driver.Interactive,"cleared incoming panel did not finish its ordinary reveal");
                driver.SetUiSurfaceRevealReady(false);driver.EvaluateAt(2.01);
                Need(!driver.UiSurfaceRevealHeld&&driver.Visibility==WorkspaceVisibility.Shown&&driver.Interactive,"new reservation made an already visible panel blink");
                driver.requested=false;for(int i=202;i<=300;i++)driver.EvaluateAt(i*.01);
                Need(driver.Visibility==WorkspaceVisibility.Hidden,"reservation stalled ordinary panel closing");
                driver.requested=true;driver.SetUiSurfaceRevealReady(false);driver.EvaluateAt(3.01);
                Need(driver.UiSurfaceRevealHeld&&driver.RevealPhase==0&&!driver.Interactive,"reopened panel bypassed its new clearance reservation");
            }finally{UnityEngine.Object.DestroyImmediate(reservedProof);}
            foreach(bool childCanvas in new[]{false,true}){
                var root=childCanvas?new GameObject("Timeline reveal proof"):new GameObject("Panel reveal proof",typeof(RectTransform));
                try{
                    var surface=childCanvas?new GameObject("Timeline canvas",typeof(RectTransform),typeof(Canvas)):root;
                    if(childCanvas)surface.transform.SetParent(root.transform,false);
                    var rect=surface.GetComponent<RectTransform>();rect.sizeDelta=new Vector2(200,100);
                    var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;motion.ConfigureChoreography(childCanvas?MotionRole.Timeline:MotionRole.Panel);motion.requested=true;
                    var center=new Vector3(0,1,1);const float scale=.001f;motion.SetFullPose(center,Quaternion.identity,scale);motion.SetInitialScale(scale);motion.Place(center,0);motion.EvaluateAt(0);
                    var top=center+Vector3.up*.05f;
                    for(int i=1;i<=50;i++){
                        motion.EvaluateAt(i*.02*RerunTheme.PanelRevealSeconds);Need(Vector3.Distance(rect.TransformPoint(new Vector3(0,50,0)),top)<.00001f,"top edge moved");
                        var dimensions=PanelReveal.ScaleAt(i*.02f);Need(Mathf.Abs(rect.lossyScale.x-scale*Mathf.Max(.00001f,dimensions.x))<.000001f,"horizontal phase differs");Need(Mathf.Abs(rect.lossyScale.y-scale*dimensions.y)<.000001f,"vertical phase differs");
                        if(i==25)Need(Mathf.Abs(motion.Opacity-.5f)<.0001f,"midpoint differs from the global curve");
                    }
                    Need(motion.Visibility==WorkspaceVisibility.Shown&&motion.Interactive,"not shown after half a second");
                    motion.requested=false;for(int i=51;i<=100;i++){motion.EvaluateAt(i*.02*RerunTheme.PanelRevealSeconds);var dimensions=PanelReveal.ScaleAt(1-(i-50)*.02f);Need(Mathf.Abs(rect.lossyScale.x-scale*Mathf.Max(.00001f,dimensions.x))<.000001f,"exit horizontal sequence differs");Need(Mathf.Abs(rect.lossyScale.y-scale*dimensions.y)<.000001f,"exit vertical sequence differs");}
                    Need(motion.Visibility==WorkspaceVisibility.Hidden&&!motion.Interactive,"exit exceeded half a second");
                }finally{UnityEngine.Object.DestroyImmediate(root);}
            }
            var closingProof=new GameObject("Latched closing pose",typeof(RectTransform),typeof(Canvas));
            try{
                var rect=closingProof.GetComponent<RectTransform>();rect.sizeDelta=new Vector2(200,100);
                var driver=closingProof.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.ConfigureChoreography(MotionRole.Panel);driver.requested=true;
                var pose=new Vector3(.4f,1.2f,1.1f);var facing=Quaternion.Euler(0,20,0);
                driver.SnapPose(pose,facing,.001f);for(int i=0;i<=100;i++)driver.EvaluateAt(i*.01);
                var top=rect.TransformPoint(new Vector3(0,50,0));driver.requested=false;
                driver.SetFullPose(new Vector3(5,4,3),Quaternion.Euler(0,80,0),.002f);
                for(int i=101;i<=120;i++){
                    driver.EvaluateAt(i*.01);
                    Need(Vector3.Distance(driver.PresentedPosition,pose)<.000001f,"closing panel followed a layout retarget");
                    Need(Quaternion.Angle(driver.PresentedRotation,facing)<.001f,"closing panel turned toward a new layout");
                    Need(Vector3.Distance(rect.TransformPoint(new Vector3(0,50,0)),top)<.00001f,"closing panel top edge jumped");
                }
                float phase=driver.RevealPhase;driver.SetFullPose(pose,facing,.001f);driver.requested=true;driver.EvaluateAt(1.21);
                Need(driver.RevealPhase>phase&&Vector3.Distance(driver.PresentedPosition,pose)<.000001f,"closing reversal lost its current pose/phase");
            }finally{UnityEngine.Object.DestroyImmediate(closingProof);}
            var openingProof=new GameObject("Opening column pose",typeof(RectTransform));
            try{var driver=openingProof.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.ConfigureChoreography(MotionRole.Panel);driver.SetInitialScale(.001f);driver.Place(Vector3.zero,0);driver.EvaluateAt(0);driver.requested=true;driver.EvaluateAt(.01);var final=new Vector3(1,2,3);driver.SnapPose(final,Quaternion.Euler(0,25,0),.001f,true);driver.EvaluateAt(.2);Need(Vector3.Distance(driver.PresentedPosition,final)<.00001f,"opening panel drifted toward its column");Need(driver.RevealPhase>.1f,"snapping column pose stalled the appear animation");}finally{UnityEngine.Object.DestroyImmediate(openingProof);}
            var workspaceProof=new GameObject("Menu suspension proof");
            try{
                var driver=workspaceProof.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.ConfigureChoreography(MotionRole.Workspace);driver.requested=true;
                var position=new Vector3(1,2,3);driver.SnapPose(position,Quaternion.identity,2);driver.EvaluateAt(0);driver.MenuSuspended=true;
                for(int frame=1;frame<=45;frame++)driver.EvaluateAt(frame*.01);
                Need(workspaceProof.transform.localScale.x<.001f&&!driver.Interactive,"menu failed to collapse workspace at twice reveal speed");
                Need(driver.targetPosition==position&&driver.targetScale==2,"menu modified saved workspace pose");
                driver.MenuSuspended=false;for(int frame=46;frame<=90;frame++)driver.EvaluateAt(frame*.01);
                Need(Mathf.Abs(workspaceProof.transform.localScale.x-2)<.001f,"menu close failed to restore uniform scale");
                driver.SetReducedMotion(true);for(int frame=91;frame<=300;frame++)driver.EvaluateAt(frame*.01);
                var timeline=new GameObject("Late tutorial timeline").AddComponent<MotionSystem>();timeline.transform.SetParent(workspaceProof.transform,false);timeline.enabled=false;timeline.theme=theme;timeline.ConfigureChoreography(MotionRole.Timeline);driver.TimelineDriver=timeline;
                driver.TimelineRequired=false;Need(driver.SurfaceRevealReady,"camera panels were not admitted without a timeline");
                driver.TimelineRequired=true;timeline.requested=true;Need(driver.SurfaceRevealReady,"enabling the Play-step timeline collapsed already admitted camera panels");
                driver.MenuSuspended=true;Need(!driver.SurfaceRevealReady&&!driver.Interactive,"suspended recording remained interactive");
            }finally{UnityEngine.Object.DestroyImmediate(workspaceProof);}
            var dataHideProof=new GameObject("Data collapse anchor proof");
            try{
                var driver=dataHideProof.AddComponent<MotionSystem>();driver.enabled=false;driver.theme=theme;driver.requested=true;
                var spatial=driver.EnsureSpatialPresentation();var center=new Vector3(.2f,1,.8f);var pivot=new Vector3(.3f,-.1f,.2f);
                spatial.Initialize(center,15,.3f,pivot,2);driver.SnapPose(center,Quaternion.Euler(0,15,0),2);
                for(int i=0;i<=200;i++)driver.EvaluateAt(i*.01);
                spatial.SetPlatformPose(center+new Vector3(.8f,0,.4f),70);spatial.SetContentPose(new Vector3(.4f,0,-.3f),45);spatial.SetContentScale(3);
                driver.manipulating=true;driver.EvaluateAt(2.01);driver.manipulating=false;
                var anchor=dataHideProof.transform.TransformPoint(pivot);var rotation=dataHideProof.transform.rotation;float shownScale=dataHideProof.transform.localScale.x;
                var requestedOffset=spatial.ContentOffset;var requestedCenter=spatial.PlatformCenter;driver.requested=false;
                for(int i=202;i<=250;i++){
                    driver.EvaluateAt(i*.01);
                    if(i==202)Need(spatial.PresentedClip.Enabled,"visible closing data lost its cylinder clip");
                    Need(Vector3.Distance(dataHideProof.transform.TransformPoint(pivot),anchor)<.00001f,"data collapse moved its presented anchor while settling");
                    Need(Quaternion.Angle(dataHideProof.transform.rotation,rotation)<.001f,"data collapse continued yaw settling");
                }
                Need(dataHideProof.transform.localScale.x<shownScale*.001f,"data hide did not collapse");
                Need(spatial.ContentOffset==requestedOffset&&spatial.PlatformCenter==requestedCenter&&spatial.ContentScale==3,"data hide replaced requested placement");
                driver.requested=true;for(int i=251;i<=650;i++)driver.EvaluateAt(i*.01);
                Need(Mathf.Abs(dataHideProof.transform.localScale.x-3)<.001f,"data show failed to restore content scale");
                var restoredAnchor=requestedCenter+Quaternion.Euler(0,spatial.PlatformYaw,0)*requestedOffset;
                Need(Vector3.Distance(dataHideProof.transform.TransformPoint(pivot),restoredAnchor)<.001f,"data show failed to restore requested placement");
            }finally{UnityEngine.Object.DestroyImmediate(dataHideProof);}
            var headerProof=new GameObject("Header reveal proof",typeof(RectTransform),typeof(Canvas));
            try{
                var chrome=headerProof.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,"Header",new Vector2(640,480));
                foreach(float phase in new[]{.05f,.15f,.3f,.6f,1f}){
                    headerProof.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);headerProof.transform.localScale=Vector3.one*.001f;
                    PanelReveal.ApplyProgress(headerProof.transform,480,phase);
                    Need(Mathf.Abs(chrome.Title.rectTransform.lossyScale.y-.001f)<.000001f,"header height changed during reveal");
                    var dimensions=PanelReveal.ScaleAt(phase,480);if(phase<=.3f)Need(Mathf.Abs(dimensions.y-.1f)<.00001f,"body opened before header width completed");
                }
            }finally{UnityEngine.Object.DestroyImmediate(headerProof);}
            foreach(var entry in new[]{new[]{.25f,.25f},new[]{.5f,.5f},new[]{.8f,.8f},new[]{1.2f,1.2f},new[]{1.5f,1.5f},new[]{2f,2f}})
                Need(Mathf.Approximately(TutorialScaleRange.Clamp(.07f*entry[0],.07f),.07f*entry[1]),"tutorial changed an admitted positive scale");
            var previewHead=new GameObject("Preview interaction proof");
            try{
                var preview=new PreviewRotation();var bounds=new Bounds(Vector3.forward,Vector3.one*.5f);var ray=new Ray(Vector3.zero,Vector3.forward);
                var weighted=new PreviewRotation{AutoRotate=false};weighted.SetHoverStrength(.5f);weighted.Advance(1);Need(Mathf.Abs(weighted.HoverScale-1.015f)<.00001f,"half-strength eye preview is not half of full hover growth");
                weighted.Pointer(ray,false,bounds,previewHead.transform);weighted.Advance(1);Need(Mathf.Abs(weighted.HoverScale-1.015f)<.00001f,"routed pointer overwrote aggregate eye hover strength");
                weighted.SetHoverStrength(1);weighted.Advance(1);Need(Mathf.Abs(weighted.HoverScale-1.03f)<.00001f,"hand preview lost full hover strength");weighted.SetHoverStrength(0);weighted.Advance(1);Need(Mathf.Abs(weighted.HoverScale-1)<.00001f,"cleared preview hover retained visual growth");
                var manual=new PreviewRotation{AutoRotate=false};manual.Reset(145);manual.Advance(1);Need(Mathf.Abs(manual.Yaw-145)<.001f,"manual intro rotated before a grab");
                manual.Pointer(ray,true,bounds,previewHead.transform);var vertical=ray;vertical.origin+=Vector3.up*.1f;manual.Pointer(vertical,true,bounds,previewHead.transform);for(int i=0;i<30;i++)manual.Advance(1f/30);Need(Mathf.Abs(manual.Yaw-145)<.001f,"vertical intro drag changed yaw");manual.Cancel();Need(!manual.Captured,"cancel retained intro grab");
                preview.Pointer(ray,false,bounds,previewHead.transform);preview.Advance(.18f);Need(Mathf.Abs(preview.HoverScale-1.03f)<.00001f,"preview hover is not three percent");
                preview.Pointer(ray,true,bounds,previewHead.transform);Need(preview.Captured,"preview did not capture");float before=preview.Yaw;ray.origin+=Vector3.right*.1f;preview.Pointer(ray,true,bounds,previewHead.transform);for(int i=0;i<30;i++)preview.Advance(1f/30);Need(Mathf.Abs(Mathf.DeltaAngle(before,preview.Yaw))>10,"preview drag did not rotate");
                preview.Pointer(new Ray(Vector3.zero,Vector3.left),false,bounds,previewHead.transform);preview.Pointer(new Ray(Vector3.zero,Vector3.left),false,bounds,previewHead.transform);preview.Advance(.25f);Need(!preview.Captured&&Mathf.Abs(preview.HoverScale-1)<.00001f,"preview release did not restore hover scale");
            }finally{UnityEngine.Object.DestroyImmediate(previewHead);}
            var forwardSeats=VerifyCanonicalSeats(theme,false);var reverseSeats=VerifyCanonicalSeats(theme,true);
            foreach(var pair in forwardSeats)Need(Vector3.Distance(pair.Value,reverseSeats[pair.Key])<.001f,"panel creation order changed canonical seating");
            Need(Mathf.Abs(theme.hoverIn-.1f)<.0001f&&Mathf.Abs(theme.hoverOut-.075f)<.0001f,"hover timings drifted");
            Need(Mathf.Abs(.08f*theme.modelGatePreviewRatio-.005f)<.00001f,"model preview exceeds half a percent");
            Need(TimelinePanel.PanelSize.x==960,"timeline width drifted");
            foreach(var action in new[]{TimelinePanel.Control.Previous,TimelinePanel.Control.Next,TimelinePanel.Control.ZoomIn,TimelinePanel.Control.ZoomOut,TimelinePanel.Control.PanLeft,TimelinePanel.Control.PanRight,TimelinePanel.Control.FitActivity,TimelinePanel.Control.FullRange,TimelinePanel.Control.Views})
                foreach(var control in TimelinePanel.ControlBounds)Need(control.Key!=action,"removed timeline control remains interactive");
            Debug.Log("RERUN_XR_SHARED_PANEL_REVEAL_PASS");
        }
    }
}
#endif
