using UnityEngine;
namespace RerunXR.Presentation {
 public static class PresentationTime {
  public static bool Capturing {get;set;}
  public static double CaptureSeconds {get;set;}
  public static float DeltaTime=>Capturing?1f/30:Time.unscaledDeltaTime;
  public static float Now=>Capturing?(float)CaptureSeconds:Time.unscaledTime;
  public static double NowAsDouble=>Capturing?CaptureSeconds:Time.unscaledTimeAsDouble;
  public static double Seconds=>Capturing?CaptureSeconds:Time.realtimeSinceStartupAsDouble;
 }
}
