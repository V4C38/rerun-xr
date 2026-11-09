using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// Streaming clips are one second long; the callback owns its absolute cursor across clip loops.
    public sealed class RecordedAudioRenderer:MonoBehaviour
    {
        sealed class Slot {public AudioVoiceController Controller;public AudioSource Source;public AudioClip Clip;public bool Audible,UserMuted;public float UserGain=1;public long TargetTicks;}
        readonly Dictionary<PresentationKey,Slot> voices=new Dictionary<PresentationKey,Slot>();
        readonly Dictionary<ulong,PcmTile> tiles=new Dictionary<ulong,PcmTile>();
        public float ExternalGain{get;private set;}=1;
        /// <summary>Assistant capture/narration gain, separate from user gain, mute, and device-playback policy.</summary>
        public void SetExternalGain(float gain){if(float.IsNaN(gain)||float.IsInfinity(gain))throw new ArgumentException("Invalid audio gain");gain=Mathf.Clamp01(gain);if(ExternalGain==gain)return;ExternalGain=gain;foreach(var slot in voices.Values)slot.Source.volume=slot.Audible?gain:0;}
        bool devicePlayback=true;public bool DevicePlayback{get=>devicePlayback;set{if(devicePlayback==value)return;devicePlayback=value;foreach(var slot in voices.Values){if(value&&slot.Audible){RestartClip(slot);slot.Source.Play();}else slot.Source.Stop();}}}
        public int PlayingVoiceCount=>voices.Values.Count(v=>v.Audible);public int StreamingClipCount=>voices.Values.Count(v=>v.Clip!=null);
        public int VoiceCount=>voices.Count;public int DecodedTileCount=>tiles.Count;public long TileBytes=>tiles.Values.Sum(v=>v.ResidentBytes);
        public long CallbackFrames=>voices.Values.Sum(v=>v.Controller.Voice.WrittenFrames);public long UnderrunFrames=>voices.Values.Sum(v=>v.Controller.Voice.UnderrunFrames);
        AudioListener ownedListener;
        public bool AllReady=>voices.Values.All(v=>v.Controller.Ready);
        public void Apply(IReadOnlyList<RecordedAudio> sources,Func<ulong,byte[]> resolve)
        {
            if(sources.Count>8||sources.Select(v=>v.Key).Distinct().Count()!=sources.Count)throw new InvalidOperationException("Audio voice budget exceeded");
            var active=new HashSet<PresentationKey>(sources.Select(v=>v.Key));var resourceIds=new HashSet<ulong>(sources.SelectMany(v=>v.Chunks.Select(c=>c.BlobId)));
            // Validate every present resource before creating Unity objects or changing an audible program.
            foreach(var source in sources)foreach(var descriptor in source.Chunks){if(!tiles.TryGetValue(descriptor.BlobId,out var tile)){var bytes=resolve(descriptor.BlobId);if(bytes==null)continue;tile=new PcmTile(bytes);tiles.Add(descriptor.BlobId,tile);}if(tile.FrameCount!=descriptor.Frames)throw new InvalidOperationException("PCM shape differs from source");_=new PcmChunk(descriptor.Index,source.StartNs,tile);}
            if(resourceIds.Count>24||resourceIds.Sum(id=>tiles.TryGetValue(id,out var tile)?tile.ResidentBytes:0)>8*1024*1024)throw new InvalidOperationException("Audio shared PCM8MiB budget exceeded");
            foreach(var key in voices.Keys.Where(k=>!active.Contains(k)).ToArray()){DestroySlot(voices[key]);voices.Remove(key);}
            foreach(var source in sources){
                if(!voices.TryGetValue(source.Key,out var slot)){
                    var controller=new AudioVoiceController();var go=new GameObject("Recorded audio voice "+source.Key.EntityIndex);go.transform.SetParent(transform,false);var output=go.AddComponent<AudioSource>();output.spatialBlend=0;output.dopplerLevel=0;output.pitch=1;output.volume=0;output.loop=true;output.playOnAwake=false;
                    slot=new Slot{Controller=controller,Source=output};voices.Add(source.Key,slot);
                }
                if(slot.Controller.Source!=null&&slot.Controller.Source.Epoch!=source.Epoch)Stop(slot);
                slot.Controller.Apply(source,id=>tiles.TryGetValue(id,out var tile)?tile:null);
            }
            foreach(var id in tiles.Keys.Where(id=>!resourceIds.Contains(id)).ToArray())tiles.Remove(id);
            if(DevicePlayback&&voices.Count>0&&ownedListener==null&&UnityEngine.Object.FindFirstObjectByType<AudioListener>()==null&&Camera.main!=null)ownedListener=Camera.main.gameObject.AddComponent<AudioListener>();
        }
        static void Stop(Slot slot){slot.Source.volume=0;slot.Source.Stop();slot.Audible=false;}
        static void RestartClip(Slot slot){slot.Source.Stop();slot.Source.clip=null;if(slot.Clip!=null)UnityEngine.Object.Destroy(slot.Clip);slot.Controller.Voice.ResetOnNextFill();slot.Clip=AudioClip.Create("Recorded PCM stream",48000,2,48000,true,slot.Controller.Voice.Fill);slot.Source.clip=slot.Clip;}
        public void Target(AudioTarget target,long receivedTicks){if(voices.TryGetValue(target.Key,out var slot)&&slot.Controller.ApplyTarget(target,receivedTicks)){slot.TargetTicks=receivedTicks;var source=slot.Controller.Source;bool audible=target.PlayingOneX&&source!=null&&target.Time>=source.StartNs&&target.Time<source.EndNs&&!slot.UserMuted&&slot.UserGain>0;if(!audible)Stop(slot);else{if(!slot.Audible){RestartClip(slot);slot.Audible=true;if(DevicePlayback)slot.Source.Play();}slot.Source.volume=ExternalGain;}}}
        public void SetGain(PresentationKey key,float gain,bool mute){if(voices.TryGetValue(key,out var slot)){slot.Controller.SetGain(gain,mute,Stopwatch.GetTimestamp());slot.UserGain=gain;slot.UserMuted=mute;Stop(slot);}}
        public void SuspendForSeek(){foreach(var slot in voices.Values){slot.Controller.SuspendForSeek();Stop(slot);}}
        public void MuteImmediately(){foreach(var slot in voices.Values){slot.Controller.MuteImmediately();Stop(slot);}}
        void Update(){long now=Stopwatch.GetTimestamp();foreach(var slot in voices.Values)if(slot.Audible&&(now-slot.TargetTicks)/(double)Stopwatch.Frequency>.5){slot.Controller.MuteImmediately();Stop(slot);}}
        public void Probe(PresentationKey key,float[] output,long ticks){if(voices.TryGetValue(key,out var voice))voice.Controller.Voice.FillAt(output,ticks);else Array.Clear(output,0,output.Length);}
        static void DestroySlot(Slot slot){slot.Controller.Clear();if(slot.Source!=null){slot.Source.Stop();slot.Source.clip=null;UnityEngine.Object.Destroy(slot.Source.gameObject);}if(slot.Clip!=null)UnityEngine.Object.Destroy(slot.Clip);}
        public void ResetScene(){foreach(var voice in voices.Values)DestroySlot(voice);voices.Clear();tiles.Clear();if(ownedListener!=null){Destroy(ownedListener);ownedListener=null;}}
        void OnDisable()=>ResetScene();void OnDestroy()=>ResetScene();
    }
}
