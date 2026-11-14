"""Capture must submit production procedural draws for its own camera render."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]


class ReviewCaptureSubmission(unittest.TestCase):
    def test_capture_submits_all_production_passes_after_camera_setup(self):
        source = (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Editor/Go2ReplayVerification.cs').read_text()
        capture = source[source.index('public static int Capture('):]
        steps = ['presenter.view.transform.LookAt(', 'presenter.view.targetTexture=target',
                 'presenter.RenderForReview()', 'var pointDrawPairs=presenter.points.LastDrawPairs',
                 'presenter.view.Render()', 'image.ReadPixels(', 'return pointDrawPairs']
        positions = [capture.index(step) for step in steps]
        self.assertEqual(positions, sorted(positions))
        # The spatial option ends before submission, so normal screenshots also submit.
        self.assertIn('presenter.view.fieldOfView=45;}', capture)
        self.assertNotIn('SendMessage("LateUpdate")', capture)

    def test_point_recordings_require_capture_draw_evidence(self):
        source = (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Editor/UiExamplesReplayVerification.cs').read_text()
        self.assertIn('if(source==0||source==2||source==3||source==5)Need(captureDrawPairs>0', source)
        self.assertIn('["capture_point_draw_pairs"]=captureDrawPairs', source)


if __name__ == '__main__':
    unittest.main()
