using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    // Shared feedback for controls whose activation is routed outside Unity's EventSystem.
    public sealed class ControlHover:MonoBehaviour
    {
        static readonly List<ControlHover> controls=new List<ControlHover>();
        Graphic graphic;RerunTheme theme;Color idle;
        public static T Bind<T>(T graphic,RerunTheme theme) where T:Graphic
        {ButtonActivationGuard.Bind(graphic);if(graphic is RoundedPanelGraphic&&graphic.GetComponent<RadialHoverFeedback>()==null)graphic.gameObject.AddComponent<RadialHoverFeedback>().Initialize(theme,graphic.color);var item=graphic.gameObject.GetComponent<ControlHover>()??graphic.gameObject.AddComponent<ControlHover>();item.graphic=graphic;item.theme=theme;item.idle=graphic.color;if(!controls.Contains(item))controls.Add(item);return graphic;}
        public static Text Button(Text label,RerunTheme theme)
        {
            Bind(UiButton.Decorate(label,theme),theme);return label;
        }
        void OnEnable(){if(!controls.Contains(this))controls.Add(this);}
        void OnDisable(){controls.Remove(this);if(graphic!=null)graphic.color=idle;}
        public static void UpdateAll(Ray ray,bool held,float nearest)
        {
            foreach(var item in controls)
            {
                if(item==null||item.graphic==null||item.theme==null)continue;
                var rect=item.graphic.rectTransform;var canvas=item.graphic.canvas;var group=item.GetComponentInParent<CanvasGroup>();
                bool visible=canvas!=null&&canvas.enabled&&(group==null||group.alpha>.05f);
                bool hit=visible&&new Plane(rect.forward,rect.position).Raycast(ray,out var distance)&&distance>=0&&distance<=nearest+.002f&&rect.rect.Contains((Vector2)rect.InverseTransformPoint(ray.GetPoint(distance)));
                item.graphic.color=hit?(held?item.theme.selection:item.theme.hover):item.idle;
            }
        }
    }
}
