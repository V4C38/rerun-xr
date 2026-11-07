#if UNITY_EDITOR
using System;
using UnityEngine;
namespace RerunXR.Presentation {
 [DefaultExecutionOrder(32000)] public sealed class ReviewCaptureFrameDriver:MonoBehaviour {
  public Action CaptureTick;
  void LateUpdate(){CaptureTick?.Invoke();}
 }
}
#endif
