import importlib.util, pathlib, unittest
from unittest.mock import patch
spec=importlib.util.spec_from_file_location("soak",pathlib.Path(__file__).with_name("verify-live-soak.py"));soak=importlib.util.module_from_spec(spec);spec.loader.exec_module(soak)
LIMIT=1024*1024*1024
def status(charged=100,peak=200,limit=LIMIT):return {"summary":{"memory":{"charged_bytes":charged,"peak_bytes":peak,"limit_bytes":limit},"clients":[{},{}]}}
class StatusTests(unittest.IsolatedAsyncioTestCase):
 async def test_transport_timeout_is_explicit_unknown_not_fabricated_zero(self):
  with patch.object(soak,"json_url",side_effect=TimeoutError):
   observed,memory,errors=await soak.sampled_status("http://owned-loopback",attempts=3)
  self.assertIsNone(observed);self.assertIsNone(memory);self.assertEqual(errors,["TimeoutError"]*3)
 async def test_busy_and_timeout_recover_to_authoritative_measurement(self):
  expected=status()
  with patch.object(soak,"json_url",side_effect=[TimeoutError(),status(0,0,0),expected]):
   observed,memory,errors=await soak.sampled_status("http://owned-loopback",attempts=3)
  self.assertEqual(memory,expected["summary"]["memory"]);self.assertEqual(errors,["TimeoutError","source_meter_busy"])
 async def test_all_busy_does_not_publish_zero_as_memory(self):
  with patch.object(soak,"json_url",return_value=status(0,0,0)):
   observed,memory,errors=await soak.sampled_status("http://owned-loopback",attempts=2)
  self.assertIsNone(memory);self.assertEqual(len(errors),2);self.assertEqual(len(observed["summary"]["clients"]),2)
 async def test_real_overbudget_still_fails(self):
  with patch.object(soak,"json_url",return_value=status(LIMIT+1,LIMIT+1)):
   with self.assertRaises(AssertionError):await soak.sampled_status("http://owned-loopback")
if __name__=="__main__":unittest.main()
