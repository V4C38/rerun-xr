using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    // Indeterminate: source preparation has no reliable total on every importer.
    public sealed class OpeningProgress:MonoBehaviour
    {
        void Update(){var rect=(RectTransform)transform;rect.anchoredPosition=new Vector2(Mathf.Sin(Time.unscaledTime*2)*150,-59);}
    }
}
