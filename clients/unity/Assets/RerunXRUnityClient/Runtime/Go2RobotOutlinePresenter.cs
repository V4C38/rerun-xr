using System;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>A stationary, metre-scale torso/head silhouette in the tracking room, independent of map placement.</summary>
    public sealed class Go2RobotOutlinePresenter:MonoBehaviour
    {
        Mesh torso;Material material,maskMaterial;Transform room;Go2DemoSession session;
        Matrix4x4 roomFromBase;double lastCapture=-1;ulong observedSource,observedTracking,trackingGeneration;bool blocked=true;
        public bool Eligible=>session?.OutlineEligible==true&&!blocked&&lastCapture>=0&&Time.realtimeSinceStartupAsDouble-lastCapture<=.5&&observedSource==session.SourceGeneration&&observedTracking==trackingGeneration;
        public Matrix4x4 RoomFromBase=>roomFromBase;
        public Matrix4x4 WorldFromBase=>(room!=null?room.localToWorldMatrix:Matrix4x4.identity)*roomFromBase;
        public void Initialize(Transform trackingRoom,Go2DemoSession controls){room=trackingRoom;session=controls;if(torso==null){torso=ExampleModelResource.LoadMesh("Go2Torso");SmoothOutlineNormals(torso);}if(material==null){var shader=Resources.Load<Shader>("Go2TorsoOutline");if(shader==null)throw new InvalidOperationException("Go2 torso outline shader missing");material=new Material(shader){enableInstancing=true};var maskShader=Resources.Load<Shader>("Go2TorsoMask");if(maskShader==null)throw new InvalidOperationException("Go2 torso mask shader missing");maskMaterial=new Material(maskShader){enableInstancing=true};}}
        static void SmoothOutlineNormals(Mesh mesh)
        {
            var vertices=mesh.vertices;var normals=mesh.normals;var sums=new System.Collections.Generic.Dictionary<Vector3Int,Vector3>();
            for(int i=0;i<vertices.Length;i++){var key=Vector3Int.RoundToInt(vertices[i]*10000);sums.TryGetValue(key,out var n);sums[key]=n+normals[i];}
            for(int i=0;i<vertices.Length;i++)normals[i]=sums[Vector3Int.RoundToInt(vertices[i]*10000)].normalized;mesh.normals=normals;
        }
        public void SetTrackingGeneration(ulong generation){if(generation!=trackingGeneration){trackingGeneration=generation;Invalidate();}}
        public void SetMotionBlocked(bool value){if(value&&!blocked)Invalidate();blocked=value;}
        public void Invalidate(){lastCapture=-1;}
        public bool ApplyObservation(Matrix4x4 roomPose,double captureTime,ulong sourceGeneration,ulong referenceGeneration)
        {
            if(blocked||session?.Ready!=true||sourceGeneration!=session.SourceGeneration||referenceGeneration!=trackingGeneration||captureTime<=lastCapture||captureTime>Time.realtimeSinceStartupAsDouble+.01||Time.realtimeSinceStartupAsDouble-captureTime>.5)return false;
            for(int i=0;i<16;i++)if(float.IsNaN(roomPose[i])||float.IsInfinity(roomPose[i]))return false;
            if(Mathf.Abs(roomPose.determinant-1)>.02f)return false;
            roomFromBase=UnityRoomFromNativeBase(roomPose);lastCapture=captureTime;observedSource=sourceGeneration;observedTracking=referenceGeneration;return true;
        }
        public static Matrix4x4 UnityRoomFromNativeBase(Matrix4x4 openXrRoomFromBase)
        {
            // OpenXR room RH -> Unity room LH. Asset bake maps FLU base to Unity (-Y,Z,X).
            var unityRoomFromXr=Matrix4x4.Scale(new Vector3(1,1,-1));
            var unityMeshFromBase=Matrix4x4.zero;unityMeshFromBase.m01=-1;unityMeshFromBase.m12=1;unityMeshFromBase.m20=1;unityMeshFromBase.m33=1;
            return unityRoomFromXr*openXrRoomFromBase*unityMeshFromBase.inverse;
        }
        public bool Raycast(Ray worldRay,out float distance)
        {
            distance=0;if(!Eligible||torso==null)return false;var inverse=WorldFromBase.inverse;var ray=new Ray(inverse.MultiplyPoint3x4(worldRay.origin),inverse.MultiplyVector(worldRay.direction));var bounds=torso.bounds;bounds.Expand(.025f);if(!bounds.IntersectRay(ray,out var local))return false;distance=Vector3.Distance(worldRay.origin,WorldFromBase.MultiplyPoint3x4(ray.GetPoint(local)));return true;
        }
        void LateUpdate(){if(!PresentationTime.Capturing)RenderPass();}
        public void RenderPass(){if(!isActiveAndEnabled||!Eligible||torso==null||material==null||maskMaterial==null)return;var matrix=WorldFromBase;
            // Separate SRPDefaultUnlit draws have explicit queues: URP is not required to execute two same-LightMode shader passes.
            Graphics.RenderMesh(new RenderParams(maskMaterial){worldBounds=new Bounds(matrix.MultiplyPoint3x4(torso.bounds.center),Vector3.one*2),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},torso,0,matrix);
            Graphics.RenderMesh(new RenderParams(material){worldBounds=new Bounds(matrix.MultiplyPoint3x4(torso.bounds.center),Vector3.one*2),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},torso,0,matrix);}
        void OnDisable(){Invalidate();}
        void OnDestroy(){if(torso!=null){if(Application.isPlaying)Destroy(torso);else DestroyImmediate(torso);}if(material!=null){if(Application.isPlaying)Destroy(material);else DestroyImmediate(material);}if(maskMaterial!=null){if(Application.isPlaying)Destroy(maskMaterial);else DestroyImmediate(maskMaterial);}}
    }
}
