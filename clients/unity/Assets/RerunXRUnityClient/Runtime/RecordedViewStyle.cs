using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Pinned 0.39 background styles. Gradients use generic_skybox.wgsl's
    /// deterministic sRGB formula; fills stay inside the map/panel presentation.</summary>
    public readonly struct RecordedViewStyle
    {
        public readonly int BackgroundKind;
        public readonly Color Background,Grid;
        public readonly bool GridVisible;
        public readonly float Spacing,StrokeWidth;
        public readonly Vector4 Plane;
        public RecordedViewStyle(JObject settings)
        {
            var background=settings?["Background"];var kind=(string)background?["kind"];
            BackgroundKind=kind=="SolidColor"?0:kind=="GradientBright"?2:1;
            Background=Parse((string)background?["color"],Color.black);
            var grid=settings?["LineGrid3D"];GridVisible=(bool?)grid?["visible"]??true;
            Grid=Parse((string)grid?["color"],new Color(128/255f,128/255f,128/255f,60/255f));
            Spacing=FinitePositive(grid?["spacing"],1);StrokeWidth=FinitePositive(grid?["stroke_width"],1);
            Plane=new Vector4(0,1,0,0);
            if(grid?["plane"] is JArray plane&&plane.Count==4){var p=new Vector4((float)plane[0],(float)plane[1],(float)plane[2],(float)plane[3]);if(Finite(p.x)&&Finite(p.y)&&Finite(p.z)&&Finite(p.w)&&new Vector3(p.x,p.y,p.z).sqrMagnitude>1e-12f)Plane=p;}
        }
        static Color Parse(string value,Color fallback)=>ColorUtility.TryParseHtmlString(value,out var color)?color:fallback;
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static float FinitePositive(JToken token,float fallback){var value=(float?)token??fallback;return Finite(value)&&value>0?value:fallback;}
        public static Color Gradient(int kind,Vector3 direction){direction.Normalize();var origin=kind==2?.7f:.05f;return new Color(origin+.2f*(direction.x*.5f+.5f),origin+.2f*(direction.y*.5f+.5f),origin+.2f*(direction.z*.5f+.5f),1).linear;}
    }
}
