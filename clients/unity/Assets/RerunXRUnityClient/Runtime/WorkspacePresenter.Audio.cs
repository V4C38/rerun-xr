using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public partial class WorkspacePresenter
    {
        readonly Dictionary<uint,AudioPanelRenderer> audioPanels=new Dictionary<uint,AudioPanelRenderer>();
        readonly Dictionary<PresentationKey,RecordedAudio> audioSources=new Dictionary<PresentationKey,RecordedAudio>();
        public IEnumerable<AudioPanelRenderer> AudioPanels=>audioPanels.Values;
        public RecordedAudioRenderer AudioRenderer{get;private set;}
        public bool AudioDevicePlayback{get;set;}=true;
        public bool AudioLoading{get;private set;}
        public bool HasAudioNavigation=>Session?.AudioNavigation!=null&&Session.AudioNavigation.Timeline==Session.ActiveTimeline?.name;
        public TimelineRange AudioNavigationBounds=>HasAudioNavigation?new TimelineRange(Session.AudioNavigation.Start,Session.AudioNavigation.End):Session?.ActiveTimeline?.Bounds??new TimelineRange(0,0);
        void ResetAudio(){AudioRenderer?.ResetScene();foreach(var panel in audioPanels.Values)if(panel!=null)Destroy(panel.gameObject);audioPanels.Clear();audioSources.Clear();AudioLoading=false;}
        void ConfigureAudio(RerunXRSession session)
        {
            ResetAudio();if(AudioRenderer==null)AudioRenderer=gameObject.AddComponent<RecordedAudioRenderer>();AudioRenderer.DevicePlayback=AudioDevicePlayback;
            session.AudioStopped+=()=>{if(Session==session)ResetAudio();};
            session.AudioTargetReceived+=(target,ticks)=>{if(Session==session&&motion.ContentReady&&AudioVisible(target.Key))AudioRenderer.Target(target,ticks);};
        }
        bool AudioVisible(PresentationKey key)=>motion!=null&&motion.requested&&(WorkspacePanels==null||(WorkspacePanels.VisibleViews.Contains(key.ViewId)&&WorkspacePanels.SourceVisible(key.EntityIndex)));
        bool ApplyAudio(IEnumerable<SceneEntity> entities)
        {
            var parts=entities.ToArray();var candidates=parts.Where(v=>v.kind=="audio").ToArray();
            var diagnosticParts=parts.Where(v=>v.kind=="panel_diagnostic"&&(string)v.Parameters["rate_class"]=="audio").ToArray();if(diagnosticParts.Length+candidates.Length>8)throw new System.IO.InvalidDataException("Audio source/diagnostic admission exceeded");
            if(candidates.Length>8)throw new System.IO.InvalidDataException("Audio voice admission exceeded");
            var next=new Dictionary<PresentationKey,RecordedAudio>();bool ready=true;
            foreach(var part in candidates){var source=new RecordedAudio(part.view_id,part.entity_idx,part.Parameters["audio"]as JObject??throw new System.IO.InvalidDataException("Missing audio metadata"));var wave=Session.Blobs.GetAudioWave(source);if(wave==null)ready=false;else source=source.WithWaveform(wave,audioSources.TryGetValue(source.Key,out var old)?old:null);bool complete=wave!=null&&!source.Chunks.Any(c=>Session.Blobs.Get(c.BlobId)==null);if(!complete){ready=false;if(audioSources.TryGetValue(source.Key,out var previous)&&previous.Epoch==source.Epoch&&previous.Identity==source.Identity)source=previous;else continue;}next.Add(source.Key,source);}
            // Resource validation and source admission happen before mutating the audible program.
            var visible=next.Values.Where(s=>AudioVisible(s.Key)).ToArray();AudioRenderer.Apply(visible,id=>Session.Blobs.Get(id));
            audioSources.Clear();foreach(var pair in next)audioSources.Add(pair.Key,pair.Value);
            foreach(var source in visible)if(motion.ContentReady&&Session.AudioTargets.TryGetValue(source.Key,out var target))AudioRenderer.Target(target.Target,target.Ticks);
var viewIds=next.Keys.Select(k=>k.ViewId).Concat(diagnosticParts.Select(v=>v.view_id)).Distinct().OrderBy(v=>v).ToArray();var keep=new HashSet<uint>(viewIds);foreach(var id in audioPanels.Keys.Where(id=>!keep.Contains(id)).ToArray()){Destroy(audioPanels[id].gameObject);audioPanels.Remove(id);}
            foreach(var id in viewIds){var group=next.Values.Where(v=>v.Key.ViewId==id).ToArray();string title=Session.Layout!=null&&Session.Layout.Views.TryGetValue(id,out var definition)?definition.Name:"Audio";
                if(!audioPanels.TryGetValue(id,out var panel)){var go=new GameObject("Recorded audio panel",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);panel=go.AddComponent<AudioPanelRenderer>();panel.Initialize(id,theme,labels.font,title);panel.WindowRequested+=RequestAudioWindow;panel.SeekRequested+=(key,time)=>{if(Session?.ActiveTimeline!=null)QueueTime(Session.ActiveTimeline.name,time);};panel.GainChanged+=(key,gain,mute)=>AudioRenderer.SetGain(key,gain,mute);panel.FocusRequested+=key=>SetSelection(key);audioPanels.Add(id,panel);PanelMotion.SetViewPersistenceKey(go.transform,id,"audio",legacyKey:"audio:"+(string)Session.Recording?["store_id"]+":"+id);}
                var members=group.OrderBy(v=>v.Key.EntityIndex).ToArray();panel.Apply(members,members.Select(v=>parts.First(p=>p.kind=="audio"&&p.Key.Equals(v.Key)).Parameters["entity_path"]?.Value<string>()??("entity "+v.Key.EntityIndex)).ToArray(),title);
                panel.SetDiagnostics(diagnosticParts.Where(v=>v.view_id==id).Select(v=>((string)v.Parameters["entity_path"]??"source")+": "+((string)v.Parameters["reason"]??"Unavailable")).ToArray());
                if(Session.Layout!=null&&Session.Layout.Views.TryGetValue(id,out var view))panel.Chrome.SetTitleVisible(view.Titlebar);
            }
            AudioLoading=!ready||parts.Any(v=>(bool?)v.Parameters["audio_preparing"]==true);return !AudioLoading;
        }
        async void RequestAudioWindow(PresentationKey key,long first,long end){var session=Session;var cancel=lifetime;if(session==null||cancel==null)return;try{await session.RequestAudioWindowAsync(key,first,end,cancel.Token);}catch(OperationCanceledException){}catch(Exception error){if(Session==session&&!cancel.IsCancellationRequested)Status="Audio: "+error.Message;}}
        void UpdateAudioPanels()
        {
            if(Session==null)return;if(!motion.requested||!motion.ContentReady)AudioRenderer?.MuteImmediately();int order=0;
            foreach(var panel in audioPanels.Values.OrderBy(v=>v.ViewId)){bool visible=motion.Visibility!=WorkspaceVisibility.Hidden&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(panel.ViewId));var offset=new Vector3(.4f,.35f,0);float scale=.000625f*theme.xrScale;
                if(WorkspacePanels!=null&&WorkspacePanels.TryGetViewRect(panel.ViewId,out var rect)){visible&=rect.width>0&&rect.height>0;offset=new Vector3((rect.center.x-.5f)*1.6f,.35f+(.5f-rect.center.y)*.9f,0);scale=Mathf.Min(rect.width*1.6f/AudioPanelRenderer.PanelSize.x,rect.height*.9f/AudioPanelRenderer.PanelSize.y)*.94f;}
                PanelMotion.ResolveSlot(motion,offset,out var position,out var rotation);var animation=PanelMotion.Apply(panel.transform,motion,position,rotation,scale,visible,order++);panel.GetComponent<Canvas>().enabled=animation.Visibility!=WorkspaceVisibility.Hidden;panel.GetComponent<CanvasGroup>().alpha=animation.Opacity;panel.SetCursor(Session.Timeline.Current.t);
            }
        }
    }
}
