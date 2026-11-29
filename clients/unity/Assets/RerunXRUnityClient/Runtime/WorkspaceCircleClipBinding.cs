using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One shader contract for the source-scoped presented circle.</summary>
    public static class WorkspaceCircleClipBinding
    {
        static readonly int Circle=Shader.PropertyToID("_WorkspaceCircle"),Axis=Shader.PropertyToID("_WorkspaceCircleAxis");
        public static void Bind(MaterialPropertyBlock block,WorkspaceCircleClipSnapshot clip)
        {
            block.SetVector(Circle,new Vector4(clip.Center.x,clip.Center.y,clip.Center.z,clip.Radius*clip.Radius));
            block.SetVector(Axis,new Vector4(clip.Normal.x,clip.Normal.y,clip.Normal.z,clip.Enabled?(clip.FloorEnabled?2:1):0));
        }
        public static void Bind(ComputeShader shader,WorkspaceCircleClipSnapshot clip)
        {
            shader.SetVector(Circle,new Vector4(clip.Center.x,clip.Center.y,clip.Center.z,clip.Radius*clip.Radius));
            shader.SetVector(Axis,new Vector4(clip.Normal.x,clip.Normal.y,clip.Normal.z,clip.Enabled?(clip.FloorEnabled?2:1):0));
        }
    }
}
