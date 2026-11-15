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
        Graphic graphic;bool visible;double appeared;Func<Ray,float> hitDistance;
        public static void Bind(Graphic value){if(value!=null&&value.GetComponent<ButtonActivationGuard>()==null)value.gameObject.AddComponent<ButtonActivationGuard>();}
        // Input owners supply their canonical hit region when paint is inset within it.
        public static void Bind(Graphic value,Func<Ray,float> hit){Bind(value);if(value!=null)value.GetComponent<ButtonActivationGuard>().hitDistance=hit;}
        public static void Rearm(Graphic value){Bind(value);if(value!=null)value.GetComponent<ButtonActivationGuard>().visible=false;}
        public static void RearmAll(){foreach(var button in buttons)if(button!=null)button.visible=false;}
        void OnEnable(){graphic=GetComponent<Graphic>();visible=false;buttons.Add(this);}
        void OnDisable(){buttons.Remove(this);visible=false;}
        bool Observe(double now){
            bool shown=graphic!=null&&graphic.isActiveAndEnabled&&graphic.canvas!=null&&graphic.canvas.isActiveAndEnabled&&graphic.color.a*graphic.canvasRenderer.GetInheritedAlpha()>.01f&&Mathf.Abs(transform.lossyScale.x*graphic.rectTransform.rect.width*transform.lossyScale.y*graphic.rectTransform.rect.height)>1e-10f;
            if(shown&&!visible)appeared=now;visible=shown;return shown;
        }
        bool Ready(double now)=>Observe(now)&&now-appeared>=DelaySeconds;
        void LateUpdate(){Observe(Time.realtimeSinceStartupAsDouble);}
        public static bool Blocks(Ray ray,float nearest)=>BlocksAt(ray,nearest,Time.realtimeSinceStartupAsDouble);
        static bool BlocksAt(Ray ray,float nearest,double now){
            foreach(var button in buttons){
                if(button==null)continue;
                bool shown=button.Observe(now);
                if(shown?button.Ready(now):button.hitDistance==null)continue;
                if(button.hitDistance!=null){var hit=button.hitDistance(ray);if(!float.IsInfinity(hit)&&hit>=0&&hit<=nearest+.002f)return true;continue;}
                var rect=button.graphic.rectTransform;
                if(new Plane(rect.forward,rect.position).Raycast(ray,out var distance)&&distance>=0&&distance<=nearest+.002f&&rect.rect.Contains((Vector2)rect.InverseTransformPoint(ray.GetPoint(distance))))return true;
            }
            return false;
        }
    }
}
