using System;
using System.Linq;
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
            VerifySourceLocalAnchor();VerifyPinHit();
            Debug.Log("RECORDED_LABELS_VERIFIED source_lifetime affine workspace_scale invalid_anchors");
        }
        static void VerifySourceLocalAnchor(){
            var workspace=new GameObject("Subnormal workspace");var source=new GameObject("Source frame");
            try{
                source.transform.SetParent(workspace.transform,false);source.transform.localPosition=new Vector3(2,3,4);source.transform.localRotation=Quaternion.Euler(0,35,0);source.transform.localScale=Vector3.one*2;
                workspace.transform.localScale=Vector3.one*float.Epsilon;
                var basis=Matrix4x4.Rotate(Quaternion.Euler(90,0,0));var center=new Vector3(100,200,0);var point=center+new Vector3(1,2,3);
                var expected=Matrix4x4.TRS(source.transform.localPosition,source.transform.localRotation,source.transform.localScale).MultiplyPoint3x4(basis.MultiplyVector(point-center));
                foreach(float scale in new[]{float.Epsilon,0f,1f}){
                    workspace.transform.localScale=Vector3.one*scale;
                    Need(RerunXR.Presentation.RecordedLabelTarget.TrySourceLocalAnchor(source.transform,workspace.transform,basis,center,point,out var actual)&&Vector3.Distance(actual,expected)<.0001f,"Source anchor depends on invertible presented workspace scale");
                }
                Need(!RerunXR.Presentation.RecordedLabelTarget.TrySourceLocalAnchor(source.transform,workspace.transform,Matrix4x4.Scale(Vector3.one*2),Vector3.zero,Vector3.one*float.MaxValue,out _),"Overflowing local anchor accepted");
            }finally{UnityEngine.Object.DestroyImmediate(source);UnityEngine.Object.DestroyImmediate(workspace);}
        }
        public static void VerifyPinRouting(RerunXR.Presentation.WorkspacePresenter owner,RerunXR.Presentation.TimelinePointerInput input,RerunXR.Presentation.TimelinePanel panel){
            const System.Reflection.BindingFlags fields=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var node=new GameObject("Routed label regression");
            try{
                int toggles=0;var annotation=node.AddComponent<RerunXR.Presentation.FeatureAnnotation>();
                annotation.Initialize(owner.view,owner.theme,"Pinned subject",null,()=>Vector3.forward*.4f,.009f,()=>Vector3.right*.1f);annotation.ConfigurePin(()=>toggles%2==1,()=>toggles++);annotation.Show();annotation.Advance(2);Canvas.ForceUpdateCanvases();
                var button=node.transform.Find("Annotation label/Pin subject").GetComponent<UnityEngine.UI.Graphic>();var rect=button.rectTransform;var center=rect.TransformPoint(rect.rect.center);var pinRay=new Ray(center-rect.forward*.2f,rect.forward);
                var guard=button.GetComponent<RerunXR.Presentation.ButtonActivationGuard>();
                // The synchronous render gate runs in Edit Mode, where AddComponent
                // does not deliver this plain MonoBehaviour's runtime enable lifecycle.
                if(!Application.isPlaying)EditModeLifecycle.Invoke(guard,"OnEnable");
                Need(!guard.Admitted&&RerunXR.Presentation.ButtonActivationGuard.Blocks(pinRay,input.NearestUiDistance(pinRay)),"PIN fixture did not register its visible canonical button with shared admission");
                var railPoint=panel.transform.TransformPoint(new Vector3(-300,-35,0));var railRay=new Ray(railPoint-panel.transform.forward*.2f,panel.transform.forward);
                input.CancelCapturedInput();input.SubmitRay(railRay,false,3);panel.Pointer(railRay,true,true);Need(panel.Captured,"PIN regression rail did not acquire capture");
                typeof(RerunXR.Presentation.TimelinePointerInput).GetField("previousHeld",fields).SetValue(input,true);
                input.SubmitRay(pinRay,true,3);Need(panel.Captured&&toggles==0,"PIN stole an existing drag");input.SubmitRay(pinRay,false,3);Need(!panel.Captured&&toggles==0,"PIN swallowed an existing drag release");
                RerunXR.Presentation.ButtonActivationGuard.Rearm(button);input.SubmitRay(pinRay,true,3);Need(input.WaitingForInputRelease&&toggles==0,"Early PIN press bypassed shared admission");
                typeof(RerunXR.Presentation.ButtonActivationGuard).GetField("appeared",fields).SetValue(guard,Time.realtimeSinceStartupAsDouble-1);
                input.SubmitRay(pinRay,true,3);Need(toggles==0&&input.WaitingForInputRelease,"Held early PIN activated after delay");input.SubmitRay(pinRay,false,3);input.SubmitRay(pinRay,false,3);Need(button.color==owner.theme.hover,"PIN route omitted shared hover feedback");
                input.SubmitRay(pinRay,true,3);Need(toggles==1&&button.color==owner.theme.selection,"Fresh PIN press or feedback failed");
                var away=new Ray(Vector3.zero,Vector3.back);input.SubmitRay(away,true,3);Need(input.LastTargetKind==28&&input.WorkspaceHandInputBlocked(away),"Held PIN leaked to workspace acquisition");input.SubmitRay(away,false,3);Need(!input.WorkspaceHandInputBlocked(away),"PIN release retained input ownership");
            }finally{input.CancelCapturedInput();UnityEngine.Object.DestroyImmediate(node);}
        }
        public static void VerifyRuntimePinControls(RerunXR.Presentation.WorkspacePresenter owner){
            var labels=owner.GetComponentsInChildren<RerunXR.Presentation.RecordedSubjectAnnotation>(true).Where(label=>label.IsFor(owner)).SelectMany(label=>label.GetComponentsInChildren<RerunXR.Presentation.FeatureAnnotation>(true)).ToArray();
            var labelPins=labels.Where(label=>label.GetComponentInChildren<RerunXR.Presentation.PinGraphic>(true)!=null).ToArray();
            Need(labelPins.Length==(owner.ActivePresentationProfile.PinAvailable?1:0),"Permanent label PIN icon policy differs for "+owner.ActiveExampleId);
            var panel=owner.GetComponent<RerunXR.Presentation.WristTimeline>()?.Panel;Need(panel!=null,"Wrist timeline missing");panel.Refresh();
            var button=panel.transform.Find("Follow Object");
            foreach(var timeline in new[]{owner.Timeline,panel}){
                Need(timeline!=null,"Normal or wrist timeline missing");timeline.Refresh();var control=timeline.transform.Find("Follow Object");
                Need(control!=null&&control.GetComponentInChildren<RerunXR.Presentation.PinGraphic>(true)!=null,"Timeline Follow Object has no font-independent pin icon");
                Need(control.GetComponentInChildren<UnityEngine.UI.Text>(true)?.text==RerunXR.Presentation.UiLocalization.Text("Follow Object"),"Timeline follow control caption missing");
                Need(control.gameObject.activeSelf==owner.SubjectPinControlAvailable,"Timeline Follow Object visibility differs from current source anchor availability");
            }
            if(!owner.SubjectPinControlAvailable)return;
            var spatial=owner.SpatialPresentation;bool pinned=spatial.SubjectPinned;var offset=spatial.ContentOffset;float yaw=spatial.ContentYaw,scale=spatial.ContentScale;
            try{
                Need(owner.ToggleSubjectPin()&&owner.SubjectPinEnabled!=pinned,"Wrist PIN owner did not toggle source following");panel.Refresh();
                Need(button.GetComponent<UnityEngine.UI.Graphic>().color==(owner.SubjectPinEnabled?owner.theme.selection:owner.theme.title),"Wrist PIN did not show shared state");
                labelPins[0].ActivatePin();Need(owner.SubjectPinEnabled==pinned,"Label and wrist PIN use different state owners");
            }finally{Need(spatial.TrySetContentState(offset,yaw,scale,pinned),"PIN control fixture could not restore authored state");panel.Refresh();}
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
                var icon=rect.GetComponentInChildren<RerunXR.Presentation.PinGraphic>();Need(icon!=null,"Label PIN relies on text instead of a vector icon");
                using(var vertices=new UnityEngine.UI.VertexHelper()){typeof(RerunXR.Presentation.PinGraphic).GetMethod("OnPopulateMesh",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.DeclaredOnly).Invoke(icon,new object[]{vertices});Need(vertices.currentVertCount>=20,"Label PIN vector icon generated no visible geometry");}
                var title=node.GetComponentInChildren<TMPro.TMP_Text>();Need(title.rectTransform.anchoredPosition.x+title.rectTransform.sizeDelta.x*.5f<=rect.anchoredPosition.x-rect.sizeDelta.x*.5f-8,"Label title overlaps PIN icon control");
                annotation.ActivatePin();Need(pinned,"Label pin did not request a pin state change");
                node.SetActive(false);Need(!RerunXR.Presentation.FeatureAnnotation.TryPinHit(ray,out _,out _),"Hidden label intercepts workspace gestures");
            }finally{UnityEngine.Object.DestroyImmediate(node);UnityEngine.Object.DestroyImmediate(cameraNode);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
