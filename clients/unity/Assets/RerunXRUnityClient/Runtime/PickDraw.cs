using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One completed, visible immutable source draw. It is valid only in
    /// the synchronous preparation callback; PickPass pins its resources.</summary>
    public struct PickDraw
    {
        public SceneEntity Entity;
        public ulong BlobId;
        public PickPrimitiveKind Kind;
        public GraphicsBuffer Buffer,Arguments,MotionBuffer;
        public Vector3[] MotionPositions;
        public MeshTile Mesh;
        public Texture Texture;
        public ulong TextureBlobId;
        public DepthProjection Depth;
        public GpuResidency.DepthResource DepthResource;
        public GpuResidency.DepthResource NextDepthResource;
        public float DepthInterpolationFraction;
        public Matrix4x4 RootFromGeometry,Scene;
        public Bounds LocalBounds;
        public int Count,BaseOffset,ArgumentIndex,SampleCount;
        public uint PoseIndex;
        public uint? DeliveredInstance;
        public float? SurfaceOpacity;
        public float? RadiusScale;
        public float MaxWorldRadius,MaxScreenRadius;
        public bool HasArgumentCount,TextureOpaque;
        public bool AxisArrows;
    }
}
