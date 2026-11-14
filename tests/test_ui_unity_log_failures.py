"""Unity process exit zero is insufficient when shader/script compilation failed."""
import importlib.util
from pathlib import Path
import tempfile
import unittest

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('ui_verification',ROOT/'scripts/verify-ui.py')
ui=importlib.util.module_from_spec(spec);spec.loader.exec_module(ui)

class UnityLogFailureTests(unittest.TestCase):
    def test_shader_and_script_errors_are_failures(self):
        errors=["Shader error in 'Pick': type mismatch at Pick.compute(47) (on metal)",
                "Compute shader error in 'Pick': kernel compile failed",
                "Assets/Runtime/Panel.cs(12,4): error CS0246: Missing type",
                "Internal error communicating with the shader compiler"]
        self.assertEqual(ui.unity_log_errors('\n'.join(errors)),errors)
    def test_expected_licensing_and_shader_warnings_are_not_failures(self):
        benign="""[Licensing::Module] Error: Access token is unavailable; failed to update
Shader warning in 'Pick': use of potentially uninitialized variable (on metal)
Assets/Runtime/Panel.cs(12,4): warning CS0649: Field is never assigned
RERUN_XR_VOLUME_PASS
Exiting batchmode successfully now!"""
        self.assertEqual(ui.unity_log_errors(benign),[])
    def test_success_marker_does_not_mask_compiler_failure(self):
        with tempfile.TemporaryDirectory(prefix='rerunxr-unity-log-') as directory:
            log=Path(directory)/'render.log';log.write_text("RERUN_XR_VOLUME_PASS\nShader error in 'Pick': Metal compilation failed\nExiting batchmode successfully now!")
            with self.assertRaisesRegex(RuntimeError,'Unity compilation failed'):ui.require_clean_unity_log(log)
            log.write_text('RERUN_XR_VOLUME_PASS\nExiting batchmode successfully now!')
            ui.require_clean_unity_log(log)
