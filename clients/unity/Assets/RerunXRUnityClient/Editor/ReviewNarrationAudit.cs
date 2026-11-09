#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Records authored cue receipts, persistent orb identity, and the actual narrator DSP stem.</summary>
    internal sealed class ReviewNarrationAudit : IDisposable
    {
        internal sealed class Cue
        {
            public string cue_id,text,source,status="announced",asset_id,pcm_sha256,origin;
            public int screen_id,announced_frame,started_frame=-1,completed_frame=-1,canceled_frame=-1,sample_rate;
            public long revision,frames_consumed,frames_total;
            public bool primary;
        }
        internal sealed class Frame
        {
            public int sphere_instance_id;
            public bool rendering_ready,in_view;
            public string cue_id;
            public bool speaking;
            public long voice_frames,voice_frames_total;
        }
        readonly WorkspacePresenter owner;
        readonly NarratorCoordinator narrator;
        readonly ReviewNarrationAudioTap tap;
        readonly BinaryWriter stem;
        readonly string folder;
        readonly Dictionary<string,Cue> cues=new Dictionary<string,Cue>(StringComparer.Ordinal);
        readonly List<object> chunks=new List<object>();
        readonly int sphereId;
        string activeCue;
        int frame,observedFrames;
        long stemSamples;
        bool disposed;
        internal ReviewNarrationAudit(WorkspacePresenter presenter,string output)
        {
            owner=presenter;folder=output;narrator=owner.AssistantNarrator;
            if(narrator==null||narrator.VoiceAudioSource==null)throw new InvalidOperationException("Narrator audio output is missing from the production walkthrough");
            sphereId=narrator.SphereInstanceId;
            if(sphereId==0)throw new InvalidOperationException("Persistent narrator has no visual identity");
            stem=new BinaryWriter(File.Create(Path.Combine(folder,"narration-stem.f32")));
            tap=narrator.VoiceAudioSource.gameObject.AddComponent<ReviewNarrationAudioTap>();
            if(tap==null)throw new InvalidOperationException("Narrator DSP observer could not attach");
            narrator.Coordinator.Changed+=StateChanged;
            NarrativeScreen.PrimaryPresented+=PrimaryPresented;
            NarrativeScreen.Retired+=Retired;
            StateChanged(narrator.Coordinator.State);
        }
        static string ScreenCue(NarrativeScreen screen,long revision)=>"screen:"+screen.GetInstanceID()+":"+revision;
        void PrimaryPresented(NarrativeScreen screen,long revision,string text)
        {
            if(screen.View!=owner.view)return;
            string id=ScreenCue(screen,revision);
            if(cues.ContainsKey(id))throw new InvalidOperationException("Primary narration was announced twice: "+id);
            cues.Add(id,new Cue{cue_id=id,text=text,source=NarrationSource.PurpleScreenLine.ToString(),primary=true,screen_id=screen.GetInstanceID(),revision=revision,announced_frame=frame});
        }
        void Retired(NarrativeScreen screen)
        {
            if(screen.View!=owner.view)return;
            if(cues.TryGetValue(ScreenCue(screen,screen.NarrationRevision),out var cue)&&cue.completed_frame<0&&cue.canceled_frame<0){CaptureProgress(cue);cue.canceled_frame=frame;cue.status="canceled";}
        }
        void CaptureProgress(Cue cue)
        {
            if(!string.IsNullOrEmpty(narrator.VoicePlaybackAssetId))cue.asset_id=narrator.VoicePlaybackAssetId;
            if(!string.IsNullOrEmpty(narrator.VoicePlaybackPcmSha256))cue.pcm_sha256=narrator.VoicePlaybackPcmSha256;
            if(!string.IsNullOrEmpty(narrator.VoicePlaybackOrigin))cue.origin=narrator.VoicePlaybackOrigin;
            cue.sample_rate=narrator.VoicePlaybackSampleRate;
            cue.frames_consumed=Math.Max(cue.frames_consumed,narrator.VoicePlaybackFrames);
            cue.frames_total=Math.Max(cue.frames_total,narrator.VoicePlaybackFramesTotal);
        }
        void StateChanged(AssistantSnapshot state)
        {
            if(activeCue!=null&&cues.TryGetValue(activeCue,out var previous)&&state.ActiveSpeech?.Id!=activeCue){
                CaptureProgress(previous);
                if(state.SpokenCueIds.Contains(activeCue)){previous.completed_frame=frame;previous.status="completed";}
                else if(previous.completed_frame<0){previous.canceled_frame=frame;previous.status="canceled";}
            }
            activeCue=state.ActiveSpeech?.Id;
            if(state.ActiveSpeech==null)return;
            var speech=state.ActiveSpeech;
            if(!cues.TryGetValue(speech.Id,out var cue)){
                cue=new Cue{cue_id=speech.Id,text=speech.Text,source=speech.Source.ToString(),primary=speech.Id==owner.Onboarding?.AssistantNarrationCueId||speech.Id==owner.Onboarding?.RobotPlaybackNarrationCueId,announced_frame=frame};cues.Add(speech.Id,cue);
            }
            if(cue.text!=speech.Text)throw new InvalidOperationException("Playback text differs from the announced purple line");
            if(state.SpeechPlaying){CaptureProgress(cue);if(cue.started_frame<0){cue.started_frame=frame;cue.status="playing";}}
        }
        internal void BeginFrame(int index){frame=index;tap.BeginFrame(index);}
        internal Frame ObserveFrame()
        {
            bool ready=narrator.SphereRenderingReady;
            var point=owner.view.WorldToViewportPoint(narrator.SpherePosition);
            bool visible=point.z>owner.view.nearClipPlane&&point.x>0&&point.x<1&&point.y>0&&point.y<1;
            // A quick head turn may leave the calmly following orb outside the viewport.
            // Persistence means keeping the same active renderer, not chasing the camera.
            if(narrator.SphereInstanceId!=sphereId||!ready)throw new InvalidOperationException("Persistent narrator renderer disappeared or changed identity at capture frame "+frame);
            observedFrames++;
            if(activeCue!=null&&cues.TryGetValue(activeCue,out var cue)&&narrator.Coordinator.State.SpeechPlaying)CaptureProgress(cue);
            return new Frame{sphere_instance_id=sphereId,rendering_ready=ready,in_view=visible,cue_id=activeCue,speaking=narrator.Coordinator.State.SpeechPlaying,voice_frames=narrator.VoicePlaybackFrames,voice_frames_total=narrator.VoicePlaybackFramesTotal};
        }
        internal void DrainAudio()
        {
            tap.Drain(block=>{
                if(block.Channels<1||block.Samples.Length%block.Channels!=0)throw new InvalidDataException("Invalid narrator DSP block");
                long offset=stemSamples;foreach(float sample in block.Samples){if(float.IsNaN(sample)||float.IsInfinity(sample))throw new InvalidDataException("Nonfinite narrator DSP sample");stem.Write(sample);}stemSamples+=block.Samples.Length;
                chunks.Add(new{capture_frame=block.CaptureFrame,dsp_seconds=block.DspSeconds,channels=block.Channels,frames=block.Samples.Length/block.Channels,offset_samples=offset});
            });
        }
        internal bool NarrationComplete()
        {
            if(narrator.Coordinator.State.ActiveSpeech!=null)return false;
            foreach(var screen in owner.GetComponentsInChildren<NarrativeScreen>(true)){
                if(screen.View!=owner.view||!screen.Visible)continue;
                if(!screen.NarrationComplete||!cues.TryGetValue(ScreenCue(screen,screen.NarrationRevision),out var cue)||cue.status!="completed")return false;
            }
            return true;
        }
        internal Exception CompletionError(int frameCount)
        {
            DrainAudio();
            if(observedFrames!=frameCount||tap.DroppedBlocks!=0||stemSamples==0)return new InvalidOperationException("Walkthrough narrator continuity or real DSP capture is incomplete");
            var primary=cues.Values.Where(c=>c.primary).ToArray();
            if(primary.Length==0||primary.Any(c=>c.status!="completed"||c.started_frame<0||c.frames_total<=0||c.frames_consumed!=c.frames_total||c.sample_rate<=0||c.origin!="authored"||string.IsNullOrEmpty(c.asset_id)||string.IsNullOrEmpty(c.pcm_sha256)))return new InvalidOperationException("A primary narration line was skipped, canceled or lacked complete authored PCM consumption");
            return null;
        }
        internal void Save()
        {
            DrainAudio();stem.Flush();
            File.WriteAllText(Path.Combine(folder,"narration.json"),JsonConvert.SerializeObject(new{format="rerun-xr-walkthrough-narration/1",scope="Production cue receipts and real AudioSource DSP; encoded mixed-track ASR is verified separately",fps=30,sample_rate=AudioSettings.outputSampleRate,sphere_instance_id=sphereId,orb_observed_frames=observedFrames,dropped_audio_blocks=tap.DroppedBlocks,stem_file="narration-stem.f32",stem_samples=stemSamples,cues=cues.Values,chunks},Formatting.Indented));
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;narrator.Coordinator.Changed-=StateChanged;NarrativeScreen.PrimaryPresented-=PrimaryPresented;NarrativeScreen.Retired-=Retired;
            stem.Dispose();if(tap!=null)UnityEngine.Object.Destroy(tap);
        }
    }
}
#endif
