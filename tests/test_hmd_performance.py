import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('hmd_performance',Path(__file__).resolve().parents[1]/'scripts/verify-hmd-performance.py')
module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)

class HmdPerformanceTests(unittest.TestCase):
    def sample(self,frame,values,**extra):
        state=dict(frame=frame,realtime=frame,focused=True,ready=True,workspace_visible=True,mode='playing',performance_probe='playback:go2-moving:3',frame_intervals_ms=values)
        state.update(extra)
        return dict(pid='123',state=state)
    def test_app_intervals_not_compositor_refresh(self):
        report=module.summarize([self.sample(1,[22.3]*45)])
        self.assertEqual(report['result'],'targets_unmet')
        self.assertLess(report['phases']['playback:go2-moving:3']['application_fps'],45)
    def test_duplicate_and_unfocused_observations_excluded(self):
        sample=self.sample(1,[11.1]*90)
        report=module.summarize([sample,sample,self.sample(2,[100],focused=False),self.sample(3,[200],performance_probe='loading:go2-moving')])
        self.assertEqual(report['phases']['playback:go2-moving:3']['frames'],90)
    def test_hidden_workspace_is_not_visualization_evidence(self):
        self.assertEqual(module.summarize([self.sample(1,[11.1]*90,workspace_visible=False)])['result'],'unavailable')
    def test_unavailable_not_passed(self):
        self.assertEqual(module.summarize([self.sample(1,[])])['result'],'unavailable')
    def test_tail_stalls_fail_even_with_good_average(self):
        report=module.summarize([self.sample(1,[5]*90+[30]*10)])
        self.assertEqual(report['result'],'targets_unmet')
        self.assertEqual(report['phases']['playback:go2-moving:3']['p99_ms'],30)

    def test_high_speed_lag_uses_exact_integer_clock_difference(self):
        report=module.summarize([self.sample(1,[11.1]*90,timeline_time_type='temporal',playback_speed=3,cursor=str(10**18),presented_cursor=str(10**18-300000000)),self.sample(2,[11.1]*90,timeline_time_type='temporal',playback_speed=3,cursor=str(10**18+3000000000),presented_cursor=str(10**18+2700000000))])
        phase=report['phases']['playback:go2-moving:3']
        self.assertAlmostEqual(phase['presentation_lag_p95_wall_ms'],100)
        self.assertEqual(phase['effective_clock_speed_median'],3)
        self.assertTrue(phase['meets_high_speed_lag'])
    def test_fast_display_does_not_hide_stale_playback(self):
        report=module.summarize([self.sample(1,[11.1]*90,timeline_time_type='temporal',playback_speed=3,cursor=str(10**18),presented_cursor=str(10**18-1500000000))])
        self.assertEqual(report['result'],'targets_unmet')

    def test_missing_high_speed_phase_cannot_qualify(self):
        self.assertIn('playback:go2-moving:10',module.missing_benchmark_phases(['paused:go2-moving','playback:go2-moving:1'],'go2-moving'))
    def test_static_recording_requires_static_and_pause(self):
        self.assertEqual(module.missing_benchmark_phases(['paused:dicom-mri','static:dicom-mri:1'],'dicom-mri'),[])
    def test_full_run_requires_soak(self):
        self.assertIn('soak:go2-moving:3',module.missing_benchmark_phases([]))
