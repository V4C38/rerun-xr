using UnityEngine;
namespace RerunXR.Presentation
{
    internal static class UiSurfaceMaterial
    {
        static Material material;
        internal static Material Shared=>material!=null?material:material=new Material(Resources.Load<Shader>("RadialHover")){hideFlags=HideFlags.HideAndDontSave};
    }
}
