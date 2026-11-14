namespace RerunXR.Presentation
{
    /// <summary>Known control facts have translated app copy; unexpected backend diagnostics remain intact.</summary>
    public static class Go2DemoStatusCopy
    {
        public static string Message(string reason)
        {
            switch(reason)
            {
                case "Resuming operation…":return UiLocalization.Text("Resuming operation…");
                case "Stopped · Resume operation":return UiLocalization.Text("Stopped · Resume operation");
                case "Waiting for robot recovery…":return UiLocalization.Text("Waiting for robot recovery…");
                case "Waiting for fresh robot safety status…":return UiLocalization.Text("Waiting for fresh robot safety status…");
                case "Resume failed. Try again when safe.":return UiLocalization.Text("Resume failed. Try again when safe.");
                case "Resume timed out. Check robot status and try again.":return UiLocalization.Text("Resume timed out. Check robot status and try again.");
                case "Stop changed. Review robot status before resuming.":return UiLocalization.Text("Stop changed. Review robot status before resuming.");
                case "Operation resumed. Select a destination.":return UiLocalization.Text("Operation resumed. Select a destination.");
                case "Navigation completed · looking for marker":return UiLocalization.Text("Navigation complete. Looking for Go2…");
                case "Navigation failed · looking for marker":return UiLocalization.Text("Navigation failed. Looking for Go2…");
                case "Robot stopped · looking for marker":return UiLocalization.Text("Robot stopped. Looking for Go2…");
                case "Navigation changed by another controller":return UiLocalization.Text("Navigation changed by another controller.");
                case "Headset tracking unavailable. Hold still to continue.":return UiLocalization.Text("Headset tracking unavailable. Hold still to continue.");
                case "Robot moving":return UiLocalization.Text("Robot moving");
                case "Waiting for a fresh Go2 sighting…":return UiLocalization.Text("Waiting for a fresh Go2 sighting…");
                case "Stopping robot…":return UiLocalization.Text("Stopping robot…");
                case "Navigation submitted":return UiLocalization.Text("Navigation submitted");
                case "Checking destination…":return UiLocalization.Text("Checking destination…");
                case "Confirm destination":return UiLocalization.Text("Confirm destination");
                case "Ready":return UiLocalization.Text("Ready");
                case "Robot not ready":return UiLocalization.Text("Robot not ready");
                case "Go2 demo unavailable":return UiLocalization.Text("Go2 demo unavailable");
                case "Destination cancelled":return UiLocalization.Text("Destination cancelled");
                case "Destination request failed":return UiLocalization.Text("Destination request failed");
                case "Goal submission uncertain · Stop before retry":return UiLocalization.Text("Goal submission uncertain. Stop before retrying.");
                case "Destination rejected":return UiLocalization.Text("Destination rejected");
                case "Goal rejected":return UiLocalization.Text("Goal rejected");
                case "Request timed out · Stop before retry":return UiLocalization.Text("Request timed out. Stop before retrying.");
                case "Destination expired · select again":return UiLocalization.Text("Destination expired. Select it again.");
                case "Workspace hidden · stopping robot…":return UiLocalization.Text("Workspace hidden. Stopping robot…");
                case "Robot source changed":case "Recording changed":return UiLocalization.Text("Robot source changed");
                case "Connection closed":return UiLocalization.Text("Connection closed");
                default:return reason;
            }
        }
    }
}
