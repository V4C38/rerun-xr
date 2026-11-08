using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public static class NarrativeBackdrop
    {
        public static RawImage Create(Transform parent,Rect bounds){var go=new GameObject("Narrative brush backdrop",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(parent,false);go.layer=NarrativeBackdropFeature.Layer;var image=go.GetComponent<RawImage>();image.raycastTarget=false;image.color=Color.clear;go.AddComponent<NarrativeBrushVolume>().Initialize(go.GetInstanceID(),true);Place(image,bounds);return image;}
        public static void Place(RawImage image,Rect bounds){image.rectTransform.anchoredPosition=bounds.center;image.rectTransform.sizeDelta=bounds.size;image.GetComponent<NarrativeBrushVolume>().Resize(bounds.size);}
    }
}
