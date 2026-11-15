#if UNITY_EDITOR
using System;using System.Reflection;using System.IO;using Newtonsoft.Json.Linq;using RerunXR.Presentation;using UnityEngine;
namespace RerunXR.Spikes.Editor {
 public static class WristMotionVerification {
  public static void Check(WorkspacePresenter owner,string output){
   var wrist=owner.GetComponent<WristTimeline>();if(wrist?.Panel==null)throw new Exception("Production wrist timeline missing");
   var flags=BindingFlags.NonPublic|BindingFlags.Instance;var follow=typeof(WristTimeline).GetMethod("FollowPose",flags);Vector3 reference=Vector3.zero;
   foreach(int mode in new[]{0,1,2}){
    typeof(WristTimeline).GetField("havePlacement",flags).SetValue(wrist,false);typeof(WristTimeline).GetField("velocity",flags).SetValue(wrist,Vector3.zero);typeof(TimelinePanel).GetProperty("Captured").SetValue(wrist.Panel,mode==2);
    for(int step=0;step<120;step++)follow.Invoke(wrist,new object[]{new Vector3(step*.002f,1+step*.001f,.5f),Quaternion.Euler(0,step*.1f,0),1f/60});
    var result=wrist.Panel.transform.position;if(result.x<.18f)throw new Exception("Wrist timeline stopped following");if(mode==0)reference=result;else if(Vector3.Distance(reference,result)>.000001f)throw new Exception("Wrist following depends on interaction state");
   }
   bool suspended=owner.motion.MenuSuspended;
   try{
    owner.motion.MenuSuspended=true;typeof(TimelinePanel).GetProperty("Captured").SetValue(wrist.Panel,true);
    if(wrist.EligibleForPresentation||wrist.Panel.Interactive)throw new Exception("Menu suspension admitted wrist input");
    typeof(WristTimeline).GetMethod("LateUpdate",flags).Invoke(wrist,null);
    if(wrist.Panel.Captured||wrist.Panel.GetComponent<Canvas>().enabled)throw new Exception("Menu suspension retained wrist capture/rendering");
   }finally{owner.motion.MenuSuspended=suspended;}
   var view=owner.view;
   try{
    owner.view=null;wrist.Panel.GetComponent<Canvas>().enabled=true;typeof(TimelinePanel).GetProperty("Captured").SetValue(wrist.Panel,true);
    typeof(WristTimeline).GetMethod("LateUpdate",flags).Invoke(wrist,null);
    if(wrist.Panel.Captured||wrist.Panel.GetComponent<Canvas>().enabled||wrist.EligibleForPresentation)throw new Exception("Missing view retained wrist rendering/capture");
   }finally{owner.view=view;}
   wrist.HideImmediately();File.WriteAllText(Path.Combine(output,"wrist-follow.json"),new JObject{{"result","passed"},{"continuous_pose_samples",360},{"capture_does_not_freeze",true},{"menu_releases_capture",true},{"missing_view_releases_capture",true},{"hardware_verified",false}}.ToString());
  }
 }
}
#endif
