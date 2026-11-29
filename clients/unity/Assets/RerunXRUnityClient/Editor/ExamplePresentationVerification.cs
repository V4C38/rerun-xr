#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using RerunXR.Presentation;
using RerunXR.Presentation.Connectivity;
namespace RerunXR.Spikes.Editor
{
    public static class ExamplePresentationVerification
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Example presentation: "+message);}
        public static void Verify(Camera head,RerunTheme theme){
            var root=new GameObject("Example presentation proof");
            try{
                var story=new GameObject("Narration proof",typeof(RectTransform));story.transform.SetParent(root.transform,false);var screen=story.AddComponent<NarrativeScreen>();screen.Initialize(head,theme);Need(screen.GetComponentsInChildren<NarrativeBrushVolume>(true).Length==1,"floating narrative must have exactly one text backdrop and no action-button swoosh");var hero=root.AddComponent<ExampleHero>();hero.Initialize(screen,theme);
                foreach(var id in new[]{"go2-moving","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam","go2-moving","hocap","openneuro-mri"}){var profile=ExampleIntroduction.For(id);screen.Show(profile.Title,"Continue",()=>{},withHero:true);hero.Show(profile);var permittedTextBackdrop=screen.GetComponentsInChildren<NarrativeBrushVolume>(true);Need(permittedTextBackdrop.Length==1&&hero.GetComponentsInChildren<NarrativeBrushVolume>(true).All(brush=>brush==permittedTextBackdrop[0]),id+" hero or feature labels gained a decorative swoosh outside the floating text backdrop");Need(hero.GetComponentsInChildren<MeshRenderer>().Length>0,id+" has no hero");Need(hero.GetComponentsInChildren<FeatureAnnotation>().Length==profile.Features.Count,id+" retained another example's features");var model=hero.GetComponentsInChildren<MeshFilter>().First().sharedMesh;Need(model.bounds.size.sqrMagnitude>0,id+" has empty model bounds");}
                bool failed=false;try{ExampleIntroduction.For("missing-example");}catch(ArgumentException){failed=true;}Need(failed,"unknown bundled example silently selected a hero");
                VerifySourcePresentationMetadata();
                VerifyExcerptInteraction(head,root.transform);
                NarratorMotionVerification.VerifyLabelAttachment(head);
                var target=new Vector3(0,0,1);var node=new GameObject("Moving annotation proof");node.transform.SetParent(root.transform,false);var annotation=node.AddComponent<FeatureAnnotation>();annotation.Initialize(head,theme,"Target",null,()=>target,.02f,()=>Vector3.right*.1f);annotation.Show();annotation.Advance(2);annotation.Hide();target+=Vector3.right*.2f;annotation.Advance(.1f);var leader=annotation.GetComponentsInChildren<LineRenderer>().Single(line=>line.positionCount==2);Need(Vector3.Distance(leader.GetPosition(0),target)<.00001f,"exit detached the leader from its moving target");
                annotation.gameObject.SetActive(false);typeof(FeatureAnnotation).GetMethod("OnDisable",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(annotation,null); // This suite runs outside Play Mode; invoke the lifecycle callback explicitly.
                Need(annotation.GetComponentsInChildren<LineRenderer>(true).All(line=>!line.enabled)&&!annotation.GetComponentInChildren<Canvas>(true).enabled,"disabled annotation retained world-space graphics");
                foreach(var brush in screen.GetComponentsInChildren<NarrativeBrushVolume>())RerunXR.Presentation.Editor.NarrativeCloudVerification.VerifyGeometry(brush);
                RerunXR.Presentation.Editor.NarrativeCloudVerification.VerifyScaleIndependence();
                VerifyCarousel(head,theme,root.transform);
                Debug.Log("RERUN_XR_EXAMPLE_PRESENTATION_PASS unique heroes, explicit profiles, stationary labels, no roll, live exit anchors and routed carousel");
            }finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void RunExcerptInteraction(){
            var root=new GameObject("Excerpt interaction regression");var camera=root.AddComponent<Camera>();
            try{VerifyExcerptInteraction(camera,root.transform);Debug.Log("RERUN_XR_EXCERPT_INTERACTION_PASS empty-space admission, visible world-size discs, near/far yaw capture and release");UnityEditor.EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        static void VerifyExcerptInteraction(Camera head,Transform parent){
            var host=new GameObject("Actual excerpt point interaction proof");host.transform.SetParent(parent,false);var excerpt=host.AddComponent<StartupArtwork>();
            var model=new GameObject("Sparse source points",typeof(MeshFilter),typeof(MeshRenderer));model.transform.SetParent(host.transform,false);var mesh=new Mesh();
            var points=new[]{new Vector3(-1,-1,1),new Vector3(1,1,3)};mesh.vertices=points;mesh.RecalculateBounds();model.GetComponent<MeshFilter>().sharedMesh=mesh;
            var positions=new Vector3[8];var colors=Enumerable.Repeat(new Color32(255,255,255,255),8).ToArray();var reveal=new Vector2[8];for(int i=0;i<8;i++)positions[i]=points[i/4];
            void Set(string name,object value)=>typeof(StartupArtwork).GetField(name,Private).SetValue(excerpt,value);
            try{
                Set("examplesRoot",model);Set("excerptModel",model.transform);Set("exampleView",head.transform);Set("exampleOpacity",1f);Set("exampleBuild",1f);Set("excerptPointCount",2);Set("positions",positions);Set("pointColors",colors);Set("pointReveal",reveal);
                var empty=new Ray(new Vector3(0,0,2),Vector3.forward);
                Need(!excerpt.Raycast(empty,out _),"empty interior of excerpt bounds stole a UI ray");
                Need(!excerpt.TryNear(empty.origin,head.transform,out _,out _),"empty interior of excerpt bounds became a near-touch surface");
                Need(!excerpt.Pointer(empty,true,head.transform)&&!excerpt.Captured,"empty interior captured an intro grab");excerpt.CancelInteraction();
                var ray=new Ray(new Vector3(-1,-1,0),Vector3.forward);Need(excerpt.Raycast(ray,out var hit)&&Mathf.Abs(hit-1)<.0001f,"visible source disc did not expose its actual hit distance");
                var preview=(PreviewRotation)typeof(StartupArtwork).GetField("interaction",Private).GetValue(excerpt);
                excerpt.UpdateHover(new[]{new ControlHover.Pointer(ray,false,1,.5f)});preview.Advance(1);Need(Mathf.Abs(preview.HoverScale-1.015f)<.00001f,"excerpt eye hover did not consume half strength");
                excerpt.UpdateHover(new[]{new ControlHover.Pointer(ray,false,1,.5f),new ControlHover.Pointer(ray,false,1,1)});preview.Advance(1);Need(Mathf.Abs(preview.HoverScale-1.03f)<.00001f,"excerpt hand hover did not retain full strength");
                excerpt.UpdateHover(Array.Empty<ControlHover.Pointer>());preview.Advance(1);Need(Mathf.Abs(preview.HoverScale-1)<.00001f,"excerpt retained a stale eye/hand hover");
                Need(excerpt.TryNear(points[0],head.transform,out var near,out _),"visible source point did not admit near interaction");
                Need(excerpt.Pointer(near,true,head.transform)&&excerpt.Captured,"near source grab was not captured");excerpt.CancelInteraction();
                Need(excerpt.Pointer(ray,true,head.transform)&&excerpt.Captured,"far source grab was not captured");var moved=ray;moved.origin+=Vector3.right*.2f;
                Need(excerpt.Pointer(moved,true,head.transform)&&excerpt.Captured,"grab lost capture when the ray left source points");
                var rotation=(PreviewRotation)typeof(StartupArtwork).GetField("interaction",Private).GetValue(excerpt);float before=rotation.Yaw;rotation.Advance(.5f);Need(Mathf.Abs(Mathf.DeltaAngle(before,rotation.Yaw))>1,"captured source drag did not change horizontal yaw");excerpt.Pointer(empty,false,head.transform);Need(!excerpt.Captured,"source grab did not release over empty space");
                model.transform.localScale=Vector3.one*3;
                Need(excerpt.Raycast(new Ray(new Vector3(-3+.007f,-3,0),Vector3.forward),out _)&&excerpt.Raycast(new Ray(new Vector3(-3-.007f,-3,0),Vector3.forward),out _),"scaled source lost its world-radius point disc at a bounds edge");
                Need(!excerpt.Raycast(new Ray(new Vector3(-3+.009f,-3,0),Vector3.forward),out _),"point hit radius incorrectly scaled with source geometry");
                Set("exampleBuild",.5f);for(int i=0;i<8;i++)reveal[i]=new Vector2(.9f,0);
                Need(!excerpt.Raycast(new Ray(new Vector3(-3,-3,0),Vector3.forward),out _)&&!excerpt.TryNear(new Vector3(-3,-3,3),head.transform,out _,out _),"unrevealed source points became interactive");
            }finally{Set("examplesRoot",null);Set("excerptModel",null);UnityEngine.Object.DestroyImmediate(host);UnityEngine.Object.DestroyImmediate(mesh);}
        }
        static void VerifySourcePresentationMetadata(){
            var parse=typeof(RecordingPresentationProfile).GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic);
            var source=new string('a',64);var document=new JObject{["schema"]=1,["source_sha256"]=source,["geometry_lifetimes"]=new JArray(new JObject{["path"]="/world/subject",["timeline"]="recording",["start"]="40",["end"]="90"}),["source_facts"]=new JObject{["origin"]="authored proxy"}};
            var profile=(RecordingPresentationProfile)parse.Invoke(null,new object[]{document,source});var lifetime=profile.GeometryLifetimes.Single();
            Need(profile.SourceSha256==source&&lifetime.Contains("recording",40)&&lifetime.Contains("recording",90)&&!lifetime.Contains("recording",39)&&!lifetime.Contains("recording",91)&&!lifetime.Contains("log_time",40),"source-bound geometry lifetimes lost exact inclusive clock ownership");
            var facts=profile.SourceFacts;facts["origin"]="external mutation";Need((string)profile.SourceFacts["origin"]=="authored proxy","source facts can mutate catalogue policy");
            void Reject(JObject value,string expectedSource){bool rejected=false;try{parse.Invoke(null,new object[]{value,expectedSource});}catch(TargetInvocationException error){rejected=error.InnerException is System.IO.InvalidDataException;}Need(rejected,"malformed/cross-source presentation metadata was admitted");}
            Reject(document,new string('b',64));var wrongFacts=(JObject)document.DeepClone();wrongFacts["source_facts"]["binding"]=new JObject{["source_sha256"]=new string('b',64)};Reject(wrongFacts,source);var malformed=(JObject)document.DeepClone();malformed["geometry_lifetimes"][0]["start"]="040";Reject(malformed,source);malformed=(JObject)document.DeepClone();malformed["geometry_lifetimes"][0]["start"]="91";Reject(malformed,source);malformed=(JObject)document.DeepClone();((JArray)malformed["geometry_lifetimes"]).Add(malformed["geometry_lifetimes"][0].DeepClone());Reject(malformed,source);
        }
        static void VerifyCarousel(Camera head,RerunTheme theme,Transform parent){var host=new GameObject("Carousel input proof");host.transform.SetParent(parent,false);var presenter=host.AddComponent<WorkspacePresenter>();presenter.enabled=false;presenter.view=head;presenter.theme=theme;var catalogue=presenter.BundledRecordings.OrderBy(entry=>entry.DisplayOrder).ToArray();Need(catalogue.Select(entry=>entry.Id).SequenceEqual(new[]{"go2-moving","nuscenes","hocap","ur5-hanoi","openneuro-mri","mast3r-slam"}),"menu recording order differs from the authored model gallery");Need(catalogue.All(entry=>entry.ThumbnailResource=="RerunXR/MenuIllustrations/"+entry.Id),"menu preview is not the isolated introductory model");var ui=new GameObject("Carousel menu",typeof(RectTransform));ui.transform.SetParent(parent,false);var menu=ui.AddComponent<ConnectWizard>();menu.Initialize(theme,(_,__)=>Task.CompletedTask);menu.ConfigureBundledExamples(()=>presenter.BundledRecordings,(_,__)=>Task.CompletedTask);menu.ShowNormalHome();Need(menu.GetComponentsInChildren<NarrativeBrushVolume>(true).Length==0,"menu/library/banner must not create decorative swooshes");menu.Place(head.transform);typeof(WorkspacePresenter).GetProperty("ConnectionWizard").GetSetMethod(true).Invoke(presenter,new object[]{menu});var motion=ui.GetComponent<MotionSystem>();motion.SetReducedMotion(true);for(int i=0;i<50;i++)motion.EvaluateAt(i*.05);var input=host.AddComponent<TimelinePointerInput>();input.enabled=false;input.presenter=presenter;
            void Click(string name){Need(menu.TryControlRect(name,out var bounds),"carousel control missing: "+name);var point=menu.transform.TransformPoint(bounds.center);var ray=new Ray(point-menu.transform.forward*.2f,menu.transform.forward);input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);typeof(ConnectWizard).GetMethod("UpdateCarousel",Private).Invoke(menu,new object[]{true});}
            int Index()=>(int)typeof(ConnectWizard).GetField("carouselIndex",Private).GetValue(menu);Click("carousel-right");Need(Index()==1,"right arrow was not selectable through production router");Click("carousel-left");Need(Index()==0,"left arrow was not selectable through production router");Click("carousel-left");Need(Index()==0,"disabled left arrow navigated beyond start");typeof(ConnectWizard).GetMethod("Show",Private).Invoke(menu,new object[]{"pin"});Need(menu.TryControlRect("key-1",out var key)&&menu.TryControlRect("pin-field",out var pinField)&&key.yMax<pinField.yMin,"PIN keypad overlaps its input field");typeof(ConnectWizard).GetMethod("Show",Private).Invoke(menu,new object[]{"manual"});Click("keyboard-mode");Need(menu.TryControlRect("key-/",out _),"symbol keyboard cannot enter an endpoint path");
        }
    }
}
#endif
