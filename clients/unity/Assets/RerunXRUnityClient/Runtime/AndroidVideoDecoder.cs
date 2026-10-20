using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Owner-thread JNI adapter. Java owns the bounded worker and direct Y/UV leases.</summary>
    public sealed class AndroidVideoDecoder:IVideoDecoder
    {
        readonly AndroidJavaObject decoder;readonly VideoStreamConfiguration config;
        public event Action<ulong> SampleConsumed;
        public AndroidVideoDecoder(VideoStreamConfiguration configuration,int pixels)
        {
            config=configuration;decoder=new AndroidJavaObject("com.rerunxr.video.VideoDecoder",(int)config.Codec,config.Width,config.Height,pixels,config.Csd0,config.Csd1,config.ColorMatrix=="bt601"?1:config.ColorMatrix=="bt709"?2:0,config.FullRange.HasValue?(config.FullRange.Value?1:0):-1);
        }
        public bool Enqueue(VideoSample sample)=>decoder.Call<bool>("enqueue",unchecked((long)sample.Header.BlobId),sample.Pts,config.DecoderMicroseconds(sample.Pts),sample.Keyframe,sample.Data);
        public void End()=>decoder.Call("end");
        public string Error{get{var value=decoder.Call<string>("error");return string.IsNullOrEmpty(value)?null:value;}}
        public bool Drained=>decoder.Call<bool>("drained");
        public unsafe bool TryAcquire(out DecodedVideoFrame frame)
        {
            var consumed=decoder.Call<long[]>("consumed");if(consumed!=null)foreach(var id in consumed)SampleConsumed?.Invoke(unchecked((ulong)id));
            var slot=decoder.Call<int>("acquire");frame=null;if(slot<0)return false;
            using(var y=decoder.Call<AndroidJavaObject>("y",slot))using(var uv=decoder.Call<AndroidJavaObject>("uv",slot))
            frame=new DecodedVideoFrame{Token=slot,Width=decoder.Call<int>("width",slot),Height=decoder.Call<int>("height",slot),YStride=decoder.Call<int>("width",slot),UvStride=decoder.Call<int>("uvStride",slot),Pts=decoder.Call<long>("pts",slot),Matrix=decoder.Call<int>("matrix",slot),FullRange=decoder.Call<bool>("fullRange",slot)?1:0,MetadataKnown=decoder.Call<bool>("metadataKnown",slot),Y=(IntPtr)AndroidJNI.GetDirectBufferAddress(y.GetRawObject()),UV=(IntPtr)AndroidJNI.GetDirectBufferAddress(uv.GetRawObject())};
            return true;
        }
        public void Release(DecodedVideoFrame frame){if(frame!=null)decoder.Call("release",frame.Token);}
        public void Dispose(){decoder.Call("close");decoder.Dispose();}
    }
}
