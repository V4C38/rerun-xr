#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using RerunXR.Presentation;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;

namespace RerunXR.Spikes.Editor
{
    public static class HandRetargetVerification
    {
        const string Id = "RerunXR Retarget Verification";
        static readonly XRHandJoint[] joints = new XRHandJoint[XRHandJointID.EndMarker.ToIndex()];
        static Pose rootPose;
        static Handedness trackingSide;

        public sealed class Provider : XRHandSubsystemProvider
        {
            public override void Start() { }
            public override void Stop() { }
            public override void Destroy() { }
            public override void GetHandLayout(NativeArray<bool> layout)
            {
                for (int i = 0; i < layout.Length; i++) layout[i] = true;
            }
            public override XRHandSubsystem.UpdateSuccessFlags TryUpdateHands(
                XRHandSubsystem.UpdateType type, ref Pose leftRoot, NativeArray<XRHandJoint> left,
                ref Pose rightRoot, NativeArray<XRHandJoint> right)
            {
                if (trackingSide == Handedness.Left)
                {
                    leftRoot = rootPose;
                    for (int i = 0; i < joints.Length; i++) left[i] = joints[i];
                    return XRHandSubsystem.UpdateSuccessFlags.LeftHandRootPose |
                           XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints;
                }
                rightRoot = rootPose;
                for (int i = 0; i < joints.Length; i++) right[i] = joints[i];
                return XRHandSubsystem.UpdateSuccessFlags.RightHandRootPose |
                       XRHandSubsystem.UpdateSuccessFlags.RightHandJoints;
            }
        }

        public static Vector3[] ReadRestPose(Handedness side)
        {
            var asset = Resources.Load<TextAsset>("XRHands/AnatomicalHand");
            if (asset == null) throw new InvalidOperationException("The anatomical hand asset is missing.");
            using var reader = new BinaryReader(new MemoryStream(asset.bytes));
            if (reader.ReadUInt32() != 0x31304852)
                throw new InvalidOperationException("Unexpected anatomical hand asset format.");
            reader.ReadInt32(); reader.ReadInt32();
            if (reader.ReadInt32() != 16) throw new InvalidOperationException("Unexpected anatomical bone count.");
            var boneJoints = new[]
            {
                XRHandJointID.Wrist,
                XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
                XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal,
                XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal,
                XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
                XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal
            };
            var rest = new Vector3[joints.Length];
            Vector3 ReadPosition() => new Vector3(reader.ReadSingle() * (side == Handedness.Left ? -1 : 1),
                reader.ReadSingle(), reader.ReadSingle());
            foreach (var joint in boneJoints)
            {
                var start = ReadPosition();
                var end = ReadPosition();
                rest[joint.ToIndex()] = start;
                if (joint != XRHandJointID.Wrist) rest[(joint + 1).ToIndex()] = end;
            }
            var wrist = rest[XRHandJointID.Wrist.ToIndex()];
            rest[XRHandJointID.Palm.ToIndex()] = (rest[XRHandJointID.IndexProximal.ToIndex()] +
                rest[XRHandJointID.LittleProximal.ToIndex()] + wrist) / 3;
            foreach (var finger in new[] { XRHandFingerID.Index, XRHandFingerID.Middle, XRHandFingerID.Ring, XRHandFingerID.Little })
            {
                var metacarpal = finger.GetFrontJointID();
                rest[metacarpal.ToIndex()] = Vector3.Lerp(wrist, rest[(metacarpal + 1).ToIndex()], .35f);
            }
            return rest;
        }

