#!/usr/bin/env python3
"""Supplemental oracle unit checks. These events are not authentic recording evidence."""
import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('ros_verify',Path(__file__).with_name('verify-ros-replay.py'))
module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)

class LifecycleOracleTests(unittest.TestCase):
    def oracle(self, descriptions):
        oracle=object.__new__(module.MarkerOracle)
        oracle.events=[]
        for ordinal,(time,action,topic,namespace,key,lifetime) in enumerate(descriptions):
            event=dict(log_time=time,action=action,topic=topic,namespace=namespace,id=key,lifetime=lifetime,ordinal=ordinal)
            event['path']=module.path_key(event);oracle.events.append(event)
        return oracle

    def test_replacement_invalidates_old_expiry_and_preserves_exact_i64(self):
        t=1792330200551222000
        oracle=self.oracle([(t,0,'/m','a',1,20),(t+10,0,'/m','a',1,30)])
        boundaries=oracle.lifecycle_boundaries()
        self.assertEqual(len(boundaries),1)
        self.assertEqual(boundaries[0]['cursors'],[t+39,t+40,t+41])
        self.assertEqual(boundaries[0]['source_event'],1)
        self.assertEqual(len(oracle.active(t+39)),1)
        self.assertEqual(oracle.active(t+40),{})
        self.assertEqual(len(oracle.active(t+11)),1) # reverse query after expiry remains exact

    def test_deleteall_is_topic_scoped_and_namespace_scoped_when_recorded(self):
        oracle=self.oracle([(0,0,'/m','a',1,0),(0,0,'/m','b',2,0),(0,0,'/other','a',1,0),(10,3,'/m','a',0,0),(20,3,'/m','',0,0)])
        cases=oracle.lifecycle_boundaries()
        self.assertEqual([len(c['affected']) for c in cases],[1,1])
        self.assertEqual(len(oracle.active(9)),3)
        self.assertEqual(len(oracle.active(10)),2)
        self.assertEqual(len(oracle.active(20)),1)
        self.assertEqual(next(iter(oracle.active(20).values()))['topic'],'/other')

    def test_missing_or_mismatched_original_receipt_cannot_qualify(self):
        oracle=self.oracle([(0,0,'/m','',1,10),(20,0,'/m','',2,0),(30,3,'/m','',0,0)])
        receipt=dict(classification='simulation',sha256='abc',source_url='https://publisher.example/source',provenance_url='https://publisher.example/provenance')
        self.assertTrue(module.lifecycle_missing(oracle,receipt,'abc'))
        receipt['classification']='real-world-recording'
        self.assertTrue(module.lifecycle_missing(oracle,receipt,'different'))
        self.assertEqual(module.lifecycle_missing(oracle,receipt,'abc'),[])
        # Receipt checks alone never publish acceptance; run() also requires public-wire comparisons.

    def test_unaffected_deleteall_and_superseded_lifetimes_do_not_qualify(self):
        oracle=self.oracle([(0,0,'/m','',1,10),(5,2,'/m','',1,0),(20,3,'/m','',0,0)])
        self.assertEqual(oracle.lifecycle_boundaries(),[])
        self.assertEqual(len(module.lifecycle_missing(oracle,None,'abc')),3)

    def test_coincident_actions_cannot_mask_broken_expiry_or_deleteall(self):
        for action in [0,2,3]:
            oracle=self.oracle([(0,0,'/m','',1,10),(10,action,'/m','',1,0)])
            self.assertEqual(oracle.lifecycle_boundaries(),[])
        oracle=self.oracle([(0,0,'/m','',1,0),(10,2,'/m','',1,0),(10,3,'/m','',0,0)])
        self.assertEqual(oracle.lifecycle_boundaries(),[])

if __name__=='__main__':unittest.main()
