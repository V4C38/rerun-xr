#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Production gesture and spatial owners, including actual displayed-frame acquisition.</summary>
    public static class RecordingManipulationVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Recording manipulation: "+message);}
        static void Near(Vector3 actual,Vector3 expected,string message)=>Need(Vector3.Distance(actual,expected)<.0001f,message+" actual="+actual+" expected="+expected);
        public static void Run(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        static void Verify()
        {
            var root=new GameObject("Actual content manipulation owners");var theme=ScriptableObject.CreateInstance<RerunTheme>();
            bool savedCapture=PresentationTime.Capturing;double savedSeconds=PresentationTime.CaptureSeconds;float savedDelta=PresentationTime.CaptureFrameDeltaTime;
            PresentationTime.Capturing=true;PresentationTime.CaptureSeconds=0;PresentationTime.CaptureFrameDeltaTime=1f/90;
            try{
                var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;motion.ConfigureChoreography(MotionRole.Workspace);motion.requested=motion.ContentReady=true;motion.SetReducedMotion(true);
                var spatial=motion.EnsureSpatialPresentation();var center=new Vector3(.4f,1.1f,1.7f);var pivot=new Vector3(.12f,-.3f,.08f);spatial.Initialize(center,27,.4f,pivot,2);
                motion.SnapPose(center,Quaternion.Euler(0,27,0),2);Tick();
                var original=root.transform.localToWorldMatrix;var material=new Vector3(.17f,.31f,-.12f);var point=original.MultiplyPoint3x4(material);
                var manip=root.AddComponent<WorkspaceManipulator>();manip.enabled=false;manip.motion=motion;
                // Leave automatic targets ahead of the presented frame. Admission
                // must acquire exactly what was painted, without a single snap.
                spatial.SetPlatformPose(center+new Vector3(.5f,.2f,-.3f),60);spatial.SetContentScale(7);
                manip.ApplyTrackedHands(point,true,point+Vector3.right*.3f,false,false,point);Near(root.transform.position,original.MultiplyPoint3x4(Vector3.zero),"admission directly changed rendered pose");Tick();Near(root.transform.TransformPoint(material),point,"unchanged first sample inherited outstanding request");
                manip.ApplyTrackedHands(point,true,point+Vector3.right*.3f,true,false);Tick();Near(root.transform.TransformPoint(material),point,"second hand joining changed material point");
                // The initiating hand remains still; its partner changes yaw and
                // scale, never the primary material-point translation.
                var partner=point+Quaternion.Euler(0,45,0)*(Vector3.right*.65f);
                manip.ApplyTrackedHands(point,true,partner,true,false);Tick();Near(root.transform.TransformPoint(material),point,"elevated3D point moved under scale+yaw");Need(Mathf.Abs(spatial.ContentOffset.y)>.02f,"full3D scale retained forced-zero vertical offset");Near(spatial.PlatformCenter,center,"content manipulation moved circle");
                var delta=new Vector3(.08f,.12f,-.05f);manip.ApplyTrackedHands(point+delta,true,partner+delta,true,false);Tick();Near(root.transform.TransformPoint(material),point+delta,"XYZ drag lost acquired material point");
                manip.ApplyTrackedHands(point+delta,true,partner+delta,false,false);Tick();Near(root.transform.TransformPoint(material),point+delta,"secondary release changed pivot");manip.Release();Tick();Near(root.transform.TransformPoint(material),point+delta,"release flattened explicit content height");
                var elevated=root.transform.position;spatial.SetSubjectAnchor(new Vector3(float.NaN,0,0),true);Tick();Near(root.transform.position,elevated,"rejected pin command mutated height mode");
                // MotionSystem owns suspension. Capture the full-size spatial
                // frame separately from the menu's intentional visual collapse.
                float frozenScale=spatial.PresentedContentScale;var frozenRotation=root.transform.rotation;var frozen=spatial.ContentOriginForScale(frozenScale,frozenRotation);
                motion.MenuSuspended=true;Tick();Near(spatial.ContentOriginForScale(frozenScale,frozenRotation),frozen,"production suspension changed frozen XYZ frame");
                spatial.SetSubjectAnchor(Vector3.zero,true);Tick();Near(spatial.ContentOriginForScale(frozenScale,frozenRotation),frozen,"live automatic pin changed frozen XYZ pose");
                motion.MenuSuspended=false;Tick();Need(spatial.SubjectPinned,"resuming suspension lost accepted automatic PIN request");Need(Vector3.Distance(spatial.ContentOriginForScale(spatial.PresentedContentScale,root.transform.rotation),frozen)>.01f,"resuming suspension failed to present accepted PIN request");
                // The bounded radial map is continuous, monotonic, reversible,
                // and reaches30cm with a linearly declining slope at60cm input.
                float previous=0;for(int i=0;i<=120;i++){float input=i*.01f;var mapped=WorkspaceManipulator.LaserDisplacement(Vector3.right*input);Need(mapped.magnitude<=.300001f&&mapped.x>=previous-.000001f,"laser response exceededcap or reversed");previous=mapped.x;float u=Mathf.Clamp01(input/.60f);Need(Mathf.Abs(mapped.x-.30f*(2*u-u*u))<.000001f,"laser response differs from approved curve");}
                Near(WorkspaceManipulator.LaserDisplacement(Vector3.zero),Vector3.zero,"laser zero input moved anchor");Near(WorkspaceManipulator.LaserDisplacement(new Vector3(-.6f,0,0)),new Vector3(-.3f,0,0),"laser reversal is asymmetric");
                var report=new JObject{["result"]="passed",["production_direct_gesture_entrypoints"]=true,["mid_settle_acquires_rendered_pose"]=true,["full_xyz_material_pivot"]=true,["primary_hand_anchor_survives_join_scale_yaw_release"]=true,["automatic_circle_unchanged"]=true,["invalid_pin_and_frozen_height_transactional"]=true,["laser_radial_cap_m"]=.30,["laser_input_knee_m"]=.60,["hardware_verified"]=false};
                string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"recording-manipulation");Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());Debug.Log("RERUN_XR_RECORDING_MANIPULATION_PASS");
                void Tick(){PresentationTime.CaptureSeconds+=1d/90;motion.EvaluateAt(PresentationTime.CaptureSeconds);}
            }finally{PresentationTime.Capturing=savedCapture;PresentationTime.CaptureSeconds=savedSeconds;PresentationTime.CaptureFrameDeltaTime=savedDelta;UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
