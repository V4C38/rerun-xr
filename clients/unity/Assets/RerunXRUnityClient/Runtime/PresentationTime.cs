using UnityEngine;
namespace RerunXR.Presentation {
 public static class PresentationTime {
  public static bool Capturing {get;set;}
  public static double CaptureSeconds {get;set;}
#if UNITY_EDITOR
  // The recorder admits frames before presentation Update. Backpressure freezes only
  // presentation time; realtime networking, tracking and input keep their normal updates.
  public static float CaptureFrameDeltaTime {get;set;}=1f/30;
  public static float DeltaTime=>Capturing?CaptureFrameDeltaTime:Time.unscaledDeltaTime;
#else
  public static float DeltaTime=>Capturing?1f/30:Time.unscaledDeltaTime;
#endif
  public static float Now=>Capturing?(float)CaptureSeconds:Time.unscaledTime;
  public static double NowAsDouble=>Capturing?CaptureSeconds:Time.unscaledTimeAsDouble;
  public static double Seconds=>Capturing?CaptureSeconds:Time.realtimeSinceStartupAsDouble;
 }
}
