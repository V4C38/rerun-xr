using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace RerunXR.Presentation
{
    public sealed class PointRenderer : MonoBehaviour
    {
        public ComputeShader lod;
        public Material material;
        public int RenderLayer;
        public Camera view;
        public MotionSystem motion;
        public Matrix4x4 wireToUnity = Matrix4x4.identity;
        public Vector3 recordingCenter;
        public int maxVisiblePoints = 1000000;
        [NonSerialized] public int ReservedDepthPoints;
        public float targetPixelsPerPoint = 2;
        public GpuResidency Residency { get; private set; }
        public GraphicsBuffer IndirectArguments => args;
        GraphicsBuffer args, wanted, total;
        int reset, count, finalize;
        void Awake()
        {
            Residency = new GpuResidency(128 * 1024 * 1024);
            var capacity = 128 * 1024 * 1024 / GpuResidency.SlotBytes;
            args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, capacity, GraphicsBuffer.IndirectDrawArgs.size);
            wanted = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 4);
            total = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            lod = Instantiate(lod); material = Instantiate(material); material.enableInstancing = true;
            reset = lod.FindKernel("Reset"); count = lod.FindKernel("Count"); finalize = lod.FindKernel("Finalize");
            foreach (var kernel in new[] { reset, count, finalize })
            {
                lod.SetBuffer(kernel, "_Arena", Residency.Arena); lod.SetBuffer(kernel, "_Slots", Residency.Slots);
                lod.SetBuffer(kernel, "_Wanted", wanted); lod.SetBuffer(kernel, "_Total", total); lod.SetBuffer(kernel, "_Args", args);
            }
            material.SetBuffer("_Arena", Residency.Arena);
        }
        public bool Apply(IEnumerable<ulong> ids, BlobCache cache, int bytes) => Residency.Apply(ids, cache, bytes);
        void LateUpdate()
        {
            if (view == null || Residency.Count == 0 || motion.Visibility == WorkspaceVisibility.Hidden) return;
            var matrix = transform.localToWorldMatrix * wireToUnity * Matrix4x4.Translate(-recordingCenter);
            lod.SetMatrix("_Scene", matrix); material.SetMatrix("_Scene", matrix);
            var left = view.projectionMatrix * view.worldToCameraMatrix; var right = left;
            if (view.stereoEnabled)
            {
                left = view.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left) * view.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                right = view.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right) * view.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
            }
            lod.SetMatrix("_LeftVP", left); lod.SetMatrix("_RightVP", right);
            lod.SetVector("_Camera", view.transform.position); lod.SetFloat("_Pixels", view.pixelHeight);
            lod.SetFloat("_TargetPixels", targetPixelsPerPoint); lod.SetInt("_MaxVisible", Math.Max(0, maxVisiblePoints - ReservedDepthPoints));
            lod.SetInt("_Count", Residency.Count);
            lod.SetInt("_EyeInstances", view.stereoEnabled && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced ? 2 : 1);
            lod.Dispatch(reset, 1, 1, 1); lod.Dispatch(count, (Residency.Count + 63) / 64, 1, 1); lod.Dispatch(finalize, (Residency.Count + 63) / 64, 1, 1);
            material.SetFloat("_Opacity", motion.Opacity);
            var parameters = new RenderParams(material) { layer = RenderLayer, worldBounds = new Bounds(motion.targetPosition, Vector3.one * 10000), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
            Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles, args, Residency.Count);
        }
        void OnDestroy() { Residency?.Dispose(); args?.Dispose(); wanted?.Dispose(); total?.Dispose(); Destroy(lod); Destroy(material); }
    }
}
