using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation {
 public static class NarrativeBackdrop {
  public static RawImage Create(Transform parent,Rect bounds){var go=new GameObject("Black brush backdrop",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage),typeof(OwnedUiMaterial));go.transform.SetParent(parent,false);var image=go.GetComponent<RawImage>();image.raycastTarget=false;var material=new Material(Resources.Load<Shader>("StartupStrokes"));material.SetFloat("_Black",1);material.SetFloat("_TimeProgress",1);material.renderQueue=4000;go.GetComponent<OwnedUiMaterial>().Value=material;image.material=material;Place(image,bounds);return image;}
  public static void Place(RawImage image,Rect bounds){image.rectTransform.anchoredPosition=bounds.center;image.rectTransform.sizeDelta=bounds.size;}
 }
}
