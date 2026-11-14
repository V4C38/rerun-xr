using System;
namespace RerunXR.Presentation
{
    /// <summary>Actionable app copy for expected detection misses; unexpected diagnostics remain visible.</summary>
    public static class Go2CameraStatusCopy
    {
        public static string Message(string reason)
        {
            switch(reason)
            {
                case "Camera upload limited to5Hz":case "Camera upload limited to 5 Hz":case "Capture generation retired":case "Tracking or camera reference changed; reacquire":
                    return UiLocalization.Text("Looking for the stationary Go2…");
                case "marker_too_small":return UiLocalization.Text("Move closer to the Go2 marker.");
                case "no_marker":case "wrong_marker":return UiLocalization.Text("Look at the Go2 marker.");
                case "duplicate_marker":return UiLocalization.Text("Keep one Go2 marker in view.");
                case "clipped_marker":return UiLocalization.Text("Keep the whole Go2 marker in view.");
                case "pnp_failed":case "invalid_pose":case "reprojection":case "gravity_tilt":case "invalid_heading":
                case "Waiting for stable stationary robot sightings":return UiLocalization.Text("Hold your view steady while Go2 is stationary.");
                case "Allow camera access to find Go2.":return UiLocalization.Text("Allow camera access to find Go2.");
                case "Fresh exposure-time tracking is unavailable.":return UiLocalization.Text("Tracking lost. Hold still to find Go2 again.");
                case "Robot camera timed out":return UiLocalization.Text("Camera connection timed out. Reconnecting…");
                case "Detector unavailable; restarting":case "Go2 detector restarting":return UiLocalization.Text("The Go2 detector is restarting. Keep the robot stationary.");
                case "Camera not connected":return UiLocalization.Text("Connecting the Go2 camera…");
                case "Finding stationary Go2":case "Reacquiring stationary Go2":case "Camera observation unavailable":case null:
                    return UiLocalization.Text("Looking for the stationary Go2…");
                case "Stationary Go2 found":return UiLocalization.Text("Go2 found. Select its outline to show the workspace.");
                default:return reason;
            }
        }
    }
}
