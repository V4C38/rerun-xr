using UnityEngine;

namespace RerunXR.Presentation
{
    [CreateAssetMenu(menuName = "Rerun XR/Theme")]
    public sealed class RerunTheme : ScriptableObject
    {
        public Color panel = new Color32(13, 13, 13, 255);
        public Color title = new Color32(23, 23, 23, 255);
        public Color stroke = new Color32(39, 38, 38, 255);
        public Color text = new Color32(204, 204, 204, 255);
        public Color selection = new Color32(24, 106, 221, 255);
        public Color warning = new Color32(255, 122, 12, 255);
        public Color error = new Color32(171, 1, 22, 255);
        public float settle = 0.45f, exit = 0.30f, xrScale = 1.6f;
    }
}
