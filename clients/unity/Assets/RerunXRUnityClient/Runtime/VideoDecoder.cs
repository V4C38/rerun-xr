using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public static class VideoDecoderCapabilities
    {
        [DllImport("rerun_video_decoder")]static extern int rv_video_supported();
        public static string[] GetSupportedCodecs(int width=1280,int height=720)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var plugin=new UnityEngine.AndroidJavaClass("com.rerunxr.video.VideoDecoder"))return plugin.CallStatic<string[]>("supportedCodecs",width,height);
#else
            try{var mask=rv_video_supported();var result=new List<string>();var names=new[]{"h264","h265","av1","vp8","vp9"};for(int i=0;i<names.Length;i++)if((mask&(1<<i))!=0)result.Add(names[i]);return result.ToArray();}catch(DllNotFoundException){return Array.Empty<string>();}catch(EntryPointNotFoundException){return Array.Empty<string>();}
#endif
        }
    }
    public sealed class DecodedVideoFrame
    {
        public int Token,Width,Height,YStride,UvStride,Matrix,FullRange;
        public bool MetadataKnown;
        public long Pts;
        public IntPtr Y,UV;
    }
    public static class VideoColor
    {
        // Pinned FFmpeg assumes BT.601 limited when source metadata is absent, including HD sources.
        public static void Resolve(VideoStreamConfiguration config,DecodedVideoFrame frame,out int matrix,out int range,out bool known)
        {
            matrix=frame.Matrix!=0?frame.Matrix:config.ColorMatrix=="bt709"?2:1;
            range=frame.FullRange>=0?frame.FullRange:config.FullRange==true?1:0;
            known=(frame.Matrix!=0||config.ColorMatrix!="unspecified")&&(frame.FullRange>=0||config.FullRange.HasValue);
        }
    }
    public interface IVideoDecoder:IDisposable
    {
        event Action<ulong> SampleConsumed;
        bool Enqueue(VideoSample sample);
        void End();
        bool TryAcquire(out DecodedVideoFrame frame);
        void Release(DecodedVideoFrame frame);
        string Error{get;}
        bool Drained{get;}
    }
    /// <summary>Editor-only adapter; all codec calls except atomic lease release run on one worker.</summary>
    public sealed class SoftwareVideoDecoder:IVideoDecoder
    {
        const string Library="rerun_video_decoder";
        [StructLayout(LayoutKind.Sequential)] struct NativeFrame{public int token,width,height,yStride,uvStride,matrix,fullRange,known;public long pts;public IntPtr y,uv;}
        [DllImport(Library)]static extern IntPtr rv_video_create(int codec,int width,int height,int pixels,byte[] csd,int length,int denominator);
        [DllImport(Library)]static extern int rv_video_send(IntPtr decoder,byte[] bytes,int length,long pts,int key);
        [DllImport(Library)]static extern int rv_video_receive(IntPtr decoder,out NativeFrame frame);
        [DllImport(Library)]static extern void rv_video_release(IntPtr decoder,int token);
        [DllImport(Library)]static extern void rv_video_destroy(IntPtr decoder);
        [DllImport(Library)]static extern IntPtr rv_video_error(IntPtr decoder);
        readonly object gate=new object();readonly Queue<VideoSample> inputs=new Queue<VideoSample>();readonly Queue<DecodedVideoFrame> outputs=new Queue<DecodedVideoFrame>();
        readonly AutoResetEvent wake=new AutoResetEvent(false);readonly Thread worker;readonly IntPtr handle;
        int inputBytes;bool ended,eosSent;volatile bool stopped,drained;volatile string error;
        public event Action<ulong> SampleConsumed;
        public string Error=>error;public bool Drained{get{lock(gate)return drained&&outputs.Count==0;}}
        public SoftwareVideoDecoder(VideoStreamConfiguration config,int maxPixels)
        {
            var csd=new byte[config.Csd0.Length+config.Csd1.Length];Buffer.BlockCopy(config.Csd0,0,csd,0,config.Csd0.Length);Buffer.BlockCopy(config.Csd1,0,csd,config.Csd0.Length,config.Csd1.Length);
            handle=rv_video_create((int)config.Codec,config.Width,config.Height,maxPixels,csd,csd.Length,config.Timescale<=int.MaxValue?(int)config.Timescale:1);
            if(handle==IntPtr.Zero)throw new InvalidOperationException("Editor video decoder initialization failed");
            worker=new Thread(Run){IsBackground=true,Name="Rerun video software decoder"};worker.Start();
        }
        public bool Enqueue(VideoSample sample){lock(gate){if(stopped||error!=null||ended) return false;var size=40+sample.Data.Length;if(inputs.Count>=32||size>8*1024*1024-inputBytes)return false;inputs.Enqueue(sample);inputBytes+=size;}wake.Set();return true;}
        public void End(){lock(gate)ended=true;wake.Set();}
        public bool TryAcquire(out DecodedVideoFrame frame){lock(gate){frame=outputs.Count>0?outputs.Dequeue():null;return frame!=null;}}
        public void Release(DecodedVideoFrame frame){if(frame==null)return;rv_video_release(handle,frame.Token);wake.Set();}
        void Run()
        {
            try{while(!stopped)
            {
                bool progress=false;
                var received=rv_video_receive(handle,out var raw);
                if(received<0)throw new InvalidOperationException(Marshal.PtrToStringAnsi(rv_video_error(handle)));
                if(received==2){drained=true;return;}
                if(received==1){lock(gate)outputs.Enqueue(new DecodedVideoFrame{Token=raw.token,Width=raw.width,Height=raw.height,YStride=raw.yStride,UvStride=raw.uvStride,Matrix=raw.matrix,FullRange=raw.fullRange,MetadataKnown=raw.known!=0,Pts=raw.pts,Y=raw.y,UV=raw.uv});progress=true;}
                // Never read ahead when every output lease is in use: bounded native pool applies pressure.
                VideoSample sample;bool sendEnd;lock(gate){sample=inputs.Count>0?inputs.Peek():null;sendEnd=ended&&sample==null&&!eosSent;}
                if(sample!=null){var sent=rv_video_send(handle,sample.Data,sample.Data.Length,sample.Pts,sample.Keyframe?1:0);if(sent<0)throw new InvalidOperationException(Marshal.PtrToStringAnsi(rv_video_error(handle)));if(sent==0){lock(gate){inputs.Dequeue();inputBytes-=40+sample.Data.Length;}SampleConsumed?.Invoke(sample.Header.BlobId);progress=true;}}
                else if(sendEnd){var sent=rv_video_send(handle,null,0,0,0);if(sent<0)throw new InvalidOperationException(Marshal.PtrToStringAnsi(rv_video_error(handle)));if(sent==0){eosSent=true;progress=true;}}
                if(!progress)wake.WaitOne(3);
            }}catch(Exception exception){error=exception.Message;}
        }
        public void Dispose(){if(stopped)return;stopped=true;wake.Set();worker.Join();rv_video_destroy(handle);wake.Dispose();}
    }
}
