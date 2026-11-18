using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>One visibility clock for routed buttons, independent of narration and reveal animation.</summary>
    public sealed class ButtonActivationGuard : MonoBehaviour
    {
        public const double DelaySeconds=.5;
        static readonly HashSet<ButtonActivationGuard> buttons=new HashSet<ButtonActivationGuard>();
        Graphic graphic;bool visible,focusSuspended,pauseSuspended;double appeared;Func<Ray,float> hitDistance;Func<bool> customVisibility;
        public bool Admitted=>Ready(Time.realtimeSinceStartupAsDouble);
        public static void Bind(Graphic value){if(value!=null&&value.GetComponent<ButtonActivationGuard>()==null)value.gameObject.AddComponent<ButtonActivationGuard>();}
        // Input owners supply their canonical hit region when paint is inset within it.
        public static void Bind(Graphic value,Func<Ray,float> hit){Bind(value);if(value!=null)value.GetComponent<ButtonActivationGuard>().hitDistance=hit;}
        /// <summary>Uses the same admission clock for a rendered 3D action and its canonical hit test.</summary>
        public static ButtonActivationGuard Bind3D(GameObject owner,Func<bool> shown,Func<Ray,float> hit)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(shown==null)throw new ArgumentNullException(nameof(shown));
            if(hit==null)throw new ArgumentNullException(nameof(hit));
            var guard=owner.GetComponent<ButtonActivationGuard>()??owner.AddComponent<ButtonActivationGuard>();
            guard.customVisibility=shown;guard.hitDistance=hit;guard.visible=false;return guard;
        }
        public static void Rearm(Graphic value){Bind(value);if(value!=null)value.GetComponent<ButtonActivationGuard>().visible=false;}
        public static void RearmAll(){foreach(var button in buttons)if(button!=null)button.visible=false;}
        void OnEnable(){graphic=GetComponent<Graphic>();visible=false;buttons.Add(this);}
        void OnDisable(){buttons.Remove(this);visible=false;}
        void OnApplicationFocus(bool focused){focusSuspended=!focused;visible=false;}
        void OnApplicationPause(bool paused){pauseSuspended=paused;visible=false;}
        bool Observe(double now){
            bool shown=!focusSuspended&&!pauseSuspended&&(customVisibility!=null
                ?isActiveAndEnabled&&gameObject.activeInHierarchy&&customVisibility()
                :graphic!=null&&graphic.isActiveAndEnabled&&graphic.canvas!=null&&graphic.canvas.isActiveAndEnabled&&graphic.color.a*graphic.canvasRenderer.GetInheritedAlpha()>.01f&&Mathf.Abs(transform.lossyScale.x*graphic.rectTransform.rect.width*transform.lossyScale.y*graphic.rectTransform.rect.height)>1e-10f);
            if(shown&&!visible)appeared=now;visible=shown;return shown;
        }
        bool Ready(double now)=>Observe(now)&&now-appeared>=DelaySeconds;
        void LateUpdate(){Observe(Time.realtimeSinceStartupAsDouble);}
        internal static ButtonActivationGuard VisibleControlAt(Ray ray, Transform surface, float surfaceDistance)
        {
            if(surface==null)return null;
            ButtonActivationGuard result=null;
            float closest=surfaceDistance+.002f;
            double now=Time.realtimeSinceStartupAsDouble;
            foreach(var button in buttons)
            {
                if(button==null||!button.transform.IsChildOf(surface)||!button.Observe(now))continue;
                if(button.Hit(ray,out float hit)&&hit<=closest&&hit>=surfaceDistance-.012f)
                {
                    closest=hit;
                    result=button;
                }
            }
            return result;
        }

        bool Hit(Ray ray,out float distance)
        {
            if(hitDistance!=null)
            {
                distance=hitDistance(ray);
                return !float.IsInfinity(distance)&&distance>=0;
            }
            var rect=graphic.rectTransform;
            return new Plane(rect.forward,rect.position).Raycast(ray,out distance)&&distance>=0
                &&rect.rect.Contains((Vector2)rect.InverseTransformPoint(ray.GetPoint(distance)));
        }

        public static bool Blocks(Ray ray,float nearest)=>BlocksAt(ray,nearest,Time.realtimeSinceStartupAsDouble);
        static bool BlocksAt(Ray ray,float nearest,double now)
        {
            foreach(var button in buttons)
            {
                if(button==null)continue;
                bool shown=button.Observe(now);
                if(shown?now-button.appeared>=DelaySeconds:button.customVisibility!=null||button.hitDistance==null)continue;
                if(button.Hit(ray,out float hit)&&hit<=nearest+.002f)return true;
            }
            return false;
        }
    }
}
