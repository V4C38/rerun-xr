#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using InteractionMode = RerunXR.Presentation.InteractionMode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using UnityEngine.XR.Hands;
namespace RerunXR.Spikes.Editor
{
    // Actual production URP ordering and opacity. Native SPI eye-layer qualification
    // is supplied separately by LaserStereoCapture on the headset.
    public static class LaserPresentationVerification
    {
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Laser presentation: "+why);}
        public static void Run()
        {
            try{EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);PlatformProbeBuild.Configure();CheckCaptureEndpoints();CheckVisibility();Check();EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void CheckCaptureEndpoints()
        {
            var raw=new Ray(new Vector3(.1f,.2f,-.2f),new Vector3(3,1,2).normalized);
            var acquired=new Vector3(0,.35f,1.2f);
            foreach(var delta in new[]{new Vector3(.1f,.1f,0),new Vector3(5,2,-1)})
            {
                var effective=acquired+WorkspaceManipulator.LaserDisplacement(delta);
                Need(Vector3.Distance(effective,acquired)<=.30001f,"fixture exceeds laser displacement cap");
                AssertCapturedEndpoint(raw,effective);
            }
            Debug.Log("RERUN_XR_LASER_CAPTURE_ENDPOINT_PASS off-ray effective material point, decreasing gain/cap and exact beam/marker");
        }
        // Also called with real presented anchors by RecordingGeometryGrabVerification
        // after scaling and capped pointer/two-hand motion.
        public static void AssertCapturedEndpoint(Ray rawRay,Vector3 actualShownAnchor)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var root=new GameObject("Captured laser endpoint fixture");
            try
            {
                var input=root.AddComponent<TimelinePointerInput>();input.enabled=false;
                var draw=typeof(TimelinePointerInput).GetMethod("DrawPointer",flags);
                var beforeOrigin=rawRay.origin;var beforeDirection=rawRay.direction;
                draw.Invoke(input,new object[]{1,rawRay,Vector3.Distance(rawRay.origin,actualShownAnchor),true,.1f,.4f,(Vector3?)actualShownAnchor});
                var line=((LineRenderer[])typeof(TimelinePointerInput).GetField("pointerLines",flags).GetValue(input))[0];
                var cursor=((GameObject[])typeof(TimelinePointerInput).GetField("pointerCursors",flags).GetValue(input))[1];
                Need(line.enabled&&Vector3.Distance(line.GetPosition(1),actualShownAnchor)<.000001f,"captured beam endpoint projected off actual shown material point");
                Need(Vector3.Distance(cursor.transform.position,actualShownAnchor)<.000001f,"captured marker differs from effective material point");
                Need(rawRay.origin==beforeOrigin&&rawRay.direction==beforeDirection,"visual capture endpoint changed semantic ray");
                // Ordinary hover keeps the baseline ray and authored positional reveal.
                draw.Invoke(input,new object[]{1,rawRay,1.1f,true,.1f,.4f,null});
                Need(Vector3.Distance(line.GetPosition(1),rawRay.GetPoint(Mathf.Lerp(.1f,1.1f,.4f)))<.000001f,"ordinary hover inherited capture endpoint");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }

        static void CheckVisibility()
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var root=new GameObject("Laser visibility lifecycle fixture");var eye=new GameObject("Laser visibility eye",typeof(Camera));var theme=ScriptableObject.CreateInstance<RerunTheme>();
            var previousMode=InteractionModeSettings.Mode;bool hadMode=PlayerPrefs.HasKey("rerunxr.interactionMode");
            try
            {
                var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.view=eye.GetComponent<Camera>();owner.theme=theme;
                var tour=root.AddComponent<OnboardingController>();tour.enabled=false;typeof(WorkspacePresenter).GetProperty("Onboarding").GetSetMethod(true).Invoke(owner,new object[]{tour});
                typeof(OnboardingController).GetField("owner",flags).SetValue(tour,owner);
                var input=root.AddComponent<TimelinePointerInput>();input.enabled=false;input.presenter=owner;
                InteractionModeSettings.Mode=InteractionMode.HandControllerOnly;
                var inputType=typeof(TimelinePointerInput);var pointerType=inputType.GetNestedType("TrackedPointer",BindingFlags.NonPublic);
                var samples=(Array)inputType.GetField("trackedPointers",flags).GetValue(input);
                var sample=Activator.CreateInstance(pointerType);
                void Set(string name,object value){pointerType.GetField(name).SetValue(sample,value);samples.SetValue(sample,0);}
                void Input(string name,object value)=>inputType.GetField(name,flags).SetValue(input,value);
                var state=((InteractionLaserState[])inputType.GetField("laserStates",flags).GetValue(input))[0];
                var lines=(LineRenderer[])inputType.GetField("pointerLines",flags).GetValue(input);var cursors=(GameObject[])inputType.GetField("pointerCursors",flags).GetValue(input);
                var update=inputType.GetMethod("UpdateHoverPointers",flags);var hide=inputType.GetMethod("HidePointers",flags);
                void Frame(bool prime=false){hide.Invoke(input,new object[]{false});if(prime){double now=Time.realtimeSinceStartupAsDouble;state.Advance(now-.25,true,true,1);state.Advance(now,true,true,1);}update.Invoke(input,null);}
                void Step(TutorialStep step)=>typeof(OnboardingController).GetProperty("Step").GetSetMethod(true).Invoke(tour,new object[]{step});
                Set("Tracked",true);Set("RayValid",true);Set("PalmValid",true);Set("PalmForward",Vector3.forward);Set("PalmDorsal",Vector3.up);Set("Position",new Vector3(0,-.3f,.4f));Set("Ray",new Ray(Vector3.zero,Vector3.forward));Set("Hit",true);Set("Distance",1f);Set("LaserStart",.1f);
                Step(TutorialStep.Done);Frame(true);Need(lines[0]!=null&&lines[0].enabled&&cursors[1].activeSelf,"valid extended palm-down hand did not show beam/tip");
                Step(TutorialStep.Boot);Frame();Need(!lines[0].enabled&&!cursors[1].activeSelf&&state.Visibility==0,"Boot/tracking wait retained a beam or endpoint");
                Step(TutorialStep.Done);typeof(WorkspacePresenter).GetProperty("Onboarding").GetSetMethod(true).Invoke(owner,new object[]{null});Frame(true);Set("Hit",false);Set("Distance",float.PositiveInfinity);Frame();Need(!lines[0].enabled&&!cursors[1].activeSelf&&state.Visibility==0,"first empty update retained laser");
                Set("Hit",true);Set("Distance",1f);Set("Held",true);Input("pointerOwner",0);Input("previousHeld",true);Input("previousSource",3);Input("pinPressed",true);Frame(true);
                Set("Hit",false);Set("Distance",float.PositiveInfinity);Frame();Need(lines[0].enabled,"live captured target vanished on hover miss");
                Set("PalmDorsal",Vector3.down);Frame();Need(!lines[0].enabled&&(bool)inputType.GetField("pinPressed",flags).GetValue(input),"palm visibility rejection canceled capture or left beam visible");
                Set("PalmDorsal",Vector3.up);Set("Held",false);Input("pinPressed",false);Frame();Need(!lines[0].enabled,"released capture retained last target");
                Set("Hit",true);Set("Distance",1f);InteractionModeSettings.Mode=InteractionMode.EyePinchOnly;Frame(true);Need(!lines[0].enabled&&!cursors[1].activeSelf,"eye-only mode showed hand laser");
                Debug.Log("RERUN_XR_LASER_VISIBILITY_PASS startup, immediate miss, live capture, roll visibility without cancel, release and eye-only suppression");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(eye);UnityEngine.Object.DestroyImmediate(theme);
                if(hadMode)InteractionModeSettings.Mode=previousMode;else{PlayerPrefs.DeleteKey("rerunxr.interactionMode");PlayerPrefs.Save();}
            }
        }