        static readonly XRHandJointID[] RigJoints = {
            XRHandJointID.Wrist,
            XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
            XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal,
            XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal,
            XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
            XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal };
        static readonly int[] Parent = { -1,0,1,2,0,4,5,0,7,8,0,10,11,0,13,14 };
        static void Need(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        static bool Finite(Vector3 point) => !float.IsNaN(point.x) && !float.IsNaN(point.y) && !float.IsNaN(point.z) &&
            !float.IsInfinity(point.x) && !float.IsInfinity(point.y) && !float.IsInfinity(point.z);

        public static void Run()
        {
            var systems = new List<XRHandSubsystem>(); SubsystemManager.GetSubsystems(systems);
            Need(!systems.Any(system => system.running), "A hand provider is already running.");
            var descriptors = new List<XRHandSubsystemDescriptor>(); SubsystemManager.GetSubsystemDescriptors(descriptors);
            var descriptor = descriptors.Find(item => item.id == Id);
            if (descriptor == null) {
                XRHandSubsystemDescriptor.Register(new XRHandSubsystemDescriptor.Cinfo { id = Id, providerType = typeof(Provider) });
                SubsystemManager.GetSubsystemDescriptors(descriptors); descriptor = descriptors.Find(item => item.id == Id);
            }
            var subsystem = descriptor.Create(); var root = new GameObject("Hand retarget test", typeof(Camera));
            var renderer = root.AddComponent<TrackedHandPresentation>(); var baked = new Mesh();
            int articulatedSamples = 0, malformedSamples = 0; float largestRotationStep = 0, largestVertexStep = 0, rigidError = 0;
            try {
                renderer.Bind(root.GetComponent<Camera>()); subsystem.Start(); double clock = 1;
                foreach (var side in new[] { Handedness.Left, Handedness.Right }) {
                    trackingSide = side; var rig = renderer.SetVerificationPose(side, true); var skin = rig.GetComponentInChildren<SkinnedMeshRenderer>();
                    var rest = ReadRestPose(side); var restRotations = RigJoints.Select(id => rig.Find(id.ToString()).localRotation).ToArray();
                    var rests = RigJoints.Select(id => rest[id.ToIndex()]).ToArray();
                    var sourceLengths = RigJoints.Select((id, bone) => bone == 0 ? Vector3.Distance(rests[0],(rests[1]+rests[7])*.5f) : Vector3.Distance(rest[id.ToIndex()],rest[(id+1).ToIndex()])).ToArray();
                    var rotations = Enumerable.Repeat(Quaternion.identity, joints.Length).ToArray();
                    var positions = (Vector3[])rest.Clone();
                    XRHand Hand() => side == Handedness.Left ? subsystem.leftHand : subsystem.rightHand;
                    bool Publish(double advance, XRHandJointID? missing = null, bool fresh = true) {
                        clock += advance;
                        for (int id=(int)XRHandJointID.Wrist; id<(int)XRHandJointID.EndMarker; id++) {
                            var joint=(XRHandJointID)id; var pose=new Pose(positions[joint.ToIndex()],rotations[joint.ToIndex()]);
                            joints[joint.ToIndex()] = XRHandProviderUtility.CreateJoint(side,missing==joint?XRHandJointTrackingState.None:XRHandJointTrackingState.Pose,joint,pose,.008f);
                            if(joint==XRHandJointID.Wrist)rootPose=pose;
                        }
                        subsystem.TryUpdateHands(XRHandSubsystem.UpdateType.Dynamic);
                        return renderer.ApplyVerificationSample(Hand(),clock,fresh);
                    }
                    Vector3[] Bake() {
                        skin.BakeMesh(baked); var points=baked.vertices.Select(skin.transform.TransformPoint).ToArray();
                        Need(points.All(Finite),side+" baked nonfinite vertices");
                        var worldWrist=rig.parent!=null?rig.parent.TransformPoint(positions[XRHandJointID.Wrist.ToIndex()]):positions[XRHandJointID.Wrist.ToIndex()];
                        Need(points.All(point=>Vector3.Distance(point,worldWrist)<.65f),side+" exploded mesh bounds"); return points;
                    }
                    void Neutral() { positions=(Vector3[])rest.Clone(); rotations=Enumerable.Repeat(Quaternion.identity,joints.Length).ToArray(); }
                    void Articulate(float curl,float spread,Quaternion turn) {
                        Neutral(); var wrist=rest[XRHandJointID.Wrist.ToIndex()];
                        for(int id=(int)XRHandJointID.Wrist;id<(int)XRHandJointID.EndMarker;id++) { var joint=(XRHandJointID)id; positions[joint.ToIndex()]=wrist+turn*(rest[joint.ToIndex()]-wrist);rotations[joint.ToIndex()]=turn; }
                        var targetRotations=new Quaternion[RigJoints.Length];targetRotations[0]=turn*restRotations[0];
                        for(int bone=1;bone<RigJoints.Length;bone++) {
                            int parent=Parent[bone]; var id=RigJoints[bone];
                            float bend=curl*((bone-1)%3==2?.6f:1);
                            float splay=parent==0?spread*(bone==1?-1:bone==7?1:bone==10?.5f:0):0;
                            targetRotations[bone]=targetRotations[parent]*Quaternion.Inverse(restRotations[parent])*restRotations[bone]*Quaternion.Euler(bend,splay,0);
                            if(parent!=0)positions[id.ToIndex()]=positions[RigJoints[parent].ToIndex()]+targetRotations[parent]*Vector3.forward*sourceLengths[parent];
                            positions[(id+1).ToIndex()]=positions[id.ToIndex()]+targetRotations[bone]*Vector3.forward*sourceLengths[bone];
                            rotations[id.ToIndex()]=targetRotations[bone]*Quaternion.Inverse(restRotations[bone]);
                        }
                    }
                    skin.BakeMesh(baked);var bindVertices=baked.vertices.Select(skin.transform.TransformPoint).ToArray();
                    var wristRest=rest[XRHandJointID.Wrist.ToIndex()];var wristForward=((rests[1]+rests[7])*.5f-wristRest).normalized;
                    Need(Mathf.Abs(bindVertices.Min(point=>Vector3.Dot(point-wristRest,wristForward))+.06f)<.002f,side+" 60mm cuff changed");
                    // Validate the generated closed cuff after positional welding;
                    // imported UV seams intentionally keep split shading vertices.
                    var cuffMesh=skin.sharedMesh;var vertexPoints=cuffMesh.vertices;var weld=new Dictionary<Vector3,int>();var welded=new int[vertexPoints.Length];
                    for(int i=0;i<vertexPoints.Length;i++){var v=vertexPoints[i];var key=new Vector3(Mathf.Round(v.x*100000),Mathf.Round(v.y*100000),Mathf.Round(v.z*100000));if(!weld.TryGetValue(key,out var id)){id=weld.Count;weld[key]=id;}welded[i]=id;}
                    var topology=new Dictionary<(int,int),int>();var meshTriangles=cuffMesh.triangles;
                    for(int i=0;i<meshTriangles.Length;i+=3)for(int e=0;e<3;e++){int a=welded[meshTriangles[i+e]],b=welded[meshTriangles[i+(e+1)%3]];if(a==b)continue;var key=a<b?(a,b):(b,a);topology[key]=topology.TryGetValue(key,out var count)?count+1:1;}
                    Need(topology.Values.All(count=>count==2),side+" cuff introduced a hole or nonmanifold edge");
                    Need(cuffMesh.normals.All(n=>Finite(n)&&Mathf.Abs(n.magnitude-1)<.001f),side+" cuff normals are not smooth finite unit vectors");
                    Need(vertexPoints.All(v=>Vector3.Dot(v-wristRest,wristForward)>=-.06001f),side+" cuff exceeds 60mm termination");
                    for(int row=1;row<=16;row++){float depth=.02f-.08f*row/16;Need(vertexPoints.Any(v=>Mathf.Abs(Vector3.Dot(v-wristRest,wristForward)-depth)<.00001f),side+" missing regularly tessellated cuff row "+row);}
                    Neutral();Need(!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&Publish(.02),side+" validated five-sample shape calibration failed");
                    var neutralVertices=Bake();Need(neutralVertices.Zip(bindVertices,(a,b)=>Vector3.Distance(a,b)).Max()<.002f,side+" calibration changed bind skin");
                    var scales=skin.bones.Select(bone=>bone.localScale).ToArray();
                    var turn=Quaternion.Euler(23,47,-18);Articulate(0,0,turn);Need(Publish(1),side+" rigid pose rejected");
                    var rotated=Bake();rigidError=Mathf.Max(rigidError,rotated.Select((point,i)=>Vector3.Distance(point,wristRest+turn*(neutralVertices[i]-wristRest))).Max());
                    Need(rigidError<.002f,side+" rest rigid rotation is not equivariant");
                    Articulate(0,0,Quaternion.identity);Need(Publish(1),"Return to neutral failed");
                    var previous=Bake();var previousBones=skin.bones.Select(bone=>bone.localRotation).ToArray();
                    var triangles=skin.sharedMesh.triangles;
                    for(int degrees=1;degrees<=110;degrees++) {
                        Articulate(degrees,0,Quaternion.identity);Need(Publish(1.0/90),side+" plausible curl rejected at "+degrees);var points=Bake();articulatedSamples++;
                        for(int bone=0;bone<skin.bones.Length;bone++) {
                            float step=Quaternion.Angle(previousBones[bone],skin.bones[bone].localRotation);largestRotationStep=Mathf.Max(largestRotationStep,step);
                            Need(step<12,side+" roll discontinuity at curl "+degrees+": "+step);Need((skin.bones[bone].localScale-scales[bone]).sqrMagnitude<1e-10f,side+" proportions changed during curl");
                            previousBones[bone]=skin.bones[bone].localRotation;
                        }
                        float vertexStep=points.Select((point,i)=>Vector3.Distance(point,previous[i])).Max();largestVertexStep=Mathf.Max(largestVertexStep,vertexStep);
                        Need(vertexStep<.012f,side+" mesh snapped through flexion at "+degrees);
                        for(int t=0;t<triangles.Length;t+=3) {
                            int a=triangles[t],b=triangles[t+1],c=triangles[t+2];var before=Vector3.Cross(previous[b]-previous[a],previous[c]-previous[a]);var after=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                            // Discard already degenerate triangles; a continuous one-degree motion must not turn a
                            // substantial surface inside out. This compares consecutive poses, not fixed world normals.
                            if(before.sqrMagnitude>1e-16f&&after.sqrMagnitude>1e-16f)Need(Vector3.Dot(before.normalized,after.normalized)>-.5f,side+" abrupt triangle inversion at "+degrees);
                        }
                        previous=points;
                    }
                    Articulate(90,15,Quaternion.identity);Need(Publish(1),"Spread fist rejected");var fist=Bake();
                    foreach(var rotation in new[]{Quaternion.Euler(90,0,0),Quaternion.Euler(-38,122,71),Quaternion.Euler(0,180,0)}) {
                        Articulate(90,15,rotation);Need(Publish(1),"Rotated articulated pose rejected");var points=Bake();
                        rigidError=Mathf.Max(rigidError,points.Select((point,i)=>Vector3.Distance(point,wristRest+rotation*(fist[i]-wristRest))).Max());
                        Need(rigidError<.002f,side+" articulated rotation changed the hand shape");
                    }
                    Articulate(35,-18,Quaternion.identity);Need(Publish(1),"Spread pose rejected");Bake();
                    // Missing, corrupt and stale finger data retain one complete visual pose briefly, then fade.
                    var heldPositions=skin.bones.Select(bone=>bone.localPosition).ToArray();
                    string sideKey=side==Handedness.Left?"left":"right";var shapeBefore=(int)renderer.AlignmentDiagnostics()[sideKey]["calibration_samples"];
                    var savedTip=positions[XRHandJointID.ThumbTip.ToIndex()];var distal=positions[XRHandJointID.ThumbDistal.ToIndex()];
                    var lateReference=skin.bones[14].localRotation*Quaternion.Inverse(restRotations[14])*restRotations[15];
                    positions[XRHandJointID.ThumbTip.ToIndex()]=distal-lateReference*Vector3.forward*Vector3.Distance(savedTip,distal);
                    var shapeScales=skin.bones.Select(bone=>bone.localScale).ToArray();
                    Need(Publish(.01),"late orientation rejection lost bounded previous pose");
                    Need((int)renderer.AlignmentDiagnostics()[sideKey]["calibration_samples"]==shapeBefore&&skin.bones.Select((bone,i)=>(bone.localScale-shapeScales[i]).sqrMagnitude).All(error=>error<1e-10f)&&skin.bones.Select((bone,i)=>(bone.localPosition-heldPositions[i]).sqrMagnitude).All(error=>error<1e-10f),"late orientation rejection partially mutated calibration or shape");
                    positions[XRHandJointID.ThumbTip.ToIndex()]=savedTip;
                    Need(Publish(.05,XRHandJointID.IndexIntermediate)&&renderer.VerificationOpacity(side)==1,"Missing finger did not retain its valid pose for 100ms");malformedSamples++;
                    Need(skin.bones.Select((bone,i)=>(bone.localPosition-heldPositions[i]).sqrMagnitude).All(error=>error<1e-10f),"Invalid finger partially mutated the rig");
                    Need((int)renderer.AlignmentDiagnostics()[sideKey]["calibration_samples"]==shapeBefore,"Rejected sample mutated rolling calibration");
                    Need(Publish(.10,XRHandJointID.IndexIntermediate)&&renderer.VerificationOpacity(side)>0&&renderer.VerificationOpacity(side)<1,"Missing finger did not fade after 100ms");
                    Need(!Publish(.06,XRHandJointID.IndexIntermediate),"Missing finger remained visible indefinitely");
                    Need(Publish(.02),"Valid hand did not recover after missing finger");
                    positions[XRHandJointID.IndexIntermediate.ToIndex()]=new Vector3(float.NaN,0,0);Need(Publish(.02),"Corrupt finger did not preserve bounded visual fallback");malformedSamples++;Bake();
                    Articulate(35,-18,Quaternion.identity);Need(Publish(.02),"Finite data failed to recover");
                    Need(Publish(.05,fresh:false)&&!Publish(.16,fresh:false),"Unchanged stale provider data kept a hand alive");malformedSamples++;
                    positions[XRHandJointID.Wrist.ToIndex()]=new Vector3(float.NaN,0,0);Need(!Publish(.001)&&renderer.VerificationOpacity(side)==0,"Invalid wrist did not hide immediately");malformedSamples++;
                    Neutral();Need(!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&Publish(.02),"Reacquisition bypassed shape validation or failed");Bake();
                    // Independent measured pinch fixture, not a synthetic gesture input fed into the app.
                    var flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                    var relaxed=(Vector4[])typeof(ReviewTrackedHandPose).GetField("RelaxedPose",flags).GetValue(null);
                    var pinch=(Vector4[])typeof(ReviewTrackedHandPose).GetField("PinchPose",flags).GetValue(null);
                    positions[XRHandJointID.Wrist.ToIndex()]=new Vector3(float.NaN,0,0);Publish(.01);
                    void Measured(Vector4[] data) { Neutral();for(int id=(int)XRHandJointID.Wrist;id<(int)XRHandJointID.EndMarker;id++){var joint=(XRHandJointID)id;var point=(Vector3)data[joint.ToIndex()-XRHandJointID.Wrist.ToIndex()];point.x*=side==Handedness.Left?1:-1;positions[joint.ToIndex()]=point;} }
                    Measured(relaxed);Need(!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&!Publish(.02)&&Publish(.02),"Measured hand proportion calibration failed");
                    Measured(pinch);Need(Publish(1),side+" measured pinch rejected");Bake();
                    // Independent anatomy, transformed origin and moving root. Do
                    // not derive expected tracked landmarks from the source mesh.
                    var origin=new GameObject("Nonidentity hand tracking origin").transform;
                    origin.SetPositionAndRotation(new Vector3(.4f,1.1f,-.7f),Quaternion.Euler(14,73,-11));
                    rig.SetParent(origin,false);root.transform.SetParent(origin,false);
                    void CheckCurrentAnchors(string label){
                        foreach(int bone in new[]{0,1,4,7,10,13})Need(Vector3.Distance(skin.bones[bone].position,origin.TransformPoint(positions[RigJoints[bone].ToIndex()]))<.00001f,side+" raw wrist/MCP root lag or origin error: "+label);
                    }
                    for(int roll=-150;roll<=150;roll+=15){
                        Measured(relaxed);var wrist=positions[XRHandJointID.Wrist.ToIndex()];var measuredTurn=Quaternion.Euler(21,38,roll);
                        for(int id=(int)XRHandJointID.Wrist;id<(int)XRHandJointID.EndMarker;id++){var joint=(XRHandJointID)id;positions[joint.ToIndex()]=wrist+measuredTurn*(positions[joint.ToIndex()]-wrist);rotations[joint.ToIndex()]=measuredTurn;}
                        Need(Publish(1.0/90),side+" independent rotated anatomy rejected");CheckCurrentAnchors("roll "+roll);Bake();
                    }
                    for(int frame=0;frame<90;frame++){
                        Measured(relaxed);var wrist=positions[XRHandJointID.Wrist.ToIndex()];var measuredTurn=Quaternion.Euler(frame*.4f,frame*2,frame);var shift=new Vector3(frame*.002f,Mathf.Sin(frame*.1f)*.03f,0);
                        for(int id=(int)XRHandJointID.Wrist;id<(int)XRHandJointID.EndMarker;id++){var joint=(XRHandJointID)id;positions[joint.ToIndex()]=wrist+measuredTurn*(positions[joint.ToIndex()]-wrist)+shift;rotations[joint.ToIndex()]=measuredTurn;}
                        Need(Publish(1.0/90),side+" independent moving anatomy rejected");CheckCurrentAnchors("motion "+frame);
                    }
                    var diagnostic=renderer.AlignmentDiagnostics();
                    Need(diagnostic[side==Handedness.Left?"left":"right"]["landmarks"].Count()==16,"development alignment diagnostic lost landmarks");
                    System.IO.File.WriteAllText(System.IO.Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"hand-alignment-"+side+".json"),diagnostic.ToString());
                    rig.SetParent(null,false);root.transform.SetParent(null,false);UnityEngine.Object.DestroyImmediate(origin.gameObject);
                    Measured(pinch);Need(Publish(1),side+" measured pinch restoration rejected");Bake();
                    Need(Vector3.Distance(positions[XRHandJointID.IndexTip.ToIndex()],positions[XRHandJointID.ThumbTip.ToIndex()])<.025f,"Measured pinch fixture is not a pinch");articulatedSamples++;
                    Debug.Log("HAND_RETARGET_ARTICULATED_PASS "+side+" curls=110 spread=fist=pinch rigid=finite stale=missing=wrist_loss=reacquisition");
                }
                // Consume actual synthetic provider BeforeRender callbacks. A
                // subsequent application callback must not count this sample twice.
                renderer.RefreshTrackingVisibility();
                for(int sample=0;sample<6;sample++)subsystem.TryUpdateHands(XRHandSubsystem.UpdateType.BeforeRender);
                var late=renderer.AlignmentDiagnostics();int accepted=(int)late["right"]["calibration_samples"];
                Need((string)late["provider_phase"]=="BeforeRender"&&(ulong)late["right_revision"]==(ulong)late["right_applied_revision"],"late provider sample was not consumed in its own phase");
                renderer.RefreshTrackingVisibility();
                Need((int)renderer.AlignmentDiagnostics()["right"]["calibration_samples"]==accepted,"repeated application callback advanced shape calibration twice");
                var report=new Newtonsoft.Json.Linq.JObject{["result"]="passed",["hands"]=2,["articulated_samples"]=articulatedSamples,["invalid_or_stale_cases"]=malformedSamples,["maximum_bone_step_degrees"]=largestRotationStep,["maximum_vertex_step_m"]=largestVertexStep,["maximum_rigid_error_m"]=rigidError,["source_upper_anatomy_preserved"]=true,["raw_root_and_mcp_motion_alignment"]=true,["nonidentity_tracking_origin"]=true,["physical_alignment_verified"]=false,["input_modified"]=false};
                string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"hand-retarget");Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());
                Debug.Log("RERUN_XR_HAND_RETARGET_PASS "+report.ToString(Newtonsoft.Json.Formatting.None));
            }
            finally {subsystem.Stop();subsystem.Destroy();UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(baked);}
        }
    }
}
#endif
