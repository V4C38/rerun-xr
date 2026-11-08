using UnityEngine;
namespace RerunXR.Presentation
{
    public static class HighlightAnimation
    {
        public const float ShapeSeconds=.5f;
        public const float LeaderSeconds=.25f;
        public const float LabelSeconds=.3f;
        public const float EntranceSeconds=ShapeSeconds+LeaderSeconds+LabelSeconds;
        public static float Shape(float age)=>Mathf.Clamp01(age/ShapeSeconds);
        public static float Leader(float age)=>Mathf.Clamp01((age-ShapeSeconds)/LeaderSeconds);
        public static float Label(float age)=>Mathf.SmoothStep(0,1,(age-ShapeSeconds-LeaderSeconds)/LabelSeconds);
    }
}
