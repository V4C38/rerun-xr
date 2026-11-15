using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public AssistantAgentBridge AssistantAgent {get;private set;}
        internal void InitializeAssistantAgent(){if(AssistantAgent!=null)return;AssistantAgent=gameObject.AddComponent<AssistantAgentBridge>();AssistantAgent.Initialize(this);}
        internal ConnectionCredentials AssistantConnectionCredentials=>pairedConnection;
        internal bool? AssistantPlaybackComplete=>Session?.IsLocal==true?(bool?)localPackageStore?.Manifest.Metadata["complete"]:null;
        internal AssistantRecordingFacts AssistantCurrentRecordingFacts()
        {
            var session=Session;if(session?.Recording==null)return null;
            string store=(string)session.Recording["store_id"],timeline=TimelinePresentedName??session.Scene.Timeline??session.Timeline.Current.timeline;
            if(string.IsNullOrWhiteSpace(store)||string.IsNullOrWhiteSpace(timeline))return null;
            string source=null,replay=null;
            if(session.IsLocal&&localPackageStore!=null){source=(string)localPackageStore.Manifest.Metadata["source_sha256"];replay=localPackageStore.Manifest.Identity;}
            else{source=(string)session.Recording["source_sha256"];replay=(string)session.Recording["replay_manifest_sha256"];}
            return new AssistantRecordingFacts(store,timeline,TimelinePresentedCursor??session.Scene.Cursor??session.Timeline.Current.t,source,replay,null,Math.Max(0,session.PresentationSceneRevision));
        }
        internal bool TryAssistantPresentationKey(uint entity,string originalPath,out PresentationKey key)
        {
            key=default;if(!Ready||Session==null||!AssistantContentVisible)return false;
            var descriptor=ActionableEntityDescriptor.Build(PresentationEntities(),Session.Recording).FirstOrDefault(row=>row.Key.EntityIndex==entity&&row.Path==originalPath&&WorkspacePanels.SourceVisible(entity)&&WorkspacePanels.VisibleViews.Contains(row.Key.ViewId));
            if(descriptor==null)return false;key=descriptor.Key;return true;
        }
        internal async Task<bool> AssistantSeekExact(string timeline,long time,Func<bool> current,CancellationToken cancellation)
        {
            var definition=Session?.ActiveTimeline;if(definition==null||definition.name!=timeline||time<definition.Bounds.Start||time>definition.Bounds.End)return false;
            QueueTime(timeline,time,true,false);FinishTimelineGesture();
            return await AssistantWaitForFrame(()=>!TimelineSeekPending&&TimelinePresentedName==timeline&&TimelinePresentedCursor==time,current,cancellation);
        }
        internal async Task<bool> AssistantSetPlayback(bool playing,double speed,Func<bool> current,CancellationToken cancellation)
        {
            var session=Session;if(session==null)return false;
            await session.SetSpeedAsync(speed,cancellation);if(!current())return false;await session.SetPlayingAsync(playing,cancellation);
            return await AssistantWaitForFrame(()=>Session==session&&!TimelineSeekPending&&session.Timeline.Current.speed==speed&&TimelinePlayingIntent==playing,current,cancellation);
        }
        internal async Task<bool> AssistantWaitForFrame(Func<bool> presented,Func<bool> current,CancellationToken cancellation)
        {
            int frame=Time.frameCount;var timer=System.Diagnostics.Stopwatch.StartNew();
            while(timer.Elapsed.TotalSeconds<30)
            {
                cancellation.ThrowIfCancellationRequested();if(!current()||!isActiveAndEnabled)return false;
                if(Time.frameCount>frame&&presented())return true;await Task.Yield();
            }
            return false;
        }
    }
}
