#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Observes the real narrator DSP input without modifying its samples or the mixed output.</summary>
    public sealed class ReviewNarrationAudioTap : MonoBehaviour
    {
        public sealed class Block
        {
            public int CaptureFrame, Channels;
            public double DspSeconds;
            public float[] Samples;
        }
        readonly ConcurrentQueue<Block> blocks=new ConcurrentQueue<Block>();
        int captureFrame,queued,dropped;
        public int DroppedBlocks=>Volatile.Read(ref dropped);
        public void BeginFrame(int frame)=>Volatile.Write(ref captureFrame,frame);
        void OnAudioFilterRead(float[] data,int channels)
        {
            if(Interlocked.Increment(ref queued)>256){Interlocked.Decrement(ref queued);Interlocked.Increment(ref dropped);return;}
            var copy=new float[data.Length];Array.Copy(data,copy,data.Length);
            blocks.Enqueue(new Block{CaptureFrame=Volatile.Read(ref captureFrame),Channels=channels,DspSeconds=AudioSettings.dspTime,Samples=copy});
        }
        public void Drain(Action<Block> consume)
        {while(blocks.TryDequeue(out var block)){Interlocked.Decrement(ref queued);consume(block);}}
    }
}
#endif
