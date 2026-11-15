#if UNITY_EDITOR
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Real full-view opaque UI and the production after-transparent narrative pass, not empty exclusion rectangles.</summary>
    public static class NarratorOcclusionVerification
    {
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Narrator final-pass visibility: "+reason);}
        public static JObject Verify(Camera camera,NarratorCoordinator narrator,Transform parent,RerunTheme theme,Texture2D pixels,Action<string> capture)
        {
            int identity=narrator.SphereInstanceId;Need(identity!=0&&narrator.SphereRenderingReady,"persistent orb is not ready");
            var shell=narrator.VoiceAudioSource.GetComponent<MeshRenderer>();var renderers=shell.GetComponentsInChildren<MeshRenderer>();
            Need(renderers.Length==3&&renderers.All(part=>part.gameObject.layer==NarrativeBackdropFeature.OrbLayer),"orb renderers do not use their dedicated layer");
            Need(renderers.All(part=>part.sharedMaterial.passCount==1&&part.sharedMaterial.shader.FindPassTagValue(0,new ShaderTagId("LightMode")).name=="NarratorOrb"),"orb also has a base transparent pass");
            var checks=new JArray();
            void Check(string name,bool narrative)
            {
                int beforeOrb=NarrativeBackdropFeature.OrbDrawn,beforeCopy=NarrativeBackdropFeature.Copied,beforeNarrative=NarrativeBackdropFeature.Drawn;
                capture(name);
                Need(narrator.SphereInstanceId==identity&&narrator.SphereRenderingReady,"occlusion replaced or hid the persistent orb");
                Need(NarrativeBackdropFeature.OrbDrawn==beforeOrb+1,"target camera did not execute exactly one final orb renderer list");
                Need(narrative?NarrativeBackdropFeature.Copied>beforeCopy&&NarrativeBackdropFeature.Drawn>beforeNarrative:NarrativeBackdropFeature.Copied==beforeCopy,"orb-only rendering copied the scene, or the narrative overlay was not actually drawn");
                foreach(var corner in new[]{new Vector2(.12f,.12f),new Vector2(.88f,.12f),new Vector2(.12f,.88f),new Vector2(.88f,.88f)})
                {
                    var red=pixels.GetPixel((int)(corner.x*pixels.width),(int)(corner.y*pixels.height));Need(red.r>.65f&&red.g<.15f&&red.b<.15f,"opaque red UI does not actually cover the viewport");
                }
                var center=camera.WorldToViewportPoint(narrator.SpherePosition);int x=Mathf.RoundToInt(center.x*pixels.width),y=Mathf.RoundToInt(center.y*pixels.height),colored=0;
                for(int dy=-4;dy<=4;dy++)for(int dx=-4;dx<=4;dx++)
                {
                    var color=pixels.GetPixel(Mathf.Clamp(x+dx,0,pixels.width-1),Mathf.Clamp(y+dy,0,pixels.height-1));if(color.g+color.b>.35f)colored++;
                }
                Need(colored>=9,"opaque UI or late narrative redraw covered the visible core");checks.Add(new JObject{["capture"]=name,["actual_core_pixels"]=colored,["final_renderer_list_count"]=1,["narrative_after_transparent_draw"]=narrative});
            }
            GameObject ordinary=null;NarrativeScreen narrativeScreen=null;
            try
            {
                Need(!NarrativeBrushVolume.RefractionVisible,"run the orb-only case before creating narrative UI");
                ordinary=new GameObject("Actual opaque queue4000 UI fixture",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));ordinary.transform.SetParent(parent,false);ordinary.transform.localScale=Vector3.one*.001f;ordinary.transform.SetPositionAndRotation(camera.transform.position+camera.transform.forward*.4f,camera.transform.rotation);ordinary.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
                AddOpaqueRed(ordinary.transform);MenuOverlay.Apply(ordinary.transform);Check("orb-over-full-opaque-menu-ui",false);UnityEngine.Object.DestroyImmediate(ordinary);ordinary=null;
                var node=new GameObject("Actual opaque narrative after-pass fixture",typeof(RectTransform));node.transform.SetParent(parent,false);narrativeScreen=node.AddComponent<NarrativeScreen>();narrativeScreen.Initialize(camera,theme);narrativeScreen.Show("",null,null);AddOpaqueRed(node.transform);SettleNarrative(narrativeScreen);MenuOverlay.Apply(node.transform);NarrativeBackdropFeature.SetLayer(node.transform);
                foreach(var brush in node.GetComponentsInChildren<NarrativeBrushVolume>()){EditModeLifecycle.Invoke(brush,"OnEnable");brush.RefreshVisibility();}
                Need(NarrativeBrushVolume.RefractionVisible,"actual readable narrative brush did not request its after-transparent pass");Check("orb-over-full-opaque-narrative-afterpass",true);
                return new JObject{["persistent_instance_id"]=identity,["same_instance"]=true,["three_custom_pass_renderers"]=true,["no_orb_scene_copy"]=true,["opaque_ui_pixel_checks"]=checks};
            }
            finally{if(ordinary!=null)UnityEngine.Object.DestroyImmediate(ordinary);if(narrativeScreen!=null)UnityEngine.Object.DestroyImmediate(narrativeScreen.gameObject);}
        }
        static void SettleNarrative(NarrativeScreen screen)
        {
            // Initialize deliberately hides the workspace. Show requests a reveal;
            // one LateUpdate does not advance its request-visibility scale to one.
            // Advance that real production transition before claiming full-view UI.
            bool capturing=PresentationTime.Capturing;double seconds=PresentationTime.CaptureSeconds;float delta=PresentationTime.CaptureFrameDeltaTime;
            double start=PresentationTime.Seconds;var motion=screen.GetComponent<MotionSystem>();
            try{
                PresentationTime.Capturing=true;PresentationTime.CaptureFrameDeltaTime=1f/60;
                for(int frame=0;frame<=120;frame++){PresentationTime.CaptureSeconds=start+frame/60d;EditModeLifecycle.Invoke(screen,"LateUpdate");motion.EvaluateAt(PresentationTime.CaptureSeconds);}
                Need(motion.OpeningComplete&&motion.PresentedScale>=.00099f,"full-view narrative fixture did not finish its actual reveal");
                Need(screen.GetComponent<CanvasGroup>().alpha>=.999f,"full-view narrative fixture remains transparent");
            }finally{PresentationTime.Capturing=capturing;PresentationTime.CaptureSeconds=seconds;PresentationTime.CaptureFrameDeltaTime=delta;}
        }
        static void AddOpaqueRed(Transform parent)
        {
            var node=new GameObject("Fully opaque red UI covering the view",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image));node.transform.SetParent(parent,false);var image=node.GetComponent<Image>();image.rectTransform.sizeDelta=Vector2.one*10000;image.color=Color.red;image.raycastTarget=false;
        }
    }
}
#endif