        public static void Check()
        {
            string folder=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??Path.GetTempPath(),"laser-presentation");Directory.CreateDirectory(folder);
            var renderer=AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/RerunXRUnityClient/Settings/PlatformProbeRenderer.asset");
            Need(renderer!=null&&(renderer.transparentLayerMask&(1<<NarrativeBackdropFeature.PointerLayer))==0,"pointer layer remains in normal transparent pass");
            var root=new GameObject("Laser production ordering fixture");
            var node=new GameObject("Laser render camera",typeof(Camera));var camera=node.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.15f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=5;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.allowHDR=false;
            camera.cullingMask=(1<<NarrativeBackdropFeature.PointerLayer)|(1<<NarrativeBackdropFeature.Layer)|(1<<NarrativeBackdropFeature.OrbLayer)|1;
            var target=new RenderTexture(256,256,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            var pixels=new Texture2D(256,256,TextureFormat.RGBA32,false,true);var previousTarget=RenderTexture.active;
            var material=new Material(Resources.Load<Shader>("InteractionPointer")){color=new Color(1,1,1,.35f)};
            var lineNode=new GameObject("Dedicated hand beam",typeof(LineRenderer));lineNode.transform.SetParent(root.transform);lineNode.layer=NarrativeBackdropFeature.PointerLayer;
            var line=lineNode.GetComponent<LineRenderer>();line.sharedMaterial=material;line.positionCount=2;line.useWorldSpace=true;line.startWidth=line.endWidth=.009f;line.SetPosition(0,new Vector3(-.12f,0,1));line.SetPosition(1,new Vector3(.12f,0,1));
            var marker=GameObject.CreatePrimitive(PrimitiveType.Sphere);marker.transform.SetParent(root.transform);marker.layer=NarrativeBackdropFeature.PointerLayer;marker.transform.position=line.GetPosition(1);marker.transform.localScale=Vector3.one*.025f;marker.GetComponent<Renderer>().sharedMaterial=material;
            var canvasNode=new GameObject("Late opaque application UI",typeof(RectTransform),typeof(Canvas));canvasNode.transform.SetParent(root.transform);canvasNode.transform.position=Vector3.forward*.4f;canvasNode.transform.localScale=Vector3.one*.001f;var canvas=canvasNode.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            var imageNode=new GameObject("Opaque late UI covering beam",typeof(RectTransform),typeof(CanvasRenderer),typeof(Image));imageNode.transform.SetParent(canvasNode.transform,false);var image=imageNode.GetComponent<Image>();image.rectTransform.sizeDelta=Vector2.one*1000;image.color=new Color(.1f,.05f,.02f,1);NarrativeBackdropFeature.SetLayer(canvasNode.transform);
            var narratorNode=new GameObject("Production orb occluder");narratorNode.transform.SetParent(root.transform);var narrator=narratorNode.AddComponent<NarratorCoordinator>();var orb=new NarratorOrbPresenter(narratorNode.transform);typeof(NarratorCoordinator).GetField("orb",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(narrator,orb);orb.AudioOutput.transform.position=new Vector3(.06f,0,.6f);
            var activeField=typeof(NarratorCoordinator).GetField("<Active>k__BackingField",BindingFlags.Static|BindingFlags.NonPublic);var previousNarrator=NarratorCoordinator.Active;activeField.SetValue(null,narrator);
            var hands=node.AddComponent<TrackedHandPresentation>();hands.Bind(camera);
            var hand=hands.SetVerificationPose(Handedness.Right,true);hand.rotation=Quaternion.Euler(72,15,-20);
            var skin=hand.GetComponentInChildren<SkinnedMeshRenderer>();var baked=new Mesh();
            skin.BakeMesh(baked);hand.position+=new Vector3(-.045f,0,.7f)-skin.transform.TransformPoint(baked.bounds.center);UnityEngine.Object.DestroyImmediate(baked);
            Color[] Read(){hands.RefreshVerificationPose();Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();RenderTexture.active=previousTarget;return pixels.GetPixels();}
            try
            {
                Need(material.shader!=null&&material.shader.name=="RerunXR/InteractionPointer","baseline pointer shader changed");
                line.enabled=false;marker.SetActive(false);skin.enabled=false;var withoutHand=Read();skin.enabled=true;var before=Read();
                line.enabled=true;marker.SetActive(true);int passes=NarrativeBackdropFeature.PointerDrawn;int orbPasses=NarrativeBackdropFeature.OrbDrawn;var after=Read();
                Need(NarrativeBackdropFeature.PointerDrawn==passes+1&&NarrativeBackdropFeature.OrbDrawn==orbPasses+1,"production late pointer/orb passes did not execute exactly once");
                int Pixel(Vector3 position){var view=camera.WorldToViewportPoint(position);return Mathf.RoundToInt(view.y*255)*256+Mathf.RoundToInt(view.x*255);}
                int overHand=0;
                for(int index=0;index<before.Length;index++)
                    if(before[index].r>withoutHand[index].r+.03f&&after[index].r>before[index].r+.01f)overHand++;
                Need(overHand>=3,"production hand silhouette covered the beam");
                int beamPixel=Pixel(new Vector3(-.113f,0,1));var baseline=before[beamPixel];var shown=after[beamPixel];
                float expected=baseline.r*(1-.35f)+.35f;Need(Mathf.Abs(shown.r-expected)<.025f,"beam lost authored alpha or was drawn twice: "+shown.r+" expected "+expected);
                int orbPixel=Pixel(orb.Position);Need(after[orbPixel].r>before[orbPixel].r+.08f,"production orb covered beam");
                int tipPixel=Pixel(marker.transform.position);Need(after[tipPixel].r>before[tipPixel].r+.1f,"late UI covered endpoint marker");
                Need((marker.transform.position-line.GetPosition(1)).sqrMagnitude<1e-12f,"beam endpoint differs from marker");
                File.WriteAllBytes(Path.Combine(folder,"beam-tip-after-ui-orb.png"),pixels.EncodeToPNG());
                File.WriteAllText(Path.Combine(folder,"rendering.json"),new JObject{["passed"]=true,["production_pipeline"]=true,["single_pointer_pass"]=true,["beam_pixels_over_actual_hand"]=overHand,["authored_alpha"]=.35f,["actual_beam_red"]=shown.r,["expected_beam_red"]=expected,["native_spi_verified"]=false,["physical_headset_verified"]=false}.ToString());
                Debug.Log("RERUN_XR_LASER_PRESENTATION_PASS original shader, one draw after overlays, unchanged alpha, exact beam/tip endpoint; native SPI is separate");
            }
            finally
            {
                RenderTexture.active=previousTarget;UnityEngine.Object.DestroyImmediate(root);activeField.SetValue(null,previousNarrator);UnityEngine.Object.DestroyImmediate(node);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(pixels);target.Release();UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
#endif
