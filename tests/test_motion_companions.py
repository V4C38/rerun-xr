"""Stable joint identity must survive independent spatial point-tile permutations."""
import importlib.util
from pathlib import Path
import unittest
spec=importlib.util.spec_from_file_location('motion_companions',Path(__file__).resolve().parents[1]/'scripts/prepare-motion-companions.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

class MotionCompanions(unittest.TestCase):
    def fixture(self,offset=0):
        joints=[m.pose([i*.01,offset+i*.002,i*.003]) for i in range(21)]
        bones=[joints[i] for chain in m.HAND_CHAINS for a,b in zip(chain,chain[1:]) for i in (a,b)]
        return joints,bones
    def test_independent_point_permutations_follow_joint_identity(self):
        a,bones=self.fixture();b,next_bones=self.fixture(.02)
        first=list(reversed(range(21)));last=list(range(7,21))+list(range(7))
        wire_a=[a[i] for i in first];wire_b=[b[i] for i in last]
        slots_a=m.hand_slots(wire_a,bones);slots_b=m.hand_slots(wire_b,next_bones)
        self.assertEqual(slots_a,first);self.assertEqual(slots_b,last)
        poses,vertices=m.joint_pairs(wire_a,wire_b,slots_a,slots_b)
        for wire_index,(joint,*_) in enumerate(vertices):
            self.assertEqual(poses[joint][:10],wire_a[wire_index]);self.assertEqual(poses[joint][10:],b[joint])
    def test_missing_ambiguous_or_inconsistent_joints_hold(self):
        joints,bones=self.fixture()
        self.assertIsNone(m.hand_slots(joints[:-1],bones))
        duplicate=[p[:] for p in joints];duplicate[1]=duplicate[0][:]
        self.assertIsNone(m.hand_slots(duplicate,bones))
        bad=[p[:] for p in bones];bad[8][0]+=1
        self.assertIsNone(m.hand_slots(joints,bad))
        self.assertIsNone(m.joint_pairs(joints,joints,None,list(range(21))))
if __name__=='__main__':unittest.main()
