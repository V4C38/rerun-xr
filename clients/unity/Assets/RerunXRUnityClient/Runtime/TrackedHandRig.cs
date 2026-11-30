using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace RerunXR.Presentation
{
    // Rendering-only anatomical retarget. Raw XR joints remain owned by the input system.
    // The source is a CC0 Innerscene hand based on the MakeHuman base mesh.
    internal sealed class TrackedHandRig
    {
        static readonly XRHandJointID[] BoneJoints =
        {
            XRHandJointID.Wrist,
            XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal,
            XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal,
            XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal,
            XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal,
            XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal
        };

        // Logical chains keep adjacent skin influences coherent without changing the asset's flat renderer rig.
        static readonly int[] Parents = { -1, 0, 1, 2, 0, 4, 5, 0, 7, 8, 0, 10, 11, 0, 13, 14 };
        static readonly int TrackingOpacity = Shader.PropertyToID("_TrackedHandOpacity");
        static readonly int WristPosition = Shader.PropertyToID("_TrackedWristPosition");
        static readonly int WristForward = Shader.PropertyToID("_TrackedWristForward");
        static readonly int CuffEnd = Shader.PropertyToID("_TrackedCuffEnd");
        readonly MaterialPropertyBlock properties = new();
        readonly Transform[] bones = new Transform[BoneJoints.Length];
        readonly Vector3[] starts = new Vector3[BoneJoints.Length];
        readonly Vector3[] ends = new Vector3[BoneJoints.Length];
        readonly Vector3[] acceptedStarts = new Vector3[BoneJoints.Length], acceptedEnds = new Vector3[BoneJoints.Length];
        readonly float[] sourceLengths = new float[BoneJoints.Length];
        readonly Quaternion[] restRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] measuredRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] rotationOffsets = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] solvedRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] candidateLocalRotations = new Quaternion[BoneJoints.Length];
        readonly Quaternion[] filteredLocalRotations = new Quaternion[BoneJoints.Length];
        readonly Vector3[] solvedPositions = new Vector3[BoneJoints.Length];
        readonly float[] lengths = new float[BoneJoints.Length];
        readonly float[] candidateLengths = new float[BoneJoints.Length];
        readonly Quaternion[] candidateOffsets = new Quaternion[BoneJoints.Length];
        const int CalibrationWindow = 15, MinimumCalibrationSamples = 5;
        readonly float[,] lengthSamples = new float[CalibrationWindow, BoneJoints.Length];
        readonly float[] widthSamples = new float[CalibrationWindow];
        readonly float[] medianScratch = new float[CalibrationWindow];
        readonly bool leftHand;
        float widthScale = 1;
        int calibrationSamples;
        bool calibrated, hasPose;
        double lastValid = double.NegativeInfinity, lastFilter;
        internal float Opacity { get; private set; } = 1;
        internal bool Calibrated => calibrated;
        readonly float sourceSpan;

        internal Transform Root { get; }
        internal SkinnedMeshRenderer Mesh { get; }

        internal TrackedHandRig(byte[] bytes, Transform origin, bool left)
        {
            leftHand = left;
            Root = new GameObject(left ? "Left tracked hand" : "Right tracked hand").transform;
            Root.SetParent(origin, false);
            var surface = new GameObject("Anatomical hand skin");
            surface.transform.SetParent(Root, false);
            Mesh = surface.AddComponent<SkinnedMeshRenderer>();

            using var reader = new BinaryReader(new MemoryStream(bytes));
            if (reader.ReadUInt32() != 0x31304852)
                throw new InvalidDataException("Unknown anatomical hand mesh format.");
            int vertexCount = reader.ReadInt32();
            int indexCount = reader.ReadInt32();
            if (reader.ReadInt32() != BoneJoints.Length)
                throw new InvalidDataException("Anatomical hand bone count does not match the XR rig.");

            Vector3 ReadMirrored() => new Vector3(reader.ReadSingle() * (left ? -1 : 1),
                reader.ReadSingle(), reader.ReadSingle());

            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                starts[bone] = ReadMirrored();
                ends[bone] = ReadMirrored();
            }
            sourceSpan = Vector3.Distance(starts[1], starts[7]);
            var sourceDorsal = Dorsal(starts[0], starts[1], starts[7], left);
            var bindPoses = new Matrix4x4[BoneJoints.Length];
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var direction = ends[bone] - starts[bone];
                sourceLengths[bone] = direction.magnitude;
                var rotation = BoneRotation(direction, sourceDorsal);
                restRotations[bone] = rotation;
                bindPoses[bone] = Matrix4x4.TRS(starts[bone], rotation, Vector3.one).inverse;
                bones[bone] = new GameObject(BoneJoints[bone].ToString()).transform;
                bones[bone].SetParent(Root, false);
                bones[bone].SetLocalPositionAndRotation(starts[bone], rotation);
            }

            var vertices = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var weights = new BoneWeight[vertexCount];
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                vertices[vertex] = ReadMirrored();
                normals[vertex] = ReadMirrored();
                weights[vertex] = new BoneWeight
                {
                    boneIndex0 = reader.ReadByte(), boneIndex1 = reader.ReadByte(),
                    boneIndex2 = reader.ReadByte(), boneIndex3 = reader.ReadByte(),
                    weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(),
                    weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle()
                };
            }
            var indices = new int[indexCount];
            for (int index = 0; index < indexCount; index += 3)
            {
                indices[index] = reader.ReadUInt16();
                indices[index + (left ? 1 : 2)] = reader.ReadUInt16();
                indices[index + (left ? 2 : 1)] = reader.ReadUInt16();
            }

            BuildCuff(ref vertices, ref normals, ref weights, ref indices);

            var geometry = new UnityEngine.Mesh { name = "CC0 anatomical tracked hand" };
            geometry.vertices = vertices;
            geometry.normals = normals;
            geometry.triangles = indices;
            geometry.boneWeights = weights;
            geometry.bindposes = bindPoses;
            geometry.RecalculateBounds();
            Mesh.sharedMesh = geometry;
            Mesh.bones = bones;
            Mesh.rootBone = Root;
            Mesh.localBounds = new Bounds(Vector3.zero, Vector3.one * 10);
            RefreshWristFade();
        }

        // Replace the closed source heel with a contour-preserving cuff. The
        // original upper palm/fingers keep their positions, normals and weights.
        // New longitudinal rings have <=5mm spacing, unlike a stretched heel.
        void BuildCuff(ref Vector3[] vertices, ref Vector3[] normals, ref BoneWeight[] weights, ref int[] indices)
        {
            var wrist=starts[0];var forward=((starts[1]+starts[7])*.5f-wrist).normalized;
            const float cut=.02f, end=-.06f;const int rows=16;
            var sourceVertices=vertices;var sourceNormals=normals;var sourceWeights=weights;
            var points=new List<Vector3>();var smooth=new List<Vector3>();var skin=new List<BoneWeight>();var triangles=new List<int>();
            var contour=new Dictionary<Vector3,int>();var edges=new Dictionary<int,int>();
            Vector3 Key(Vector3 p)=>new Vector3(Mathf.Round(p.x*1000000),Mathf.Round(p.y*1000000),Mathf.Round(p.z*1000000));
            int Add(Vector3 p,Vector3 n,BoneWeight weight,bool boundary){
                if(boundary&&contour.TryGetValue(Key(p),out var previous))return previous;
                int id=points.Count;points.Add(p);smooth.Add(n.normalized);skin.Add(weight);if(boundary)contour[Key(p)]=id;return id;
            }
            BoneWeight Blend(BoneWeight a,BoneWeight b,float t){
                var influences=new Dictionary<int,float>();
                void Include(int id,float w){if(w>0)influences[id]=influences.TryGetValue(id,out var prior)?prior+w:w;}
                void Read(BoneWeight w,float scale){Include(w.boneIndex0,w.weight0*scale);Include(w.boneIndex1,w.weight1*scale);Include(w.boneIndex2,w.weight2*scale);Include(w.boneIndex3,w.weight3*scale);}
                Read(a,1-t);Read(b,t);var sorted=new List<KeyValuePair<int,float>>(influences);sorted.Sort((x,y)=>y.Value.CompareTo(x.Value));
                var result=new BoneWeight();float total=0;for(int i=0;i<Math.Min(4,sorted.Count);i++)total+=sorted[i].Value;
                for(int i=0;i<Math.Min(4,sorted.Count);i++){var pair=sorted[i];float w=pair.Value/total;if(i==0){result.boneIndex0=pair.Key;result.weight0=w;}if(i==1){result.boneIndex1=pair.Key;result.weight1=w;}if(i==2){result.boneIndex2=pair.Key;result.weight2=w;}if(i==3){result.boneIndex3=pair.Key;result.weight3=w;}}
                return result;
            }
            for(int triangle=0;triangle<indices.Length;triangle+=3){
                var polygon=new List<int>();
                for(int edge=0;edge<3;edge++){
                    int a=indices[triangle+edge],b=indices[triangle+(edge+1)%3];
                    float da=Vector3.Dot(sourceVertices[a]-wrist,forward)-cut,db=Vector3.Dot(sourceVertices[b]-wrist,forward)-cut;
                    if(da>=0)polygon.Add(Add(sourceVertices[a],sourceNormals[a],sourceWeights[a],Mathf.Abs(da)<.0000001f));
                    if((da<0)!=(db<0)){float t=da/(da-db);polygon.Add(Add(Vector3.Lerp(sourceVertices[a],sourceVertices[b],t),Vector3.Lerp(sourceNormals[a],sourceNormals[b],t),Blend(sourceWeights[a],sourceWeights[b],t),true));}
                }
                for(int i=1;i+1<polygon.Count;i++){triangles.Add(polygon[0]);triangles.Add(polygon[i]);triangles.Add(polygon[i+1]);}
                for(int i=0;i<polygon.Count;i++){
                    int a=polygon[i],b=polygon[(i+1)%polygon.Count];
                    if(a!=b&&Mathf.Abs(Vector3.Dot(points[a]-wrist,forward)-cut)<.000002f&&Mathf.Abs(Vector3.Dot(points[b]-wrist,forward)-cut)<.000002f)edges[a]=b;
                }
            }
            if(edges.Count<3)throw new InvalidDataException("Hand cuff contour is missing.");
            var ring=new List<int>();int first=-1;foreach(var edge in edges){first=edge.Key;break;}int cursor=first;
            do {ring.Add(cursor);if(!edges.TryGetValue(cursor,out cursor)||ring.Count>edges.Count)throw new InvalidDataException("Hand cuff contour is not closed.");}while(cursor!=first);
            if(ring.Count!=edges.Count)throw new InvalidDataException("Hand cuff has multiple contours.");
            var center=Vector3.zero;foreach(int id in ring)center+=points[id];center/=ring.Count;
            var previousRing=ring.ToArray();
            for(int row=1;row<=rows;row++){
                float t=row/(float)rows;var nextRing=new int[ring.Count];
                for(int i=0;i<ring.Count;i++){
                    var radial=points[ring[i]]-center;float taper=1-.12f*t*t;
                    var p=center+forward*((end-cut)*t)+radial*taper;
                    // A tapered extrusion has a small longitudinal normal component.
                    var radialNormal=Vector3.ProjectOnPlane(radial,forward).normalized;
                    var n=(radialNormal-forward*(.24f*t*radial.magnitude/(cut-end))).normalized;
                    nextRing[i]=Add(p,Vector3.Slerp(smooth[ring[i]],n,Mathf.SmoothStep(0,1,t*4)),new BoneWeight{boneIndex0=0,weight0=1},false);
                }
                for(int i=0;i<ring.Count;i++){
                    int j=(i+1)%ring.Count,a=previousRing[i],b=previousRing[j],c=nextRing[i],d=nextRing[j];
                    // Opposite direction to the retained surface's boundary edge.
                    triangles.Add(b);triangles.Add(a);triangles.Add(c);triangles.Add(b);triangles.Add(c);triangles.Add(d);
                }
                previousRing=nextRing;
            }
            int cap=Add(center+forward*(end-cut),-forward,new BoneWeight{boneIndex0=0,weight0=1},false);
            for(int i=0;i<ring.Count;i++){triangles.Add(previousRing[(i+1)%ring.Count]);triangles.Add(previousRing[i]);triangles.Add(cap);}
            vertices=points.ToArray();normals=smooth.ToArray();weights=skin.ToArray();indices=triangles.ToArray();
        }

        static Vector3 Dorsal(Vector3 wrist, Vector3 index, Vector3 little, bool left)
        {
            return Vector3.Cross((index + little) * .5f - wrist, little - index).normalized * (left ? -1 : 1);
        }

        static Quaternion BoneRotation(Vector3 direction, Vector3 dorsal)
        {
            var up = Vector3.ProjectOnPlane(dorsal, direction);
            if (up.sqrMagnitude < .0001f) up = Vector3.Cross(direction, Vector3.right);
            if (up.sqrMagnitude < .00000001f) up = Vector3.Cross(direction, Vector3.up);
            return Quaternion.LookRotation(direction, up);
        }

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static bool ValidRotation(Quaternion value)
        {
            if (!Finite(value.x) || !Finite(value.y) || !Finite(value.z) || !Finite(value.w)) return false;
            float square = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
            return square > .25f && square < 4;
        }
        static float Median(float a, float b, float c) => Mathf.Max(Mathf.Min(a, b), Mathf.Min(Mathf.Max(a, b), c));
        float SampleMedian(int bone,int count,int pendingIndex,float pendingValue)
        {
            for(int i=0;i<count;i++)medianScratch[i]=i==pendingIndex?pendingValue:bone<0?widthSamples[i]:lengthSamples[i,bone];
            Array.Sort(medianScratch,0,count);return medianScratch[count/2];
        }

        internal void ResetTracking()
        {
            calibrated = hasPose = false; calibrationSamples = 0; lastValid = double.NegativeInfinity;
            Opacity = 0; RefreshWristFade();
        }

        bool Hold(double now)
        {
            if (!calibrated) calibrationSamples = 0;
            double age = now - lastValid;
            Opacity = hasPose ? Mathf.Clamp01(1 - (float)((age - .1) / .1)) : 0;
            if (Opacity <= 0) hasPose = false;
            RefreshWristFade();
            return Opacity > 0;
        }

        // A sample is committed only after its complete geometry and all rotations have passed validation.
        // Repeated renders of one provider sample do not advance smoothing or keep stale data alive.
        internal bool Apply(XRHand hand, double now, bool fresh)
        {
            if (double.IsNaN(now) || double.IsInfinity(now)) return false;
            if (!hand.isTracked || !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) ||
                !Finite(wrist.position) || !ValidRotation(wrist.rotation))
            { ResetTracking(); return false; }
            if (!fresh) return Hold(now);
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                var joint = BoneJoints[bone];
                if (!hand.GetJoint(joint).TryGetPose(out var pose) || !Finite(pose.position) || !ValidRotation(pose.rotation)) return Hold(now);
                starts[bone] = pose.position; measuredRotations[bone] = pose.rotation.normalized;
                if ((starts[bone] - wrist.position).sqrMagnitude > .35f * .35f) return Hold(now);
                if (bone == 0) continue;
                if (!hand.GetJoint(joint + 1).TryGetPose(out var child) || !Finite(child.position) || !ValidRotation(child.rotation)) return Hold(now);
                ends[bone] = child.position;
            }
            ends[0] = (starts[1] + starts[7]) * .5f;
            float width = Vector3.Distance(starts[1], starts[7]);
            var dorsal = Dorsal(starts[0], starts[1], starts[7], leftHand);
            if (!Finite(dorsal) || dorsal.sqrMagnitude < .9f || width < .025f || width > .14f) return Hold(now);
            var palm = Quaternion.LookRotation(ends[0] - starts[0], dorsal);
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                float length = (ends[bone] - starts[bone]).magnitude;
                if (!Finite(length) || length < (bone == 0 ? .025f : .004f) || length > (bone == 0 ? .2f : .08f)) return Hold(now);
                if (calibrated && (length < lengths[bone] * .65f || length > lengths[bone] * 1.35f)) return Hold(now);
            }
            for (int first = 1; first < BoneJoints.Length; first += 3)
            {
                float fingerLength = 0;
                for (int bone = first; bone < first + 3; bone++) fingerLength += (ends[bone] - starts[bone]).magnitude;
                if (fingerLength < .025f || fingerLength > .16f || fingerLength / width > 2.5f) return Hold(now);
            }
            // A rolling robust shape estimate remains live after acquisition. Raw
            // accepted MCP anchors are never replaced by a frozen calibration pose.
            int sample=calibrationSamples%CalibrationWindow;
            int nextSamples=calibrationSamples+1,count=Math.Min(nextSamples,CalibrationWindow);
            float candidateWidth=SampleMedian(-1,count,sample,width)/sourceSpan;
            for(int bone=0;bone<BoneJoints.Length;bone++)candidateLengths[bone]=SampleMedian(bone,count,sample,(ends[bone]-starts[bone]).magnitude);
            solvedRotations[0] = palm; solvedPositions[0] = wrist.position;
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                int parent = Parents[bone];
                // Swing the parent's calibrated bind frame onto the measured segment. No palm-normal projection,
                // global-axis fallback, or discontinuity when a curled finger points into the palm exists here.
                var reference = solvedRotations[parent] * Quaternion.Inverse(restRotations[parent]) * restRotations[bone];
                var direction = (ends[bone] - starts[bone]).normalized;
                if (Vector3.Angle(reference * Vector3.forward, direction) > 165) return Hold(now);
                var transported = Quaternion.FromToRotation(reference * Vector3.forward, direction) * reference;
                candidateOffsets[bone] = calibrated ? rotationOffsets[bone] : Quaternion.Inverse(measuredRotations[bone]) * transported;
                var tracked = measuredRotations[bone] * candidateOffsets[bone];
                // Tracked rotations contribute calibrated twist only when they agree with the measured chain.
                // An unavailable/inconsistent twist uses the continuous parent frame, never an invented input pose.
                float correction = Vector3.Angle(tracked * Vector3.forward, direction);
                var aligned = correction < 120 ? Quaternion.FromToRotation(tracked * Vector3.forward, direction) * tracked : transported;
                float twist = Quaternion.Angle(transported, aligned);
                float trust = (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(30, 65, correction))) *
                    (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(35, 75, twist)));
                solvedRotations[bone] = Quaternion.Slerp(transported, aligned, trust);
                solvedPositions[bone] = parent == 0 ? starts[bone] :
                    solvedPositions[parent] + solvedRotations[parent] * Vector3.forward * candidateLengths[parent];
                if (!Finite(solvedPositions[bone]) || !ValidRotation(solvedRotations[bone])) return Hold(now);
            }
            // Commit shape and calibration only after the complete sample passed
            // all geometry and orientation validation above.
            widthSamples[sample]=width;calibrationSamples=nextSamples;widthScale=candidateWidth;
            for(int bone=0;bone<BoneJoints.Length;bone++){
                lengthSamples[sample,bone]=(ends[bone]-starts[bone]).magnitude;
                lengths[bone]=candidateLengths[bone];rotationOffsets[bone]=candidateOffsets[bone];
            }
            if(nextSamples<MinimumCalibrationSamples)return false;
            for (int bone = 1; bone < BoneJoints.Length; bone++)
                candidateLocalRotations[bone] = Quaternion.Inverse(solvedRotations[Parents[bone]]) * solvedRotations[bone];
            calibrated = true;
            float alpha = hasPose ? 1 - Mathf.Exp(-(float)Math.Max(0, now - lastFilter) / .018f) : 1;
            // Whole-hand tracking uses the latest accepted provider sample. Only
            // relative finger articulation is smoothed; no root/palm motion lag.
            solvedPositions[0] = wrist.position; solvedRotations[0] = palm;
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                // Filter relative articulation, so whole-hand movement never distorts finger proportions.
                var targetLocal = candidateLocalRotations[bone];
                filteredLocalRotations[bone] = hasPose ? Quaternion.Slerp(filteredLocalRotations[bone], targetLocal, alpha) : targetLocal;
            }
            for (int bone = 1; bone < BoneJoints.Length; bone++)
            {
                int parent = Parents[bone];
                solvedRotations[bone] = solvedRotations[parent] * filteredLocalRotations[bone];
                solvedPositions[bone] = parent == 0 ? starts[bone] :
                    solvedPositions[parent] + solvedRotations[parent] * Vector3.forward * lengths[parent];
            }
            for (int bone = 0; bone < BoneJoints.Length; bone++)
            {
                bones[bone].SetLocalPositionAndRotation(solvedPositions[bone], solvedRotations[bone]);
                bones[bone].localScale = new Vector3(widthScale, widthScale, lengths[bone] / sourceLengths[bone]);
            }
            Array.Copy(starts,acceptedStarts,starts.Length);Array.Copy(ends,acceptedEnds,ends.Length);
            hasPose = true; lastValid = lastFilter = now; Opacity = 1; RefreshWristFade(); return true;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal Newtonsoft.Json.Linq.JObject AlignmentDiagnostics()
        {
            Newtonsoft.Json.Linq.JArray V(Vector3 p)=>new Newtonsoft.Json.Linq.JArray(p.x,p.y,p.z);
            var parent=Root.parent;Vector3 World(Vector3 local)=>parent!=null?parent.TransformPoint(local):local;
            var landmarks=new Newtonsoft.Json.Linq.JArray();
            for(int i=0;i<bones.Length;i++){
                var raw=World(acceptedStarts[i]);var rendered=bones[i].position;
                var tip=bones[i].TransformPoint(new Vector3(0,0,sourceLengths[i]));
                landmarks.Add(new Newtonsoft.Json.Linq.JObject{["joint"]=BoneJoints[i].ToString(),["raw_world"]=V(raw),["rendered_world"]=V(rendered),["position_error_m"]=Vector3.Distance(raw,rendered),["raw_child_world"]=V(World(acceptedEnds[i])),["rendered_child_world"]=V(tip),["child_error_m"]=Vector3.Distance(World(acceptedEnds[i]),tip)});
            }
            var originMatrix=new Newtonsoft.Json.Linq.JArray();var matrix=parent!=null?parent.localToWorldMatrix:Matrix4x4.identity;for(int i=0;i<16;i++)originMatrix.Add(matrix[i]);
            return new Newtonsoft.Json.Linq.JObject{["origin_local_to_world"]=originMatrix,["last_valid_at"]=lastValid,["calibration_samples"]=calibrationSamples,["calibrated"]=calibrated,["opacity"]=Opacity,["origin_position"]=V(parent!=null?parent.position:Vector3.zero),["origin_rotation_xyzw"]=parent!=null?new Newtonsoft.Json.Linq.JArray(parent.rotation.x,parent.rotation.y,parent.rotation.z,parent.rotation.w):new Newtonsoft.Json.Linq.JArray(0,0,0,1),["origin_scale"]=V(parent!=null?parent.lossyScale:Vector3.one),["landmarks"]=landmarks};
        }
#endif
        internal void RefreshWristFade()
        {
            var wrist = bones[0].position;
            var forward = ((bones[1].position + bones[7].position) * .5f - wrist).normalized;
            properties.SetFloat(TrackingOpacity, Opacity);
            properties.SetVector(WristPosition, wrist);
            properties.SetVector(WristForward, forward);
            properties.SetFloat(CuffEnd,-Mathf.Min(.06f,.06f*bones[0].TransformVector(Vector3.forward).magnitude));
            Mesh.SetPropertyBlock(properties);
        }
    }
}
