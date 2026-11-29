#if UNITY_EDITOR
using System;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Observed world poses: bounded speed/acceleration, render-time invariance, sticky manual placement and camera independence.</summary>
    public static class NarratorMotionVerification
    {
        static void Need(bool condition,string text){if(!condition)throw new InvalidOperationException("Narrator motion: "+text);}
        public static JObject Verify(Camera camera)
        {
            var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;var report=new JObject();
            try{foreach(int fps in new[]{30,72,90}){
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);float dt=1f/fps;
                var placement=new NarratorPlacement();var initial=placement.Resolve(camera,null,0);
                for(int frame=0;frame<fps*2;frame++){camera.transform.SetPositionAndRotation(new Vector3(frame*dt,.2f*Mathf.Sin(frame*dt),-.2f),Quaternion.Euler(frame*dt*40,frame*dt*80,frame*dt*15));Need(Vector3.Distance(initial,placement.Resolve(camera,null,dt))<.00001f,"head translation/yaw/pitch transported idle sphere");}
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var target=new Vector3(.15f,.1f,1.2f);var last=initial;float maximumSpeed=0,maximumAcceleration=0;var previousVelocity=placement.TravelVelocity;
                void Observe(Vector3 point){float speed=placement.TravelVelocity.magnitude,acceleration=(placement.TravelVelocity-previousVelocity).magnitude/dt;maximumSpeed=Mathf.Max(maximumSpeed,speed);maximumAcceleration=Mathf.Max(maximumAcceleration,acceleration);Need(speed<=NarratorPlacement.CalmMaximumSpeed+.0001f,"world travel exceeds speed bound");Need(acceleration<=NarratorPlacement.CalmMaximumAcceleration+.001f,"world travel exceeds acceleration bound");Need(Vector3.Distance(last,point)<=NarratorPlacement.CalmMaximumSpeed*dt+.00001f,"world position jumped between integrated frames");last=point;previousVelocity=placement.TravelVelocity;}
                for(int frame=0;frame<fps*10;frame++)Observe(placement.Resolve(camera,target,dt,true,1));
                Need(Vector3.Distance(last,target)<.001f,"sphere never arrived at explicit world target");
                for(int frame=0;frame<fps*2;frame++){
                    var anchor=target+new Vector3(frame*dt*.2f,Mathf.Sin(frame*dt)*.08f,0);var before=last;var velocity=placement.TravelVelocity;
                    for(int render=0;render<3;render++)Need(Vector3.Distance(placement.Recompose(anchor,true,1),before)<.000001f&&placement.TravelVelocity==velocity,"BeforeRender wrote position or reset velocity");
                    Observe(placement.Resolve(camera,anchor,dt,true,1));
                }
                var beforeJump=last;placement.Recompose(target+Vector3.right*100,true,2);Need(placement.Recompose(target,true,3)==beforeJump,"semantic target change snapped the sphere");Observe(placement.Resolve(camera,target,dt,true,3));
                placement.BeginManualPlacement();var manual=new Vector3(-.3f,.2f,1.4f);placement.MoveManualPlacement(manual);placement.EndManualPlacement();
                for(int frame=0;frame<fps*10;frame++)Observe(placement.Resolve(camera,target,dt,true,3));
                Need(Vector3.Distance(last,manual)<.0001f,"manual world placement never settled");
                for(int frame=0;frame<fps;frame++){camera.transform.SetPositionAndRotation(Vector3.right*frame*dt,Quaternion.Euler(30,frame*dt*90,15));Need(Vector3.Distance(placement.Resolve(camera,target+Vector3.right*frame,dt,true,4),manual)<.0001f,"head/new focus stole released manual world placement");}
                report[fps+"Hz"]=new JObject{["maximum_travel_speed"]=maximumSpeed,["maximum_travel_acceleration"]=maximumAcceleration,["render_callbacks_do_not_write_pose"]=true,["manual_world_placement_persists"]=true,["head_translation_yaw_pitch_independent"]=true};
            }
            VerifyLabelAttachment(camera);report["labels_follow_presented_frame_without_filter"]=true;return report;
            }finally{camera.transform.SetPositionAndRotation(savedPosition,savedRotation);}
        }
        public static void VerifyLabelAttachment(Camera camera)
        {
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var frame=new GameObject("Live label attachment target");var node=new GameObject("Actual attached annotation");node.transform.SetParent(frame.transform,false);
            try{
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);frame.transform.position=Vector3.forward*1.25f;
                var label=node.AddComponent<FeatureAnnotation>();label.NarrateOnPresentation=false;label.Initialize(camera,theme,"Attached target","",()=>frame.transform.position,.06f,()=>Vector3.right*.2f);label.OutlineRectangle(frame.transform,new Rect(-.05f,-.05f,.1f,.1f));label.Show();label.Advance(2);
                var local=frame.transform.InverseTransformPoint(label.LabelRect.position);
                frame.transform.SetPositionAndRotation(new Vector3(.8f,.3f,1.4f),Quaternion.Euler(0,40,0));frame.transform.localScale=Vector3.one*1.5f;label.Advance(0);
                // LabelRect includes readable local bounds; compare its plate origin to avoid facing-dependent text pivot changes.
                var plate=label.LabelRect.parent;
                var first=plate.position;var shift=new Vector3(.4f,-.1f,.2f);frame.transform.position+=shift;label.Advance(0);Need(Vector3.Distance(plate.position-first,shift)<.00001f,"annotation translation lagged its object");
                first=plate.position;camera.transform.SetPositionAndRotation(Vector3.left*.3f,Quaternion.Euler(0,35,10));label.Advance(0);Need(Vector3.Distance(first,plate.position)<.00001f,"head motion dragged attached label");
            }finally{UnityEngine.Object.DestroyImmediate(frame);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
