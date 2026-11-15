#if UNITY_EDITOR
using System;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Observed poses: bounded travel, exact attachment, sticky manual placement and camera independence.</summary>
    public static class NarratorMotionVerification
    {
        static void Need(bool condition,string text){if(!condition)throw new InvalidOperationException("Narrator motion: "+text);}
        public static JObject Verify(Camera camera)
        {
            var savedPosition=camera.transform.position;var savedRotation=camera.transform.rotation;var report=new JObject();
            try{foreach(int fps in new[]{30,72,90}){
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);float dt=1f/fps;
                var placement=new NarratorPlacement();var initial=placement.Resolve(camera,null,0);
                for(int frame=0;frame<fps;frame++){camera.transform.SetPositionAndRotation(new Vector3(frame*dt,0,0),Quaternion.Euler(0,frame*dt*80,0));Need(Vector3.Distance(initial,placement.Resolve(camera,null,dt))<.00001f,"head movement transported idle sphere");}
                camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                var target=new Vector3(.15f,.1f,1.2f);var last=initial;float maximumSpeed=0;
                for(int frame=0;frame<fps*10;frame++){var position=placement.Resolve(camera,target,dt,true,1);float speed=Vector3.Distance(position,last)/dt;maximumSpeed=Mathf.Max(speed,maximumSpeed);Need(speed<=.651f,"new-target travel exceeds reading speed");last=position;}
                Need(Vector3.Distance(last,target)<.001f,"sphere never arrived at target");
                var priorAnchor=target;var offset=last-target;
                for(int frame=0;frame<fps*2;frame++){
                    var anchor=target+new Vector3(frame*dt*.8f,Mathf.Sin(frame*dt)*.2f,0);var point=placement.Recompose(anchor,true,1);
                    Need(Vector3.Distance(point-anchor,offset)<.00003f,"moving anchor lost its attached sphere/rubberbanded");
                    Need(Vector3.Distance(point-last,anchor-priorAnchor)<.00003f,"presented target delta not inherited before render");last=point;priorAnchor=anchor;
                }
                placement.BeginManualPlacement();var manual=new Vector3(-1,.4f,1.8f);placement.MoveManualPlacement(manual);placement.EndManualPlacement();
                var firstManual=placement.Resolve(camera,target,dt,true,1);Need(Vector3.Distance(firstManual,last)<Vector3.Distance(manual,last),"manual drag snapped without presentation smoothing");
                for(int frame=0;frame<fps;frame++)placement.Resolve(camera,target,dt,true,1);
                for(int frame=0;frame<fps;frame++)Need(Vector3.Distance(placement.Resolve(camera,target+Vector3.right*frame,dt,true,1),manual)<.00001f,"released manual sphere followed old target");
                var resumed=placement.Resolve(camera,target,dt,true,2);Need(Vector3.Distance(resumed,manual)<.00001f,"new voice target stole persistent manual placement");
                report[fps+"Hz"]=new JObject{["maximum_travel_speed"]=maximumSpeed,["live_anchor_delta_inherited"]=true,["manual_placement_persists_across_new_targets"]=true,["head_independent"]=true};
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
