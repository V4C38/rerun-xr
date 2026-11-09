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
                    var placement=new NarratorPlacement();float dt=1f/fps;var last=camera.transform.InverseTransformPoint(placement.Resolve(camera,null,Array.Empty<RectTransform>(),radius,false,0));Vector3 lastVelocity=Vector3.zero;float maxSpeed=0,maxAcceleration=0;
                    for(int frame=0;frame<fps*8;frame++)
                    {
                        if(frame==fps*3)camera.transform.SetPositionAndRotation(new Vector3(2,.1f,-1),Quaternion.Euler(0,175,0));
                        var desired=frame<fps*4?new Vector3(-.35f,.18f,1.25f):new Vector3(.32f,-.19f,1.25f);
                        bool held=frame>fps/4&&frame<fps/2;
                        var world=placement.Resolve(camera,camera.transform.TransformPoint(desired),Array.Empty<RectTransform>(),radius,held,dt,null,true);
                        var local=camera.transform.InverseTransformPoint(world);var velocity=(local-last)/dt;float acceleration=(velocity-lastVelocity).magnitude/dt;
                        maxSpeed=Mathf.Max(maxSpeed,velocity.magnitude);maxAcceleration=Mathf.Max(maxAcceleration,acceleration);
                        Need(velocity.magnitude<=.651f,"returned pose exceeds speed at "+fps+"Hz");Need(acceleration<=2.53f,"returned pose exceeds acceleration at "+fps+"Hz: "+acceleration);
                        var viewport=camera.WorldToViewportPoint(world);Need(viewport.z>.6f&&viewport.x>.06f&&viewport.x<.94f&&viewport.y>.08f&&viewport.y<.92f,"orb left view during retarget/head turn");
                        Need(placement.LastPlacementClear,"orb footprint left usable view during head turn");Need(!placement.Relocated,"placement teleported");last=local;lastVelocity=velocity;
                    }
                    Need(Vector3.Distance(last,new Vector3(.32f,-.19f,1.25f))<.025f,"exact preferred target was not reached");
                    report[fps+"Hz"]=new JObject{["max_navigation_speed"]=maxSpeed,["max_returned_pose_acceleration"]=maxAcceleration,["freeze_retarget_head_turn"]=true};
                }
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var blocker=new GameObject("Motion qualification UI",typeof(RectTransform)).GetComponent<RectTransform>();
                try
                {
                    blocker.position=new Vector3(0,0,1.25f);blocker.sizeDelta=new Vector2(.20f,.50f);
                    var route=new NarratorPlacement();var desired=new Vector3(-.42f,-.13f,1.25f);
                    route.Resolve(camera,null,new[]{blocker},radius,false,0);
                    for(int i=0;i<90*12;i++){var position=route.Resolve(camera,desired,new[]{blocker},radius,false,1f/90,null,true);Need(route.LastPlacementClear,"route crossed protected UI at frame "+i);if(i==90*12-1)Need(Vector3.Distance(position,desired)<.035f,"safe route failed to reach other side of UI");}
                    report["protected_ui_detour"]=true;
                    blocker.sizeDelta=new Vector2(20,20);var crowded=new NarratorPlacement();
                    for(int i=0;i<180;i++){var world=crowded.Resolve(camera,null,new[]{blocker},radius,false,1f/90);var v=camera.WorldToViewportPoint(world);Need(v.z>.6f&&v.x>.06f&&v.x<.94f&&v.y>.08f&&v.y<.92f,"crowded fallback disappeared");Need(!crowded.Relocated,"crowded fallback teleported");}
                    Need(!crowded.LastPlacementClear,"full viewport obstruction was misreported clear");report["crowded_view_stays_visible"]=true;
                }
                finally{UnityEngine.Object.DestroyImmediate(blocker.gameObject);}
                var theme=ScriptableObject.CreateInstance<RerunTheme>();var screenObject=new GameObject("Hero reading lane camera-angle regression",typeof(RectTransform));float savedFov=camera.fieldOfView;
                try{
                    camera.fieldOfView=64;camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);var screen=screenObject.AddComponent<NarrativeScreen>();screen.Initialize(camera,theme);screen.ShowAuthored("example.go2-moving.title","Continue",()=>{},withHero:true);
                    typeof(NarrativeScreen).GetField("copyAge",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).SetValue(screen,2f);screen.SendMessage("LateUpdate");screen.transform.SetPositionAndRotation(new Vector3(0,-.03f,1.25f),Quaternion.identity);screen.transform.localScale=Vector3.one*.001f;
                    foreach(float pitch in new[]{0f,10f,20f}){
                        camera.transform.rotation=Quaternion.Euler(pitch,0,0);
                        foreach(float progress in new[]{0f,.5f,1f}){
                            Need(screen.TryReadingPosition(progress,out var world),"hero has no reading position");var local=camera.transform.InverseTransformPoint(world);world=camera.transform.TransformPoint(local*(NarratorPlacement.ProjectionDepth/local.z));
                            var center=camera.WorldToViewportPoint(world);var corner=camera.WorldToViewportPoint(world+(camera.transform.right+camera.transform.up)*radius);float x=Mathf.Abs(corner.x-center.x),y=Mathf.Abs(corner.y-center.y);
                            Need(center.x-x>=.06f&&center.x+x<=.94f&&center.y-y>=.08f&&center.y+y<=.92f,"hero reading orb is outside view at pitch "+pitch+" progress "+progress);
                        }
                    }report["hero_reading_lanes_fit_downward_camera"]=true;
                }
                finally{camera.fieldOfView=savedFov;UnityEngine.Object.DestroyImmediate(screenObject);UnityEngine.Object.DestroyImmediate(theme);}
                return report;
            }
            finally{camera.transform.SetPositionAndRotation(savedPosition,savedRotation);}
        }
    }
}
#endif
