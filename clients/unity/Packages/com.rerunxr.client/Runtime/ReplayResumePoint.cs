#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client
{
    /// <summary>Memory-only intent for one original source; never matches UUID suffixes or another store.</summary>
    public sealed class ReplayResumePoint
    {
        public string StoreId { get; }
        public string Timeline { get; }
        public long Cursor { get; }
        public string Mode { get; }
        public double Speed { get; }
        public ReplayResumePoint(string storeId,string timeline,long cursor,string mode,double speed)
        {
            if (string.IsNullOrWhiteSpace(storeId)||storeId.Length>2048||storeId.Any(char.IsControl)||string.IsNullOrWhiteSpace(timeline)||timeline.Length>4096||timeline.Any(char.IsControl)||
                (mode!="paused"&&mode!="playing"&&mode!="follow_live")||double.IsNaN(speed)||double.IsInfinity(speed)||speed<=0)
                throw new ArgumentException("Invalid original source resume point");
            StoreId=storeId;Timeline=timeline;Cursor=cursor;Mode=mode;Speed=speed;
        }
        public static ReplayResumePoint? Capture(RerunXRSession session)
        {
            var store=(string?)session.Recording?["store_id"];
            if (store==null||!session.RecordingBrowser.Presentable||session.RecordingBrowser.CurrentStore!=store) return null;
            var time=session.Timeline.Current;
            return string.IsNullOrEmpty(time.timeline)?null:new ReplayResumePoint(store,session.Scene.Timeline??time.timeline,session.Scene.Cursor??time.t,time.mode,time.speed);
        }
    }
    /// <summary>Reuses recording-browser suppression and exact-cursor admission. No selection, motion or clock-group command is restored.</summary>
    public sealed class SourceResume
    {
        public ReplayResumePoint Point { get; }
        public bool HeaderAccepted { get; private set; }
        public bool SceneAccepted { get; private set; }
        public bool Completed { get; private set; }
        bool catalogAccepted,finishSent;
        public SourceResume(ReplayResumePoint point) { Point=point??throw new ArgumentNullException(nameof(point)); }
        public async Task ObserveAsync(RerunXRSession session,string type,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (type=="recordings") {
                var choice=session.RecordingBrowser.Choices.FirstOrDefault(value=>value.StoreId==Point.StoreId);
                if (choice==null||!choice.Available) throw new SourceResumeException("The original recording is unavailable. Choose a recording explicitly.");
                session.RecordingBrowser.Begin(Point.StoreId);
                if (Point.Mode!="follow_live") session.RecordingBrowser.AwaitCursor(Point.Timeline,Point.Cursor);
                catalogAccepted=true;
                if (session.RecordingBrowser.Choices.Count>1) await session.SendAsync(new{type="recording_request",store_id=Point.StoreId},cancellation);
            }
            if (type=="recording"&&(string?)session.Recording?["store_id"]==Point.StoreId) {
                if (!catalogAccepted) throw new SourceResumeException("Original recording catalog was not validated before restoration");
                var definition=session.Timelines.FirstOrDefault(value=>value.name==Point.Timeline);
                if (definition==null) throw new SourceResumeException("The original recording timeline is unavailable; choose a timeline explicitly");
                HeaderAccepted=true;
                if (Point.Mode=="follow_live") {
                    if (session.Recording?["source_id"]?.Type!=Newtonsoft.Json.Linq.JTokenType.String||!LiveSourceCatalog.Negotiated(session.Hello)) throw new SourceResumeException("The original source no longer supports follow-live");
                    await session.SendAsync(new{type="time_request",timeline=Point.Timeline,mode="follow_live",speed=Point.Speed},cancellation);
                } else {
                    var bounds=definition.Bounds;
                    if (Point.Cursor<bounds.Start||Point.Cursor>bounds.End) throw new SourceResumeException("The original cursor is outside retained source history; choose a position explicitly");
                    await session.SendAsync(new{type="time_request",timeline=Point.Timeline,t=Point.Cursor,mode="paused",speed=Point.Speed},cancellation);
                }
            }
            if (type=="time"&&finishSent&&MatchesTime(session)) Completed=true;
            if (type=="scene"&&HeaderAccepted&&(string?)session.Recording?["store_id"]==Point.StoreId) {
                var sourceMatches=Point.Mode=="follow_live" ? session.Timeline.Current.mode=="follow_live"&&session.Scene.Timeline==Point.Timeline : session.Scene.MatchesCursor(Point.Timeline,Point.Cursor);
                if (sourceMatches&&session.RecordingBrowser.ObserveScene(session.Scene.Timeline,session.Scene.Cursor)) SceneAccepted=true;
            }
        }
        bool MatchesTime(RerunXRSession session) { var time=session.Timeline.Current; return time.timeline==Point.Timeline&&time.mode==Point.Mode&&time.speed==Point.Speed&&(Point.Mode=="follow_live"||(Point.Mode=="playing"?time.t>=Point.Cursor:time.t==Point.Cursor)); }
        public async Task FinishAsync(RerunXRSession session,CancellationToken cancellation)
        {
            if (!SceneAccepted||Completed||finishSent) return;
            if ((string?)session.Recording?["store_id"]!=Point.StoreId) throw new SourceResumeException("The source changed while restoration was in progress");
            finishSent=true;
            // First restore a complete paused scene. Only then resume the user's explicit playback intent.
            if (Point.Mode=="playing") await session.SendAsync(new{type="time_request",timeline=Point.Timeline,t=Point.Cursor,mode="playing",speed=Point.Speed},cancellation);
            Completed=MatchesTime(session);
        }
    }
}
