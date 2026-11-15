#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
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
                var story=new GameObject("Narration proof",typeof(RectTransform));story.transform.SetParent(root.transform,false);var screen=story.AddComponent<NarrativeScreen>();screen.Initialize(head,theme);var hero=root.AddComponent<ExampleHero>();hero.Initialize(screen,theme);
                foreach(var id in new[]{"go2-moving","arkit-scenes","urdf","dicom-mri","arkit-scenes","go2-moving"}){var profile=ExampleIntroduction.For(id);screen.Show(profile.Title,"Continue",()=>{},withHero:true);hero.Show(profile);Need(hero.GetComponentsInChildren<MeshRenderer>().Length>0,id+" has no hero");Need(hero.GetComponentsInChildren<FeatureAnnotation>().Length==profile.Features.Count,id+" retained another example's features");var model=hero.GetComponentsInChildren<MeshFilter>().First().sharedMesh;Need(model.bounds.size.sqrMagnitude>0,id+" has empty model bounds");}
                bool failed=false;try{ExampleIntroduction.For("missing-example");}catch(ArgumentException){failed=true;}Need(failed,"unknown bundled example silently selected a hero");
                var placement=new AnnotationPlacement();head.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);var initial=new Vector3(0,0,1.25f);Need(placement.Resolve(head,initial,new Vector2(.2f,.1f),.02f)==initial,"initial annotation moved");head.transform.rotation=Quaternion.Euler(0,20,15);Need(Vector3.Distance(placement.Resolve(head,initial,new Vector2(.2f,.1f),.02f),initial)<.00001f,"annotation followed the camera inside the viewport");Need(Mathf.Abs(Vector3.Dot(AnnotationPlacement.Facing(head,initial)*Vector3.up,Vector3.up)-1)<.001f,"annotation rolled with the head");head.transform.rotation=Quaternion.identity;var moved=initial+Vector3.right*.2f;for(int frame=0;frame<60;frame++)placement.Resolve(head,moved,new Vector2(.2f,.1f),1f/60);Need(Vector3.Distance(placement.Resolve(head,moved,new Vector2(.2f,.1f),1f/60),moved)<.01f,"annotation failed to follow moving target");
                var target=new Vector3(0,0,1);var node=new GameObject("Moving annotation proof");node.transform.SetParent(root.transform,false);var annotation=node.AddComponent<FeatureAnnotation>();annotation.Initialize(head,theme,"Target",null,()=>target,.02f,()=>Vector3.right*.1f);annotation.Show();annotation.Advance(2);annotation.Hide();target+=Vector3.right*.2f;annotation.Advance(.1f);var leader=annotation.GetComponentsInChildren<LineRenderer>().Single(line=>line.positionCount==2);Need(Vector3.Distance(leader.GetPosition(0),target)<.00001f,"exit detached the leader from its moving target");
                annotation.gameObject.SetActive(false);typeof(FeatureAnnotation).GetMethod("OnDisable",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(annotation,null); // This suite runs outside Play Mode; invoke the lifecycle callback explicitly.
                Need(annotation.GetComponentsInChildren<LineRenderer>(true).All(line=>!line.enabled)&&!annotation.GetComponentInChildren<Canvas>(true).enabled,"disabled annotation retained world-space graphics");
                foreach(var brush in screen.GetComponentsInChildren<NarrativeBrushVolume>()){
                    var materials=brush.GetComponentInChildren<MeshRenderer>().sharedMaterials;var refraction=materials.Single(material=>material.shader.name=="RerunXR/NarrativeInk");
                    Need(refraction.HasProperty("_Seed")&&refraction.HasProperty("_TimeProgress")&&refraction.GetFloat("_TimeProgress")==1,"refraction stroke field is not bound as material properties");
                    Need(refraction.GetFloat("_Seed")==brush.Material.GetFloat("_Seed")&&refraction.renderQueue<brush.Material.renderQueue,"background refraction differs from its colored stroke or draws in front of it");
                }
                VerifyCarousel(head,theme,root.transform);
                Debug.Log("RERUN_XR_EXAMPLE_PRESENTATION_PASS unique heroes, explicit profiles, stationary labels, no roll, live exit anchors and routed carousel");
            }finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        static void VerifyCarousel(Camera head,RerunTheme theme,Transform parent){var host=new GameObject("Carousel input proof");host.transform.SetParent(parent,false);var presenter=host.AddComponent<WorkspacePresenter>();presenter.enabled=false;presenter.view=head;presenter.theme=theme;var ui=new GameObject("Carousel menu",typeof(RectTransform));ui.transform.SetParent(parent,false);var menu=ui.AddComponent<ConnectWizard>();menu.Initialize(theme,(_,__)=>Task.CompletedTask);menu.ConfigureBundledExamples(()=>presenter.BundledRecordings,(_,__)=>Task.CompletedTask);menu.ShowNormalHome();menu.Place(head.transform);typeof(WorkspacePresenter).GetProperty("ConnectionWizard").GetSetMethod(true).Invoke(presenter,new object[]{menu});var motion=ui.GetComponent<MotionSystem>();motion.SetReducedMotion(true);for(int i=0;i<50;i++)motion.EvaluateAt(i*.05);var input=host.AddComponent<TimelinePointerInput>();input.enabled=false;input.presenter=presenter;
            void Click(string name){Need(menu.TryControlRect(name,out var bounds),"carousel control missing");var point=menu.transform.TransformPoint(bounds.center);var ray=new Ray(point-menu.transform.forward*.2f,menu.transform.forward);input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);typeof(ConnectWizard).GetMethod("UpdateCarousel",Private).Invoke(menu,new object[]{true});}
            int Index()=>(int)typeof(ConnectWizard).GetField("carouselIndex",Private).GetValue(menu);Click("carousel-right");Need(Index()==1,"right arrow was not selectable through production router");Click("carousel-left");Need(Index()==0,"left arrow was not selectable through production router");Click("carousel-left");Need(Index()==0,"disabled left arrow navigated beyond start");typeof(ConnectWizard).GetMethod("Show",Private).Invoke(menu,new object[]{"pin"});Need(menu.TryControlRect("key-1",out var key)&&menu.TryControlRect("pin-field",out var pinField)&&key.yMax<pinField.yMin,"PIN keypad overlaps its input field");typeof(ConnectWizard).GetMethod("Show",Private).Invoke(menu,new object[]{"manual"});Click("keyboard-mode");Need(menu.TryControlRect("key-/",out _),"symbol keyboard cannot enter an endpoint path");
        }
    }
}
#endif
