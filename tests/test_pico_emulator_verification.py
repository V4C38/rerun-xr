"""Prevent Android observation collection from falsely accepting missing evidence."""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location("pico_verify", Path(__file__).parents[1] / "scripts/verify-pico-emulator.py")
VERIFY = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(VERIFY)


class EmulatorEvidenceTests(unittest.TestCase):
    def test_diagnostics_are_read_as_adb_shell_on_pico(self):
        response = subprocess.CompletedProcess([], 0, '{"frame":12}', '')
        with patch.object(VERIFY, "adb", return_value=response) as adb:
            self.assertEqual(VERIFY.state("owned-emulator"), {"frame": 12})
        adb.assert_called_once_with("owned-emulator", "exec-out", "cat", VERIFY.STATE, check=False)

    def collect(self, current, logs="", ready=True, passthrough=False):
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary)
            args = argparse.Namespace(output=output, serial="owned-emulator", boot_timeout=1,
                                      apk=None, reverse_port=None, launch=False, status_url=None,
                                      seconds=0, capture=False, require_ready=ready,
                                      require_passthrough=passthrough)

            def adb(serial, *command, **kwargs):
                text = ""
                if command[:3] == ("shell", "getprop", "sys.boot_completed"): text = "1\n"
                elif command[:2] == ("shell", "pidof"): text = "123\n"
                elif command[0] == "logcat": text = logs
                return subprocess.CompletedProcess(command, 0, text, "")

            with patch.object(VERIFY, "adb", side_effect=adb), patch.object(VERIFY, "state", return_value=current), patch("builtins.print"):
                code = VERIFY.collect(args)
            return code, json.loads((output / "verification.json").read_text())

    def test_missing_android_diagnostics_cannot_pass_required_readiness(self):
        code, report = self.collect(None)
        self.assertEqual(code, 1)
        self.assertIn("Ready-state acceptance requires actual Android diagnostics", report["failures"])

    def test_missing_diagnostics_cannot_pass_passthrough(self):
        code, report = self.collect(None, ready=False, passthrough=True)
        self.assertEqual(code, 1)
        self.assertIn("Passthrough acceptance requires actual Android diagnostics", report["failures"])

    def test_passthrough_disabled_fails_connected_player(self):
        code, report = self.collect({"frame": 50, "ready": True, "passthrough": "unsupported"}, passthrough=True)
        self.assertEqual(code, 1)
        self.assertIn("Android passthrough is not enabled", report["failures"])

    def test_disconnected_player_cannot_pass(self):
        code, report = self.collect({"frame": 50, "ready": False})
        self.assertEqual(code, 1)
        self.assertIn("Android is not connected and ready", report["failures"])

    def test_render_failure_fails_even_when_connected(self):
        code, report = self.collect({"frame": 50, "ready": True, "presentation_error": True})
        self.assertEqual(code, 1)
        self.assertIn("Android reports a presentation failure", report["failures"])

    def test_crash_log_cannot_pass(self):
        code, report = self.collect({"frame": 50, "ready": True}, logs="FATAL EXCEPTION: UnityMain")
        self.assertEqual(code, 1)

    def test_observation_requires_visual_review_and_does_not_claim_hardware(self):
        code, report = self.collect({"frame": 50, "ready": True})
        self.assertEqual(code, 0)
        self.assertEqual(report["result"], "observed")
        self.assertTrue(report["visual_review_required"])
        self.assertFalse(report["hardware_verified"])

    def test_status_excludes_pairing_credentials(self):
        from io import BytesIO
        response = BytesIO(json.dumps({"pin": "secret", "pending": ["secret"], "identity": {}, "summary": {"memory": {"limit_bytes": 1024}, "clients": [{"token": "secret"}]}}).encode())
        with patch.object(VERIFY.urllib.request, "urlopen", return_value=response):
            result = VERIFY.host_status("http://127.0.0.1:19881")
        self.assertEqual(result, {"memory": {"limit_bytes": 1024}, "clients": 1})
        self.assertNotIn("secret", json.dumps(result))


if __name__ == "__main__":
    unittest.main()
