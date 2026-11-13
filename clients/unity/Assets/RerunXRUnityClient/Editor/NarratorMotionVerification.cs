#if UNITY_EDITOR
using System;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Checks returned navigation poses, separately from decorative hover and speech bob.</summary>
    public static class NarratorMotionVerification
    {
        static void Need(bool condition,string text){if(!condition)throw new InvalidOperationException("Narrator motion: "+text);}
        public static JObject Verify(Camera camera)
        {
            var report=new JObject();var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;
            const float radius=(NarratorOrbPresenter.MaximumVisualRadius+NarratorOrbPresenter.DecorativeMotionRadius)*1.35f;
            try
            {
                foreach(int fps in new[]{30,72,90})
                {
                    camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                    var placement=new NarratorPlacement();float dt=1f/fps;var last=placement.Resolve(camera,null,Array.Empty<RectTransform>(),radius,false,0);Vector3 lastVelocity=Vector3.zero;float maxSpeed=0,maxAcceleration=0;
                    for(int frame=0;frame<fps*8;frame++)
                    {
                        if(frame==fps*3)camera.transform.SetPositionAndRotation(new Vector3(2,.1f,-1),Quaternion.Euler(0,175,0));
                        var desired=frame<fps*4?new Vector3(-.35f,.18f,1.25f):new Vector3(.32f,-.19f,1.25f);
                        bool held=frame>fps/4&&frame<fps/2;
                        var world=placement.Resolve(camera,desired,Array.Empty<RectTransform>(),radius,held,dt,null,true);
                        var velocity=(world-last)/dt;float acceleration=(velocity-lastVelocity).magnitude/dt;
                        maxSpeed=Mathf.Max(maxSpeed,velocity.magnitude);maxAcceleration=Mathf.Max(maxAcceleration,acceleration);
                        Need(velocity.magnitude<=.651f,"returned pose exceeds speed at "+fps+"Hz");Need(acceleration<=2.53f,"returned pose exceeds acceleration at "+fps+"Hz: "+acceleration);
                        Need(!float.IsNaN(world.x)&&!float.IsNaN(world.y)&&!float.IsNaN(world.z)&&!float.IsInfinity(world.sqrMagnitude),"head turn produced a nonfinite pose");
                        // Head turns/translations may move the orb outside the view; they never transport its body.
                        Need(Vector3.Distance(world,last)<=.651f*dt+.00001f,"head turn added an unbounded navigation jump");
                        Need(!placement.Relocated,"placement teleported");last=world;lastVelocity=velocity;
                    }
                    Need(Vector3.Distance(last,new Vector3(.32f,-.19f,1.25f))<.025f,"exact preferred target was not reached");
                    report[fps+"Hz"]=new JObject{["max_world_navigation_speed"]=maxSpeed,["max_world_pose_acceleration"]=maxAcceleration,["freeze_retarget_head_turn"]=true,["temporary_offscreen_allowed"]=true};
                }
                report["head_independence"]=VerifyHeadIndependence(camera,radius);
                report["calm_nonreading"]=VerifyCalm(camera,radius);
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var blocker=new GameObject("Motion qualification UI",typeof(RectTransform)).GetComponent<RectTransform>();
                try
                {
                    blocker.position=new Vector3(0,0,1.25f);blocker.sizeDelta=new Vector2(.20f,.50f);
                    var route=new NarratorPlacement();var unobstructed=new NarratorPlacement();var desired=new Vector3(.34f,.16f,1.25f);bool crossedUi=false;
                    route.Resolve(camera,null,new[]{blocker},radius,false,0);unobstructed.Resolve(camera,null,Array.Empty<RectTransform>(),radius,false,0);
                    for(int i=0;i<90*12;i++){var position=route.Resolve(camera,desired,new[]{blocker},radius,false,1f/90,null,true);var baseline=unobstructed.Resolve(camera,desired,Array.Empty<RectTransform>(),radius,false,1f/90,null,true);Need(Vector3.Distance(position,baseline)<.00001f,"UI forced a detour or retarget at frame "+i);crossedUi|=blocker.rect.Contains((Vector2)blocker.InverseTransformPoint(position));if(i==90*12-1)Need(Vector3.Distance(position,desired)<.035f,"reading target was not reached while UI overlap was allowed");}
                    Need(crossedUi,"overlap fixture never exercised actual UI crossing");report["ui_overlap_does_not_change_reading_route"]=true;
                    blocker.sizeDelta=new Vector2(20,20);var crowded=new NarratorPlacement();var clear=new NarratorPlacement();
                    for(int i=0;i<180;i++){var world=crowded.Resolve(camera,desired,new[]{blocker},radius,false,1f/90,null,true);var baseline=clear.Resolve(camera,desired,Array.Empty<RectTransform>(),radius,false,1f/90,null,true);Need(Vector3.Distance(world,baseline)<.00001f,"full-screen UI changed the target or navigation pose");Need(!crowded.Relocated,"crowded placement teleported");}
                    report["full_screen_ui_does_not_retarget"]=true;
                }
                finally{UnityEngine.Object.DestroyImmediate(blocker.gameObject);}
                var theme=ScriptableObject.CreateInstance<RerunTheme>();var screenObject=new GameObject("Hero reading lane camera-angle regression",typeof(RectTransform));float savedFov=camera.fieldOfView;
                try{
                    camera.fieldOfView=64;camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);var screen=screenObject.AddComponent<NarrativeScreen>();screen.Initialize(camera,theme);screen.ShowAuthored("example.go2-moving.title","Continue",()=>{},withHero:true);
                    typeof(NarrativeScreen).GetField("copyAge",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).SetValue(screen,2f);screen.SendMessage("LateUpdate");screen.transform.SetPositionAndRotation(new Vector3(0,-.03f,1.25f),Quaternion.identity);screen.transform.localScale=Vector3.one*.001f;
                    var readingAnchors=new System.Collections.Generic.Dictionary<float,Vector3>();
                    foreach(float pitch in new[]{0f,10f,20f}){
                        camera.transform.rotation=Quaternion.Euler(pitch,0,0);
                        foreach(float progress in new[]{0f,.5f,1f}){
                            Need(screen.TryReadingPosition(progress,out var world),"hero has no reading position");if(pitch==0)readingAnchors[progress]=world;else Need(Vector3.Distance(world,readingAnchors[progress])<.00001f,"head turn moved the established reading lane");var local=camera.transform.InverseTransformPoint(world);world=camera.transform.TransformPoint(local*(NarratorPlacement.ProjectionDepth/local.z));
                            var center=camera.WorldToViewportPoint(world);var corner=camera.WorldToViewportPoint(world+(camera.transform.right+camera.transform.up)*radius);float x=Mathf.Abs(corner.x-center.x),y=Mathf.Abs(corner.y-center.y);
                            Need(!float.IsNaN(center.x)&&!float.IsNaN(center.y)&&center.z>camera.nearClipPlane,"reading lane projection is invalid");
                            if(pitch==0)Need(center.x-x>=.06f&&center.x+x<=.94f&&center.y-y>=.08f&&center.y+y<=.92f,"initial hero reading lane does not fit the view");
                        }
                    }report["hero_reading_lane_initial_fit_and_head_turn_stability"]=true;
                }
                finally{camera.fieldOfView=savedFov;UnityEngine.Object.DestroyImmediate(screenObject);UnityEngine.Object.DestroyImmediate(theme);}
                return report;
            }
            finally{camera.transform.SetPositionAndRotation(savedPosition,savedRotation);}
        }
        static JObject VerifyHeadIndependence(Camera camera,float radius)
        {
            foreach(bool frozen in new[]{false,true})foreach(int fps in new[]{30,72,90}){
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);var placement=new NarratorPlacement();
                var initial=placement.Resolve(camera,null,Array.Empty<RectTransform>(),radius,frozen,0);
                for(int frame=0;frame<fps*3;frame++){
                    float t=frame/(float)fps;camera.transform.SetPositionAndRotation(new Vector3(t,.1f*t,-t*.4f),Quaternion.Euler(t*25,t*100,t*5));
                    var point=placement.Resolve(camera,null,Array.Empty<RectTransform>(),radius,frozen,1f/fps);
                    Need(Vector3.Distance(point,initial)<.00001f,"head motion transported idle/frozen world body at "+fps+"Hz");
                }
            }
            return new JObject{["idle_and_frozen_world_pose_stable"]=true,["rates_hz"]=new JArray(30,72,90)};
        }
        static JObject VerifyCalm(Camera camera,float radius)
        {
            camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);var report=new JObject();
            var blocker=new GameObject("Calm motion UI change fixture",typeof(RectTransform)).GetComponent<RectTransform>();blocker.position=new Vector3(-.7f,.45f,1.25f);blocker.sizeDelta=new Vector2(.1f,.1f);
            try
            {
                foreach(int fps in new[]{30,72,90})
                {
                    float dt=1f/fps;var placement=new NarratorPlacement();var initial=placement.Resolve(camera,null,Array.Empty<RectTransform>(),radius,false,0);var last=initial;var previousVelocity=Vector3.zero;float maximumSpeed=0,maximumAcceleration=0;var source=new Vector3(-.3f,.1f,1.25f);var settled=Vector3.zero;
                    for(int frame=0;frame<fps*10;frame++)
                    {
                        var jitter=frame>=fps*6?Vector3.right*(.018f*Mathf.Sin(frame*dt*7)):Vector3.zero;
                        var point=placement.Resolve(camera,source+jitter,Array.Empty<RectTransform>(),radius,false,dt,null,false,frame==0);var velocity=(point-last)/dt;
                        maximumSpeed=Mathf.Max(maximumSpeed,velocity.magnitude);maximumAcceleration=Mathf.Max(maximumAcceleration,(velocity-previousVelocity).magnitude/dt);
                        Need(velocity.magnitude<=NarratorPlacement.CalmMaximumSpeed+.001f,"nonreading travel exceeds calm speed at "+fps+"Hz");Need((velocity-previousVelocity).magnitude/dt<=NarratorPlacement.CalmMaximumAcceleration+.025f,"nonreading retarget exceeds calm acceleration at "+fps+"Hz");
                        Need(!float.IsNaN(point.sqrMagnitude)&&!float.IsInfinity(point.sqrMagnitude)&&!placement.Relocated,"calm nonreading travel produced a nonfinite pose or relocated");if(frame==fps*6)settled=point;last=point;previousVelocity=velocity;
                    }
                    Need(Vector3.Distance(last,settled)<.008f,"small subject jitter restarted a settled flight");
                    var beforeTransient=last;
                    for(int frame=0;frame<fps/5;frame++)last=placement.Resolve(camera,source+Vector3.left*.12f,Array.Empty<RectTransform>(),radius,false,dt);
                    for(int frame=0;frame<fps/5;frame++)last=placement.Resolve(camera,source,Array.Empty<RectTransform>(),radius,false,dt);
                    Need(Vector3.Distance(last,beforeTransient)<.008f,"brief incidental retarget bypassed the dwell");
                    var newFocus=source+Vector3.right*.3f;var beforeExplicit=last;last=placement.Resolve(camera,newFocus,Array.Empty<RectTransform>(),radius,false,dt,null,false,true);
                    Need(Vector3.Distance(last,beforeExplicit)>.000001f&&placement.WorldVelocity.magnitude>.0001f,"a new explicit focus waited for the incidental dwell");
                    for(int frame=0;frame<fps*6;frame++)last=placement.Resolve(camera,newFocus,Array.Empty<RectTransform>(),radius,false,dt);
                    var beforeIdle=last;
                    for(int frame=0;frame<fps*5;frame++){blocker.gameObject.SetActive(frame%17<8);last=placement.Resolve(camera,null,new[]{blocker},radius,false,dt);}
                    Need(Vector3.Distance(last,beforeIdle)<.008f&&Vector3.Distance(last,initial)>.15f,"cue completion or unrelated UI changes summoned an idle return flight");
                    report[fps+"Hz"]=new JObject{["max_speed"]=maximumSpeed,["max_acceleration"]=maximumAcceleration,["jitter_and_transient_retarget_held"]=true,["explicit_focus_immediate"]=true,["sticky_idle_after_cue"]=true};
                }
                blocker.gameObject.SetActive(false);var stationary=new NarratorPlacement();var idle=stationary.Resolve(camera,null,Array.Empty<RectTransform>(),radius,false,0);blocker.position=idle;blocker.sizeDelta=new Vector2(.15f,.15f);
                for(int frame=0;frame<90*4;frame++){blocker.gameObject.SetActive(frame%23<12);var position=stationary.Resolve(camera,null,new[]{blocker},radius,false,1f/90);Need(Vector3.Distance(position,idle)<.00001f&&stationary.WorldVelocity.magnitude<.00001f,"appearing/vanishing UI launched an unwanted idle flight");Need(!stationary.Relocated,"UI appearance teleported the orb");}
                report["new_ui_overlap_keeps_idle_stationary"]=true;return report;
            }
            finally{UnityEngine.Object.DestroyImmediate(blocker.gameObject);}
        }
    }
}
#endif
