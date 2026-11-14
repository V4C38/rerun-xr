"""Post-submit render callbacks must submit their new fence before publishing it."""
from pathlib import Path
import unittest

ROOT=Path(__file__).resolve().parents[1]
class GpuFenceRetirement(unittest.TestCase):
 def test_camera_end_fence_is_submitted_before_queued_reads_are_published(self):
  source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/PointRenderer.cs').read_text()
  block=source[source.index('void RetireScriptablePointDraws('):source.index('void BindLod(')]
  steps=['commands.CreateGraphicsFence(', 'context.ExecuteCommandBuffer(commands)', 'context.Submit()', 'Residency.CompletePointDraws(fence)', 'PoseResources.CompleteReads(fence)']
  positions=[block.index(step) for step in steps]
  self.assertEqual(positions,sorted(positions))
  self.assertEqual(block.count('context.Submit()'),1)
  final=block[block.index('finally'):]
  self.assertNotIn('CompletePointDraws(',final)
  self.assertNotIn('CompleteReads(',final)
 def test_source_reset_does_not_forget_pending_physical_gpu_reads(self):
  source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/GpuResidency.cs').read_text()
  reset=source[source.index('public void ResetSource()'):source.index('public void Dispose()')]
  self.assertIn('pointPolicy.Clear()',reset)
  self.assertNotIn('pointReads.Clear()',reset)
  self.assertNotIn('queuedPointReads.Clear()',reset)
if __name__=='__main__':unittest.main()
