#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Editor
{
    public static class VideoDecoderVerification
    {
        public static void VerifyAndExit(){try{Verify();VideoRenderingVerification.Verify();UnityEditor.EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}}
        public static void Verify()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/video-yuv/bframes-editor.json"))));
            var config=VideoStreamConfiguration.Read(new JObject{{"stream_id",1},{"entity_idx",1},{"view_id",2},{"codec","h264"},{"width",32},{"height",24},{"timescale",90000},{"pts_origin",0},{"target_pts",82500},{"csd0",fixture["csd"]}});
            VideoColor.Resolve(config,new DecodedVideoFrame{Width=1920,Height=1200,Matrix=0,FullRange=-1},out var inferredMatrix,out var inferredRange,out var known);
            if(inferredMatrix!=1||inferredRange!=0||known)throw new InvalidOperationException("Missing HD metadata must match pinned FFmpeg601limited inference");
            VideoColor.Resolve(config,new DecodedVideoFrame{Width=1920,Height=1200,Matrix=2,FullRange=1},out inferredMatrix,out inferredRange,out known);
            if(inferredMatrix!=2||inferredRange!=1||!known)throw new InvalidOperationException("Known decoder metadata must take precedence");
            var acknowledged=new HashSet<ulong>();var expected=(JArray)fixture["frames"];var decoded=0;
            using(var decoder=new SoftwareVideoDecoder(config,921600))
            {
                decoder.SampleConsumed+=id=>{lock(acknowledged)acknowledged.Add(id);};
                uint ordinal=0;foreach(var packet in fixture["packets"])
                {
                    var data=Convert.FromBase64String((string)packet["data"]);byte[] bytes;using(var memory=new MemoryStream())using(var writer=new BinaryWriter(memory)){writer.Write(new byte[]{86,83,77,80});writer.Write((ushort)1);writer.Write((ushort)0);writer.Write((1UL<<32)|++ordinal);writer.Write(1u);writer.Write((uint)(16+data.Length));writer.Write(1u);writer.Write((byte)0);writer.Write(packet["key"].Value<bool>()?(byte)1:(byte)0);writer.Write((ushort)0);writer.Write(packet["pts"].Value<long>());writer.Write(data);bytes=memory.ToArray();}if(!decoder.Enqueue(new VideoSample(bytes)))throw new InvalidOperationException("Synthetic bounded video input unexpectedly full");
                }
                decoder.End();var deadline=DateTime.UtcNow.AddSeconds(15);
                while(DateTime.UtcNow<deadline)
                {
                    if(decoder.Error!=null)throw new InvalidOperationException(decoder.Error);
                    while(decoder.TryAcquire(out var frame))
                    {
                        try{if(decoded>=expected.Count||frame.Pts!=expected[decoded]["pts"].Value<long>())throw new InvalidOperationException("Software decoder changed original PTS/order");var yBytes=frame.Width*frame.Height;var bytes=new byte[yBytes+frame.UvStride*((frame.Height+1)/2)];Marshal.Copy(frame.Y,bytes,0,yBytes);Marshal.Copy(frame.UV,bytes,yBytes,bytes.Length-yBytes);using(var hash=SHA256.Create()){var sha=BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();if(sha!=(string)expected[decoded]["sha256"])throw new InvalidOperationException("Software decoder planes differ from independent ffmpeg NV12 frame "+decoded);}decoded++;}finally{decoder.Release(frame);}
                    }
                    if(decoder.Drained)break;Thread.Sleep(2);
                }
                if(!decoder.Drained||decoded!=expected.Count)throw new InvalidOperationException("Software video decoder did not flush all frames");lock(acknowledged)if(acknowledged.Count!=ordinal)throw new InvalidOperationException("Encoded sample acknowledgements lost");
            }
            Debug.Log($"RERUN_XR_VIDEO_EDITOR_DECODER_PASS frames={decoded} exact_source_pts=true independent_NV12_hashes=true sample_credits=true EOF=true missing_HD_metadata=601limited_inferred");
        }
    }
}
#endif
