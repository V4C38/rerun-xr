using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Measured instructional copy, distinct from titles and diagnostic metadata.</summary>
    public static class PanelDescription
    {
        public const float Gap=16;
        public static float Measure(Text label,float width,RerunTheme theme)
        {
            label.font=theme.BodyFont;label.fontSize=RerunTheme.DefaultBodyTextSize;label.alignment=TextAnchor.UpperLeft;
            label.color=new Color32(176,176,176,255);label.lineSpacing=1.2f;label.resizeTextForBestFit=false;
            label.horizontalOverflow=HorizontalWrapMode.Wrap;label.verticalOverflow=VerticalWrapMode.Truncate;
            var settings=label.GetGenerationSettings(new Vector2(width,0));
            return Mathf.Max(28,label.cachedTextGeneratorForLayout.GetPreferredHeight(label.text,settings)/label.pixelsPerUnit+4);
        }
        public static Rect Place(Text label,float left,float contentTop,float width,RerunTheme theme)
        {
            float height=Measure(label,width,theme);var area=new Rect(left,contentTop+Gap,width,height);
            label.rectTransform.anchoredPosition=area.center;label.rectTransform.sizeDelta=area.size;return area;
        }
    }
}
