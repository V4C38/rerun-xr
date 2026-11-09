#if UNITY_EDITOR_OSX
using System;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Mutes only this batch Editor at the hardware boundary; captured DSP stays intact.</summary>
    [InitializeOnLoad]
    internal static class SilentBatchAudio
    {
        const string CoreAudio="/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
        [StructLayout(LayoutKind.Sequential)]struct Address {public uint selector,scope,element;public Address(uint selector){this.selector=selector;scope=0x676c6f62;element=0;}}
        [DllImport(CoreAudio)]static extern int AudioObjectGetPropertyData(uint id,ref Address address,uint qualifierSize,IntPtr qualifier,ref uint size,out uint data);
        [DllImport(CoreAudio)]static extern int AudioObjectSetPropertyData(uint id,ref Address address,uint qualifierSize,IntPtr qualifier,uint size,ref uint data);
        static double next;static bool failed,verified;
        static SilentBatchAudio(){if(!Application.isBatchMode)return;Mute();EditorApplication.update+=Tick;}
        static void Tick(){if(failed||EditorApplication.timeSinceStartup<next)return;next=EditorApplication.timeSinceStartup+1;Mute();}
        static void Mute(){
            // kAudioDevicePropertyProcessMute is explicitly scoped to the calling process.
            foreach(uint selector in new uint[]{0x644f7574,0x734f7574}){
                var output=new Address(selector);uint size=4;
                if(AudioObjectGetPropertyData(1,ref output,0,IntPtr.Zero,ref size,out var device)!=0||device==0){Fail();return;}
                var processMute=new Address(0x6170706d){scope=0x6f757470};uint muted=1;
                int status=AudioObjectSetPropertyData(device,ref processMute,0,IntPtr.Zero,4,ref muted);
                size=4;
                if(status!=0||AudioObjectGetPropertyData(device,ref processMute,0,IntPtr.Zero,ref size,out var actual)!=0||actual==0){Fail();return;}
            }
            if(!verified){verified=true;Debug.Log("RERUN_XR_BATCH_PROCESS_AUDIO_MUTED: hardware process output only; captured DSP retained.");}
        }
        static void Fail(){failed=true;Debug.LogError("Cannot verify silent batch audio for this output device; aborting before test playback. System volume was not changed.");EditorApplication.Exit(1);}
    }
}
#endif
