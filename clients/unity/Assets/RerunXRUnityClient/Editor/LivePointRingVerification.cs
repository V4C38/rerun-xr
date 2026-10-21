using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Actual fixed GPU arena writes/readback using production residency.
    /// Synthetic allocation regression; no headset throughput claim.</summary>
    public static class LivePointRingVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Live GPU ring: "+message);}
        static byte[] Frame(ulong id){using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);writer.Write(Encoding.ASCII.GetBytes("PNTS"));writer.Write((ushort)0);writer.Write((ushort)0);writer.Write(id);writer.Write((uint)1);writer.Write((uint)60);for(int a=0;a<3;a++)writer.Write((float)id);for(int a=0;a<3;a++)writer.Write((float)id);for(int a=0;a<3;a++)writer.Write(0f);writer.Write((uint)1);writer.Write((uint)1);writer.Write(.05f);for(int a=0;a<4;a++)writer.Write((ushort)0);writer.Write((uint)0xff00ff00);return stream.ToArray();}
        static void Exact(GpuResidency gpu,ulong id,byte[] frame){Need(gpu.TryPointSlot(id,out var slot),"required blob has no slot");var words=new uint[(frame.Length-BinaryHeader.Size)/4];gpu.Arena.GetData(words,0,(int)slot*GpuResidency.SlotBytes/4,words.Length);var actual=new byte[words.Length*4];Buffer.BlockCopy(words,0,actual,0,actual.Length);Need(actual.SequenceEqual(frame.Skip(BinaryHeader.Size)),"GPU slot contains a different immutable scan");}
        public static void Run()
        {
            var deadline=DateTime.UtcNow.AddMinutes(2);
            var steps=Verify(report=>{var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m4-next","live-ring-verification.json");Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllText(output,report.ToString());});
            UnityEditor.EditorApplication.CallbackFunction tick=null;
            tick=()=>{try{if(DateTime.UtcNow>deadline)throw new TimeoutException("GPU ring verification deadline");if(steps.MoveNext())return;UnityEditor.EditorApplication.update-=tick;steps.Dispose();UnityEditor.EditorApplication.Exit(0);}catch(Exception error){UnityEditor.EditorApplication.update-=tick;steps.Dispose();Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}};
            UnityEditor.EditorApplication.update+=tick;
        }
        public static System.Collections.Generic.IEnumerator<object> Verify(Action<JObject> complete)
        {
            Need(SystemInfo.supportsGraphicsFence,"GPU fences required for live ring");
            using var gpu=new GpuResidency(6*GpuResidency.SlotBytes);gpu.ConfigureLivePointSlots(2);var cache=new BlobCache(1024*1024);var frames=new Dictionary<ulong,byte[]>();
            Action<ulong> add=id=>{var bytes=Frame(id);frames[id]=bytes;cache.Add(id,bytes);};foreach(var id in new ulong[]{10000,10001,1,2,3})add(id);
            Need(gpu.ApplyPoints(new ulong[]{10000,10001,1,2},new ulong[]{1,2},cache,4096),"initial complete scan upload failed");gpu.TryPointSlot(10000,out var static0);gpu.TryPointSlot(10001,out var static1);gpu.TryPointSlot(1,out var prior);
            gpu.QueuePointDraws();Need(!gpu.ApplyPoints(new ulong[]{10000,10001,2,3},new ulong[]{2,3},cache,4096),"overwrote a queued camera draw before post-render fence");Need(gpu.TryPointSlot(1,out var retained)&&retained==prior,"queued previous scan was evicted");Exact(gpu,1,frames[1]);
            gpu.CompletePointDraws();Exact(gpu,2,frames[2]);
            while(!gpu.ApplyPoints(new ulong[]{10000,10001,2,3},new ulong[]{2,3},cache,4096))yield return null;
            int checks=0;for(ulong frame=4;frame<132;frame++){
                add(frame);var live=new[]{frame-1,frame};var required=new[]{10000UL,10001UL,frame-1,frame};
                Need(gpu.ApplyPoints(required,live,cache,4096),"round-robin stopped admitting complete visible window");foreach(var id in required){Exact(gpu,id,frames[id]);checks++;}
                Need(gpu.LivePointSlotCount==2&&gpu.PointResidentCount<=6,"ring residency escaped fixed arena");Need(gpu.TryPointSlot(10000,out var a)&&a==static0&&gpu.TryPointSlot(10001,out var b)&&b==static1,"live replacement displaced static presence");
            }
            // A complete three-scan accumulation grows the region inside the same
            // arena; all existing IDs retain their exact physical bytes.
            add(132);Need(gpu.ApplyPoints(new ulong[]{10000,10001,130,131,132},new ulong[]{130,131,132},cache,4096),"visible accumulation failed bounded ring growth");Need(gpu.LivePointSlotCount==3,"accumulation region did not grow");foreach(var id in new ulong[]{10000,10001,130,131,132})Exact(gpu,id,frames[id]);
            Need(!gpu.ApplyPoints(new ulong[]{10000,10001,130,131,132,999},new ulong[]{130,131,132,999},cache,4096),"missing blob was fabricated");foreach(var id in new ulong[]{10000,10001,130,131,132})Exact(gpu,id,frames[id]);
            complete(new JObject{{"result","passed"},{"synthetic",true},{"hardware_verified",false},{"arena_slots",6},{"default_configured_live_slots",32},{"test_live_slots",2},{"bounded_accumulation_slots",3},{"scan_updates",128},{"exact_gpu_payload_checks",checks+10},{"static_slots_preserved",true},{"queued_draw_pins",true},{"missing_blob_wait",true},{"evictions",gpu.PointEvictions}});
        }
    }
}
