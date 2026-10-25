#!/usr/bin/env python3
"""Receipt classification tests; generated observations are never runtime evidence."""
import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('fluidity',Path(__file__).with_name('summarize-fluidity.py'))
module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)

class FluidityReceiptTests(unittest.TestCase):
    def proof(self, frames, **phase_values):
        phase=dict(label='full_interval',requested_speed=1,start_cursor='0',end_cursor='30000000000',source_seconds=30,wall_seconds=30,buffering_seconds=0,frames=frames)
        phase.update(phase_values)
        return dict(result='completed',correctness_result='passed',pause_latency_ms=1,phases=[phase])

    def test_query_anchor_is_not_a_camera_epoch(self):
        epochs=[dict(t=0,source_t=0,blob='7'),dict(t=100000000,source_t=100000000,blob='8')]
        frames=[dict(blob='7',clock_cursor='95000000',presented_scene_cursor='50000000',camera_query_sample_time='90000000',wall_seconds=0),dict(blob='8',clock_cursor='210000000',presented_scene_cursor='100000000',camera_query_sample_time='200000000',wall_seconds=.1)]
        report=module.summarize(self.proof(frames),(0,30000000000),epochs)
        self.assertEqual(report['phases'][0]['resolved_camera_epochs'],2)
        self.assertAlmostEqual(report['phases'][0]['presented_source_rate'],1)
        self.assertEqual(report['result'],'targets_unmet')

    def test_resource_reappearance_is_a_new_epoch(self):
        epochs=[dict(t=t,source_t=t,blob=blob) for t,blob in [(0,'7'),(100000000,'8'),(200000000,'7')]]
        frames=[dict(blob=blob,clock_cursor=str(t),presented_scene_cursor=str(t),wall_seconds=t/1e9) for t,blob in [(0,'7'),(100000000,'8'),(200000000,'7')]]
        report=module.summarize(self.proof(frames),(0,30000000000),epochs)
        self.assertEqual(report['phases'][0]['resolved_camera_epochs'],3)
        self.assertEqual(report['phases'][0]['presented_expected_fraction'],1)

    def test_future_or_unknown_resource_cannot_count_as_presented(self):
        epochs=[dict(t=100000000,source_t=100000000,blob='7')]
        frames=[dict(blob='7',clock_cursor='0',wall_seconds=0),dict(blob='99',clock_cursor='200000000',wall_seconds=.2)]
        report=module.summarize(self.proof(frames),(0,30000000000),epochs)
        self.assertEqual(report['phases'][0]['unresolved_presentations'],2)
        self.assertEqual(report['phases'][0]['presented_expected_fraction'],0)

    def test_correctness_and_single_run_do_not_qualify_full_suite(self):
        epochs=[dict(t=0,source_t=0,blob='7'),dict(t=30000000000,source_t=30000000000,blob='8')]
        frames=[dict(blob=e['blob'],clock_cursor=str(e['t']),wall_seconds=e['t']/1e9) for e in epochs]
        proof=self.proof(frames);report=module.summarize(proof,(0,30000000000),epochs)
        self.assertTrue(report['phases'][0]['warm_1x_target_passed'])
        self.assertFalse(report['performance_target_passed'])
        proof['correctness_result']='failed';self.assertEqual(module.summarize(proof,(0,30000000000),epochs)['result'],'failed')

    def test_complete_suite_requires_every_rate_and_pause_and_three_warm_runs(self):
        epochs=[dict(t=0,source_t=0,blob='7'),dict(t=30000000000,source_t=30000000000,blob='8')]
        phases=[]
        for rate in [1,1,1,.5,2,3,5,10]:
            wall=30/rate
            frames=[dict(blob=e['blob'],clock_cursor=str(e['t']),wall_seconds=e['t']/1e9/rate) for e in epochs]
            phases.append(self.proof(frames,requested_speed=rate,wall_seconds=wall)['phases'][0])
        proof=dict(result='completed',correctness_result='passed',pause_latency_ms=1,phases=phases)
        self.assertTrue(module.summarize(proof,(0,30000000000),epochs)['performance_target_passed'])
        proof['pause_latency_ms']=251
        self.assertFalse(module.summarize(proof,(0,30000000000),epochs)['performance_target_passed'])
        proof['pause_latency_ms']=1;phases[0]['buffering_seconds']=2
        self.assertFalse(module.summarize(proof,(0,30000000000),epochs)['performance_target_passed'])

if __name__=='__main__':unittest.main()
