using System;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Always reachable application navigation, independent of replay readiness or visibility.</summary>
    public sealed class AppNavigationPanel : MonoBehaviour
    {
        public const int PointerKind=21;
        public static readonly Rect ButtonRect=new Rect(-80,-24,160,48);
        Camera head;Func<bool> expanded;Action openMenu;Canvas canvas;RerunTheme theme;RoundedPanelGraphic button;
        public bool Captured {get;private set;}
        public bool Interactive=>isActiveAndEnabled&&head!=null&&!(expanded?.Invoke()??false);
        public void Initialize(RerunTheme style,Camera camera,Func<bool> menuVisible,Action open)
        {
            theme=style;head=camera;expanded=menuVisible;openMenu=open;
            canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            var rect=GetComponent<RectTransform>();if(rect==null)rect=gameObject.AddComponent<RectTransform>();rect.sizeDelta=ButtonRect.size;
            transform.localScale=Vector3.one*.001f;
            button=RerunPanelChrome.Surface(transform,"Main menu button",ButtonRect,theme.panel,theme.radiusPanel);
            var label=RerunPanelChrome.Label(transform,"Menu",new Rect(-70,-20,140,40),theme,theme.bodySize);label.alignment=TextAnchor.MiddleCenter;
            Place();
        }
        void Place()
        {
            if(head==null)return;
            transform.SetPositionAndRotation(head.transform.position+head.transform.forward*.85f-head.transform.right*.28f-head.transform.up*.18f,head.transform.rotation);
        }
        void LateUpdate(){Place();if(canvas!=null)canvas.enabled=Interactive;if(!Interactive)Captured=false;}
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=0;
            return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=3&&ButtonRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool NearSurface(Vector3 point)=>Interactive&&Mathf.Abs(Vector3.Dot(point-transform.position,transform.forward))<=.012f&&ButtonRect.Contains((Vector2)transform.InverseTransformPoint(point));
        public bool TryNearSurface(Vector3 point,out Ray ray,out float distance)
        {
            distance=Mathf.Abs(Vector3.Dot(point-transform.position,transform.forward));ray=new Ray(point-transform.forward*.1f,transform.forward);return NearSurface(point);
        }
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out _);if(button!=null)button.color=hit?theme.hover:theme.panel;
            if(pressed&&hit){Captured=held;openMenu?.Invoke();if(!Interactive)Captured=false;}
            if(!held)Captured=false;return hit;
        }
        public void Release(){Captured=false;if(button!=null)button.color=theme.panel;}
        void OnDisable(){Release();}
    }
}
