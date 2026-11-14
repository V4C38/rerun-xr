using System;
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
            affine[9]=double.NaN;Need(!RerunXR.Presentation.RecordedLabelTarget.TryOrigin(affine,out _),"Nonfinite label position accepted");
            affine[9]="2";Need(!RerunXR.Presentation.RecordedLabelTarget.TryOrigin(affine,out _),"String label position accepted");
            Debug.Log("RECORDED_LABELS_VERIFIED source_lifetime affine workspace_scale invalid_anchors");
        }
    }
}
