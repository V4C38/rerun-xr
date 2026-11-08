using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public bool TimelineLoopEnabled {get;private set;}=true;
        bool loopPauseRequested;
        readonly PlaybackLoop playbackLoop=new PlaybackLoop(); RerunXRSession loopOwner;long loopSource;string loopTimeline;
        public void ToggleTimelineLoop(){TimelineLoopEnabled=!TimelineLoopEnabled;playbackLoop.Reset();}
        void ObserveTimelineLoop()
        {
            var session=Session;var definition=session?.ActiveTimeline;
            if(loopOwner!=session||loopSource!=(session?.SourceGeneration??0)||loopTimeline!=definition?.name){playbackLoop.Reset();loopPauseRequested=false;loopOwner=session;loopSource=session?.SourceGeneration??0;loopTimeline=definition?.name;}
            if(session==null||definition==null){playbackLoop.Reset();return;}
            if(!playbackLoop.Observe(TimelineLoopEnabled,Ready&&!loopPauseRequested&&!definition.IsNavigation&&session.LiveSources.Sources.Count==0,TimelineSeekPending,TimelinePlayingIntent,session.Timeline.Current.t,definition.Bounds.Start,definition.Bounds.End))return;
            QueueTime(definition.name,definition.Bounds.Start,true,true);FinishTimelineGesture();
        }
        readonly TimelineSeekRequests seekRequests = new TimelineSeekRequests();
        readonly TimelineViewport timelineViewport = new TimelineViewport();
        RerunXRSession seekOwner, viewportOwner;
        string seekViews, viewportTimeline;
        long seekSource;
        TimelineRange viewportFull;
        CancellationTokenSource seekCancellation, seekResumeCancellation;
        bool seekResumeIntent;
        public bool TimelinePlayingIntent=>seekRequests.PlayingIntent??(seekResumeIntent||(Session?.IsLocal==true?Session.LocalPlayingIntent:Session?.Timeline.Current.mode=="playing"));
        public long? TimelinePresentedCursor {get;private set;}
        public string TimelinePresentedName {get;private set;}
        // An immutable local front can cover a continuous source interval. Its
        // clock can advance without a new scene or another GPU presentation.
        // This updates only the displayed clock, never the seek-acceptance lane.
        void ObserveLocalClockPresentation()
        {
            var session=Session;
            if(session?.IsLocal!=true||session.LocalBuffering||!session.LocalPresentationCoversCursor||TimelineSeekPending)return;
            TimelinePresentedCursor=session.Timeline.Current.t;
            TimelinePresentedName=session.Timeline.Current.timeline;
        }
        void ObserveTimelinePresentation()
        {
            if(Session!=null)seekRequests.ObservePresented(Session.Scene.Timeline,Session.PresentationSceneRevision);
            TimelinePresentedCursor=Session?.Scene.Cursor;TimelinePresentedName=Session?.Scene.Timeline;
            ObserveLocalClockPresentation();
            ReplayTrace.Record(ReplayStage.Presented,Session?.SourceGeneration??0,Session?.QueryGeneration??0,cursor:TimelinePresentedCursor??0,value:Session?.PresentedRevision??0);
        }
        public bool TimelineSeekPending => seekRequests.Requested.HasValue;
        public long? RequestedCursor => seekRequests.Requested?.Cursor;
        public string RequestedTimeline => seekRequests.Requested?.Timeline;
        public TimelineRange NavigationBounds
        {
            get {
                var full=AudioNavigationBounds;var name=Session?.ActiveTimeline?.name;
                if(viewportOwner!=Session||viewportTimeline!=name||viewportFull.Start!=full.Start||viewportFull.End!=full.End){
                    viewportOwner=Session;viewportTimeline=name;viewportFull=full;timelineViewport.Reset(full);
                }
                return timelineViewport.Visible;
            }
        }
        public void NavigateTimeline(TimelinePanel.Control action)
        {
            var bounds=NavigationBounds;
            if(action==TimelinePanel.Control.ZoomIn||action==TimelinePanel.Control.ZoomOut)timelineViewport.Zoom(action==TimelinePanel.Control.ZoomIn,RequestedCursor??Session.Timeline.Current.t);
            else if(action==TimelinePanel.Control.PanLeft||action==TimelinePanel.Control.PanRight)timelineViewport.Pan(action==TimelinePanel.Control.PanLeft?-1:1);
            else if(action==TimelinePanel.Control.FullRange)timelineViewport.Reset(viewportFull);
            else if(action==TimelinePanel.Control.FitActivity){
                long? lo=null,hi=null;
                if((string)Session.Recording?["image_activity_timeline"]==viewportTimeline&&Session.Recording?["image_activity"] is JArray streams)
                    foreach(var pair in streams.SelectMany(s=>(s["ranges"] as JArray)??new JArray()).OfType<JArray>().Where(p=>p.Count==2&&p.All(t=>t.Type==JTokenType.Integer))){lo=Math.Min(lo??long.MaxValue,pair[0].Value<long>());hi=Math.Max(hi??long.MinValue,pair[1].Value<long>());}
                if(!lo.HasValue&&Session.Densities.TryGetValue(viewportTimeline,out var density))
                    foreach(var bin in density.Bins.Where(b=>b.Count>0)){lo=Math.Min(lo??long.MaxValue,bin.Start);hi=Math.Max(hi??long.MinValue,bin.End);}
                if(lo.HasValue&&hi>=lo)timelineViewport.Fit(lo.Value,hi.Value);
            }
        }
        void ResetTimelineSeek(bool preserveActive=false)
        {
            seekResumeCancellation?.Cancel();seekResumeIntent=false;
            if(!preserveActive||Session?.IsLocal==true)seekCancellation?.Cancel();if(!preserveActive)seekCancellation=null;seekRequests.Reset(preserveActive);pendingTime=null;pendingTimeline=null;seekOwner=null;
        }
        void EnsureSeekContext()
        {
            if(seekOwner==Session&&seekSource==(Session?.SourceGeneration??0)&&seekViews==subscriptionSignature)return;
            if(seekOwner!=Session||seekSource!=(Session?.SourceGeneration??0)){TimelinePresentedCursor=null;TimelinePresentedName=null;}
            ResetTimelineSeek(seekOwner==Session);seekOwner=Session;seekSource=Session?.SourceGeneration??0;seekViews=subscriptionSignature;
        }
        void QueueTime(string timeline,long time,bool immediate=true,bool? playing=null)
        {
            if(Session==null||lifetime==null)return;
            var definition=Session.Timelines.FirstOrDefault(t=>t.name==timeline);
            if(definition==null||time<definition.Bounds.Start||time>definition.Bounds.End)return;
            EnsureSeekContext();
            if(!seekRequests.Enqueue(timeline,time,immediate,playing??TimelinePlayingIntent))return;
            if(playing.HasValue)seekRequests.SetPlayingIntent(playing.Value);
            seekResumeCancellation?.Cancel();seekResumeIntent=false;
            ReplayTrace.Record(ReplayStage.Input,Session.SourceGeneration,Session.QueryGeneration,seekRequests.Requested.Value.Id,time);
            // Run source safety/cancellation only for a new logical target, never every held frame.
            AudioRenderer?.SuspendForSeek();CancelMapPresentation();CancelPointPresentation(timeline,time);CancelPickInput();CancelObsoleteTensors();
            splats?.CancelObsoletePlayback();volumes?.CancelObsoletePlayback();depths.CancelObsoletePlayback();grids.CancelObsoletePlayback();voxels.CancelObsoletePlayback();
            pendingTimeline=timeline;pendingTime=time;if(Session.IsLocal&&immediate)seekCancellation?.Cancel();
        }
        public void FinishTimelineGesture(){if(Session?.IsLocal==true&&seekRequests.Pending)seekCancellation?.Cancel();seekRequests.FinishGesture();}
        async void ResumeAfterSeek()
        {
            seekResumeIntent=true;
            var session=Session;var source=session.SourceGeneration;
            var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);seekResumeCancellation=cancellation;
            try {
                if(Session==session&&session.SourceGeneration==source&&!seekRequests.Requested.HasValue)
                    await session.SetPlayingAsync(true,cancellation.Token);
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&!cancellation.IsCancellationRequested){seekResumeIntent=false;Status=error.Message;}}
            finally {if(ReferenceEquals(seekResumeCancellation,cancellation))seekResumeCancellation=null;cancellation.Dispose();}
        }
        async void FlushTimeRequest()
        {
            EnsureSeekContext();
            if(Session==null||lifetime==null)return;
            if(Session.Timeline.Current.mode=="playing")seekResumeIntent=false;
            if(seekRequests.TryTakePlaybackIntent(out var playing)&&playing)ResumeAfterSeek();
            if(!seekRequests.TryDispatch(Time.unscaledTimeAsDouble,out var target,Session.SceneRevision))return;
            var session=Session;var lane=seekRequests;var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);seekCancellation=cancellation;
            pendingTime=null;pendingTimeline=null;
            ReplayTrace.Record(ReplayStage.Dispatch,session.SourceGeneration,session.QueryGeneration,target.Id,target.Cursor);
            try {await session.SeekAsync(target.Timeline,target.Cursor,cancellation.Token,false);lane.CommandCompleted(target.Id);ReplayTrace.Record(ReplayStage.CommandComplete,session.SourceGeneration,session.QueryGeneration,target.Id,target.Cursor);}
            catch(OperationCanceledException){lane.Complete(target.Id,true);ReplayTrace.Record(ReplayStage.Cancelled,session.SourceGeneration,session.QueryGeneration,target.Id,target.Cursor);}
            catch(Exception error){lane.Complete(target.Id,true);ReplayTrace.Record(ReplayStage.Failed,session.SourceGeneration,session.QueryGeneration,target.Id,target.Cursor);if(Session==session&&!cancellation.IsCancellationRequested)Status=error.Message;}
            finally{if(ReferenceEquals(seekCancellation,cancellation))seekCancellation=null;cancellation.Dispose();}
        }
    }
}
