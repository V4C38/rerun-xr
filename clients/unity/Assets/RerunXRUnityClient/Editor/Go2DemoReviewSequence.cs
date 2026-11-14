#if UNITY_EDITOR
using System;
using System.Collections;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>One continuous production journey. Synthetic camera pixels enter the real authenticated detector lane.</summary>
    public sealed class Go2DemoReviewSequence
    {
        readonly WorkspacePresenter p;readonly Action<string> chapter;readonly TimelinePointerInput input;
        JObject calibration,cameraManifest;byte[] pixels;readonly string controlDirectory,fixtureDirectory;
        long cameraRevision,finishCameraRevision;Matrix4x4 expectedRoomFromBase,initialExpectedRoomFromBase;
        Vector3 initialObservedWorldPosition,initialNativePosition;bool initialPoseRecorded,movedPoseVerified;
        readonly Task connection;readonly Uri pairedEndpoint;readonly Exception initialConnectionFailure;bool pairedConnectionObserved;
        readonly TaskCompletionSource<bool> wizardConnection=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly List<JObject> events=new List<JObject>();
        int stage,baselineGoals,baselineStops;long commandId;ulong captureId,completedReacquisition;
        double entered,enteredCapture,outlineShown=-1;float preservedScale;Vector3 mapStart;Ray gesture;
        bool completed,finishSent,resumeClicked,resumeCanonicalObserved;double resumeClickedAt,resumeObservedAt;ulong resumeBaselineSequence,resumeSource;JObject resumeRequest,resumeReceipt;
        JObject lastCostmapClick;int costmapStops;
        Go2DemoSession outcomeOwner;JObject expectedOutcomeRequest,outcomeReceipt;Go2NavigationOutcome expectedTerminal;
        readonly JArray outcomeReceipts=new JArray();string lastControlDiagnostic;readonly WireLog wireLog;
        public bool Completed=>completed;
        public int Stage=>stage;
        public string StageName=>stage==4&&p.Session?.Go2Demo.SafetyStopped==true?"resume":stage==2?"outline":stage==7||stage==11?"confirm":stage==8||stage==12?"moving":stage==14?"reacquired":"live";
        public JObject Proof=>new JObject{["completed"]=completed,["stage"]=stage,["software_capture"]=true,["production_paired_wizard"]=true,["physical_headset_verified"]=false,["camera_revision"]=cameraRevision,["moving_camera_oracle"]=movedPoseVerified,["authoritative_outcome_receipts"]=outcomeReceipts.DeepClone(),["explicit_resume_request"]=resumeRequest?.DeepClone(),["canonical_resume_receipt"]=resumeReceipt?.DeepClone(),["wire_trace"]=wireLog.Snapshot(),["events"]=new JArray(events)};
        double Now=>Time.realtimeSinceStartupAsDouble;
        double Age=>Math.Min(Now-entered,PresentationTime.Seconds-enteredCapture);
        public Go2DemoReviewSequence(WorkspacePresenter presenter,Action<string> recordChapter)
        {
            p=presenter??throw new ArgumentNullException(nameof(presenter));chapter=recordChapter??throw new ArgumentNullException(nameof(recordChapter));input=p.GetComponent<TimelinePointerInput>();
            wireLog=new WireLog(Now);
            var code=Environment.GetEnvironmentVariable("RERUN_XR_GO2_REVIEW_CODE")??throw new InvalidOperationException("Go2 review requires paired fixture code");
            fixtureDirectory=Environment.GetEnvironmentVariable("RERUN_XR_GO2_REVIEW_FIXTURE")??throw new InvalidOperationException("Go2 review requires calibrated raster fixture");
            controlDirectory=Environment.GetEnvironmentVariable("RERUN_XR_GO2_REVIEW_CONTROL")??fixtureDirectory;
            ReloadCameraFixture();
            var baseline=FixtureState();baselineGoals=(baseline["goals"] as JArray)?.Count??0;baselineStops=(int?)baseline["stops"]??0;
            chapter("Go2 live showcase");entered=Now;enteredCapture=PresentationTime.Seconds;Log("Connect paired live host and unchanged ARModule");
            var credentials=ConnectionCredentials.Parse(code);pairedEndpoint=credentials.Endpoint;initialConnectionFailure=p.ConnectionFailure;
            Need(p.ConnectionWizard!=null,"Production paired connection wizard is missing");connection=wizardConnection.Task;p.ConnectionWizard.Reopen();p.ConnectionWizard.ConnectCode(credentials);
        }
        void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Go2 live review stage "+stage+": "+message+"; "+Diagnostics());}
        public JObject RuntimeDiagnostics
        {
            get
            {
                var session=p.Session;uint hero=p.points?.SpatialViews?.HeroView??0;
                var meshes=p.meshes!=null?p.meshes.PickDraws(hero).ToArray():Array.Empty<PickDraw>();
                var points=p.points!=null?p.points.PickDraws(hero).ToArray():Array.Empty<PickDraw>();
                var views=new JArray();if(session!=null)foreach(var group in session.Scene.Representations.GroupBy(e=>e.view_id).Take(8))views.Add(new JObject{["view_id"]=group.Key,["entities"]=group.Count(),["kinds"]=new JArray(group.Select(e=>e.kind).Distinct())});
                return new JObject{["active_recording"]=session?.Recording?.DeepClone(),["timeline"]=session==null?null:JObject.FromObject(session.Timeline.Current),
                    ["candidate_controls"]=CandidateDiagnostics(),["last_costmap_click"]=lastCostmapClick,["camera_lane"]=p.GetComponentInChildren<Go2CameraClient>(true)?.DiagnosticsForVerification,["workspace_visible"]=p.motion?.requested,["presentation_error"]=p.PresentationError,["resources"]=ResourceDiagnostics(session),["connection_failure"]=p.ConnectionFailure?.ToString(),["connection_failure_type"]=p.ConnectionFailure?.GetType().FullName,
                    ["presenter_status"]=p.Status,["wizard_page"]=p.ConnectionWizard?.Page,["wizard_failure"]=p.ConnectionWizard?.LastFailure?.ToString(),["paired_connection_observed"]=pairedConnectionObserved,["connect_task"]=connection?.Status.ToString(),
                    ["follow_live"]=session?.Timeline.Current.mode=="follow_live",["scene_timeline"]=session?.Scene.Timeline,["scene_cursor"]=session?.Scene.Cursor,
                    ["scene_revision"]=session?.SceneRevision,["presentation_revision"]=session?.PresentationSceneRevision,["hero_view"]=hero,
                    ["subscribed_views"]=session==null?null:JArray.FromObject(session.SubscribedViews),["presented_views"]=views,
                    ["live_sources"]=session==null?null:JArray.FromObject(session.LiveSources.Sources.Values.Select(v=>new{v.SourceId,v.Revision,phase=v.Phase.ToString(),v.TransportReady,v.Reason})),
                    ["scene_entity_count"]=session?.Scene.Entities.Count,["representation_count"]=session?.Scene.Representations.Count,
                    ["hero_mesh_draws"]=meshes.Length,["hero_textured_meshes"]=meshes.Count(d=>d.Texture!=null),["hero_point_draws"]=points.Length,["hero_points"]=points.Sum(d=>(long)d.Count),
                    ["rendered_point_pairs"]=p.points?.LastDrawPairs,["pending_point_presentations"]=p.points?.PendingPresentations,
                    ["resident_point_tiles"]=p.points?.Residency?.PointResidentCount,["pending_point_gpu_slots"]=p.points?.Residency?.PointPendingGpuSlots,
                    ["resident_meshes"]=p.points?.Residency?.MeshResourceCount,["rendered_meshes"]=p.meshes?.LastRenderedDraws,
                    ["ready"]=p.Ready,["loading"]=p.Loading,["content_ready"]=p.motion?.ContentReady,["opening_held"]=p.motion?.OpeningHeld,
                    ["go2_offer_view"]=session?.Go2Demo.OfferViewId,["go2_store"]=session?.Go2Demo.StoreId,["go2_timeline"]=session?.Go2Demo.Timeline};
            }
        }
        static JObject SafeControl(JObject value)=>value==null?null:new JObject(value.Properties().Where(v=>new[]{"action","request_id","ok","reason","candidate_id","source_generation","stop_scope","visible"}.Contains(v.Name)).Select(v=>new JProperty(v.Name,v.Value.DeepClone())));
        JObject CandidateDiagnostics()
        {
            var controls=p.Session?.Go2Demo;if(controls==null)return new JObject();
            return new JObject{["phase"]=controls.Phase.ToString(),["can_plan"]=controls.CanPlan,["safety_supported"]=controls.SafetySupported,["safety_stopped"]=controls.SafetyStopped,["safety_fresh"]=controls.SafetyFresh,["can_resume"]=controls.CanResume,["resume_pending"]=controls.ResumePending,["safety_sequence"]=controls.SafetySequence,["resume_result"]=SafeControl(controls.LastResumeResult),["reason"]=controls.Reason,["motion_phase"]=controls.MotionPhase,["motion_uncertain"]=controls.MotionUncertain,["local_tracking_valid"]=controls.LocalTrackingValid,["workspace_interactive"]=p.motion?.Interactive,["workspace_manipulating"]=p.motion?.manipulating,["input_release_required"]=input.WaitingForInputRelease,["last_target_kind"]=input.LastTargetKind,["last_invalidation"]=controls.LastInvalidationReason,["last_request"]=SafeControl(controls.LastControlRequest),["candidate_request"]=SafeControl(controls.LastCandidateRequest),["candidate_result"]=SafeControl(controls.LastCandidateResult),["expected_terminal_request"]=expectedOutcomeRequest,["observed_terminal_receipt"]=outcomeReceipt};
        }
        static object DiagnosticField(object target,string name)
            =>target?.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(target);
        JObject ResourceDiagnostics(RerunXRSession session)
        {
            if(session==null)return new JObject();
            try
            {
                var entities=new JArray();var required=new HashSet<ulong>();
                foreach(var entity in session.Scene.Representations.Take(16))
                {
                    required.UnionWith(entity.blob_ids);required.UnionWith(entity.resource_blob_ids);
                    entities.Add(new JObject{["view_id"]=entity.view_id,["entity_idx"]=entity.entity_idx,["kind"]=entity.kind,
                        ["blob_ids"]=JArray.FromObject(entity.blob_ids),["resource_blob_ids"]=JArray.FromObject(entity.resource_blob_ids),["parameters"]=entity.Parameters.DeepClone()});
                }
                var retained=p.points!=null?p.points.RetainedPointResources.Take(128).ToArray():Array.Empty<ulong>();required.UnionWith(retained);
                // Inspect cache storage without calling BlobCache.Get: diagnostic snapshots
                // must not alter its LRU order, admit data or initiate network/disk requests.
                var entries=DiagnosticField(session.Blobs,"entries") as IDictionary;
                var blobs=new JArray();foreach(ulong id in required.OrderBy(v=>v).Take(128))
                {
                    var bytes=entries!=null&&entries.Contains(id)?DiagnosticField(entries[id],"Bytes") as byte[]:null;
                    var row=new JObject{["requested_id"]=id,["cached"]=bytes!=null,["byte_length"]=bytes?.Length};
                    if(bytes!=null)
                    {
                        try{var header=BinaryHeader.ReadWire(bytes);row["header_blob_id"]=header.BlobId;row["header_matches_request"]=header.BlobId==id;row["fourcc"]=header.FourCC;row["minor"]=header.Minor;row["flags"]=header.Flags;row["entity_idx"]=header.EntityIndex;row["payload_bytes"]=header.PayloadLength;}
                        catch(Exception error){row["header_error"]=error.ToString();}
                    }
                    if(p.points?.Residency!=null)row["point_gpu_slot"]=p.points.Residency.TryPointSlot(id,out var slot)?new JValue(slot):JValue.CreateNull();
                    blobs.Add(row);
                }
                var lookups=new JArray();if(DiagnosticField(session,"resourceLookups") is IDictionary pending)
                    foreach(DictionaryEntry item in pending)if(lookups.Count<32)lookups.Add(new JObject{["id"]=(ulong)item.Key,["task"]=(item.Value as Task)?.Status.ToString()});
                var outstanding=DiagnosticField(session,"outstandingBlobs") as IEnumerable<ulong>;
                var deferred=new JArray();if(DiagnosticField(session,"deferredBlobs") is IDictionary deferrals)
                    foreach(DictionaryEntry item in deferrals)if(deferred.Count<64)deferred.Add(new JObject{["id"]=(ulong)item.Key,["deadline"]=Convert.ToDouble(item.Value)});
                return new JObject{["cache_snapshot_without_lru_touch"]=true,["entities"]=entities,["requested_resources"]=blobs,
                    ["point_retained_ids"]=JArray.FromObject(retained),["point_scene_revision"]=JToken.FromObject(DiagnosticField(p,"pointSceneRevision")??-1L),["point_seek_pending"]=JToken.FromObject(DiagnosticField(p,"pointSeekPending")??false),
                    ["cache_bytes"]=session.Blobs.Bytes,["cache_hits"]=session.ResourceCacheHits,["cache_misses"]=session.ResourceCacheMisses,["network_requests"]=session.ResourceNetworkRequests,
                    ["outstanding_ids"]=JArray.FromObject(outstanding?.Take(128).ToArray()??Array.Empty<ulong>()),["disk_lookups"]=lookups,["deferred"]=deferred};
            }
            catch(Exception error){return new JObject{["diagnostic_snapshot_error"]=error.ToString()};}
        }
        string Diagnostics()=>"ready="+p.Ready+" workspace="+p.motion?.requested+" phase="+p.Session?.Go2Demo.Phase+" motion="+p.Session?.Go2Demo.MotionPhase+" reason="+p.Session?.Go2Demo.Reason+" camera="+p.GetComponentInChildren<Go2CameraClient>(true)?.Status+" presentation_error="+p.PresentationError+" connection_failure="+p.ConnectionFailure?.ToString();
        void Log(string title){events.Add(new JObject{["title"]=title,["stage"]=stage,["realtime"]=Now,["camera_revision"]=cameraRevision,["source_generation"]=p.Session?.Go2Demo.SourceGeneration??0,["navigation_outcome"]=p.Session?.Go2Demo.LastOutcome.ToString()});Debug.Log("GO2_REVIEW stage="+stage+" "+title);}
        void Next(string title){stage++;entered=Now;enteredCapture=PresentationTime.Seconds;Log(title);chapter(title);}
        public bool Tick()
        {
            if(completed)return true;
            WatchOutcomeOwner();
            if(!connection.IsCompleted)
            {
                if(p.ConnectionWizard.LastFailure!=null)wizardConnection.TrySetException(p.ConnectionWizard.LastFailure);
                else if(p.Session?.VerifiedConnection?.Endpoint==pairedEndpoint&&p.Session.Hello!=null&&!p.ConnectionWizard.OpenRequested)wizardConnection.TrySetResult(true);
            }
            if(connection.IsFaulted||connection.IsCanceled)connection.GetAwaiter().GetResult();
            CheckPairedConnection();
            InstallWireTrace();
            if(Now-entered>60)throw new TimeoutException("Go2 live review stage "+stage+" exceeded60s; "+Diagnostics()+"; "+RuntimeDiagnostics.ToString(Formatting.None));
            InjectPixels();
            var controls=p.Session?.Go2Demo;
            switch(stage)
            {
                case 0:
                    if(!connection.IsCompleted||controls?.Ready!=true||!p.Ready||p.Go2Outline==null||p.Go2Navigation==null||!ResidentCostmap()||!ResidentLidar())break;
                    Next("Live costmap and LiDAR from the running Go2 stack");break;
                case 1:
                    Look(p.MapBase.Center);if(Age<2)break;
                    preservedScale=p.motion.targetScale;ClickToggle();Next("Hide workspace and find the stationary robot");break;
                case 2:
                    if(p.motion.requested||p.Go2Outline?.Eligible!=true){outlineShown=-1;break;}
                    if(!initialPoseRecorded)RecordInitialObservedPose();
                    var robot=p.Go2Outline.WorldFromBase.MultiplyPoint3x4(new Vector3(0,.1f,0));Look(robot);
                    if(outlineShown<0)outlineShown=PresentationTime.Seconds;
                    if(PresentationTime.Seconds-outlineShown<1.5)break;
                    gesture=new Ray(p.view.transform.position,(robot-p.view.transform.position).normalized);
                    Need(p.Go2Outline.Raycast(gesture,out _),"Fresh detector outline must be the real ray target");
                    input.SubmitRay(gesture,false);input.SubmitRay(gesture,true);Next("Activate the physical robot outline to reveal the workspace");break;
                case 3:
                    input.SubmitRay(gesture,true);Need(controls.Phase==Go2CandidatePhase.None,"Reveal gesture must not create a destination");
                    if(Age<.5)break;input.SubmitRay(gesture,false);Need(p.motion.requested,"Outline activation did not reveal workspace");Need(Mathf.Abs(p.motion.targetScale-preservedScale)<Mathf.Max(.00001f,preservedScale*.0001f),"Reveal changed map scale");
                    Next("Move and scale the live workspace");break;
                case 4:
                    if(!ObserveExplicitResume())break;
                    Look(p.MapBase.Center);if(!p.motion.Interactive||Age<1)break;
                    Need(TryRimRay(out gesture),"Resident workspace rim must accept a production input ray");mapStart=p.motion.targetPosition;
                    input.SubmitRay(gesture,false);input.SubmitRay(gesture,true);Need(p.Manipulator.PointerWorkspaceCaptured,"Rim pointer did not start map manipulation");Next("Manipulate the map with the production grab control");break;
                case 5:
                    var drag=gesture;drag.origin+=p.view.transform.right*(.06f*Mathf.Clamp01((float)Age/.6f));input.SubmitRay(drag,true);
                    p.Manipulator.ScalePointerWorkspace(.10f*PresentationTime.DeltaTime);
                    if(Age<.8)break;input.SubmitRay(drag,false);Need(Vector3.Distance(mapStart,p.motion.targetPosition)>.02f,"Live workspace grab did not move the map");Need(controls.Phase==Go2CandidatePhase.None,"Workspace grab created a navigation goal");Next("Choose a destination on the costmap through visible LiDAR");break;
                case 6:
                    Look(p.MapBase.Center);if(!p.motion.Interactive||!controls.CanPlan||Age<1)break;
                    ClickCostmap(false);Next("Destination frozen — explicit Confirm or Cancel");break;
                case 7:
                    AssertCandidatePending();if(controls.Phase!=Go2CandidatePhase.Frozen||Age<1.2)break;Need(FixtureGoals()==baselineGoals,"Draft executed before Confirm");ClickNavigation(-120);Next("Confirm once and observe navigation execution");break;
                case 8:
                    Need(p.Go2Outline?.Eligible!=true,"Outline remained active during submission or motion: "+CandidateDiagnostics());
                    if(FixtureGoals()!=baselineGoals+1||(bool?)FixtureState()["active"]!=true||controls.Phase!=Go2CandidatePhase.Executing||Age<1.5)break;
                    finishCameraRevision=cameraRevision;SendFinish();completedReacquisition=controls.ReacquisitionGeneration;Next("Navigation completed — fresh visual reacquisition");break;
                case 9:
                    if(!FinishAcknowledged()||cameraRevision<=finishCameraRevision||controls.Phase!=Go2CandidatePhase.None||controls.ReacquisitionGeneration<=completedReacquisition||p.Go2Outline?.Eligible!=true||Age<1.5)break;
                    RequireOutcomeReceipt(Go2NavigationOutcome.Succeeded);
                    ValidateObservedPose("completion",true);
                    Need(FixtureGoals()==baselineGoals+1,"Confirm replayed the goal");Next("Select a second destination to demonstrate Stop");break;
                case 10:
                    Look(p.MapBase.Center);if(!p.motion.Interactive||!controls.CanPlan||Age<1)break;ClickCostmap(true);Next("Confirm the second destination");break;
                case 11:
                    AssertCandidatePending();if(controls.Phase!=Go2CandidatePhase.Frozen||Age<1)break;ClickNavigation(-120);Next("Robot moving — Stop remains available");break;
                case 12:
                    Need(p.Go2Outline?.Eligible!=true,"Moving robot outline must remain hidden");
                    if(FixtureGoals()!=baselineGoals+2||controls.Phase!=Go2CandidatePhase.Executing||Age<1.5)break;
                    baselineStops=(int?)FixtureState()["stops"]??0;completedReacquisition=controls.ReacquisitionGeneration;ClickNavigation(0);Next("Stop sent through the normal ARModule control path");break;
                case 13:
                    var state=FixtureState();if((int?)state["stops"]<=baselineStops||(bool?)state["active"]==true||controls.Phase!=Go2CandidatePhase.None||p.Go2Outline?.Eligible!=true||controls.ReacquisitionGeneration<=completedReacquisition||Age<1.5)break;
                    RequireOutcomeReceipt(Go2NavigationOutcome.Stopped);
                    ValidateObservedPose("stop",false);
                    Need(FixtureGoals()==baselineGoals+2,"Stop or reconnect replayed a navigation goal");Look(p.Go2Outline.WorldFromBase.MultiplyPoint3x4(new Vector3(0,.1f,0)));Next("Stationary robot reacquired from new calibrated camera frames");break;
                case 14:
                    Look(p.Go2Outline.WorldFromBase.MultiplyPoint3x4(new Vector3(0,.1f,0)));
                    if(Age<2||p.Go2Outline?.Eligible!=true)break;completed=true;if(outcomeOwner!=null)outcomeOwner.Changed-=ObserveOutcome;Log("Complete authenticated live showcase journey");return true;
            }
            return false;
        }
        void InstallWireTrace()
        {
            wireLog.SampleTransport(p.Session);
            if(p.Session?.VerifiedConnection?.Endpoint!=pairedEndpoint||p.Session.Hello==null)return;
            var transport=DiagnosticField(p.Session,"hostTransport");if(transport==null)return;
            var field=transport.GetType().GetField("socket",BindingFlags.Instance|BindingFlags.NonPublic);var socket=field?.GetValue(transport) as WebSocket;
            if(socket==null||socket is TracedSocket||socket.State!=WebSocketState.Open)return;
            field.SetValue(transport,new TracedSocket(socket,wireLog));wireLog.Installed();
        }
        sealed class WireLog
        {
            const int MaximumEntries=512,MaximumBytes=1024*1024;
            readonly object gate=new object();readonly Queue<(JObject Value,int Bytes)> entries=new Queue<(JObject,int)>();
            readonly JArray transportSamples=new JArray();double nextSample;
            public void SampleTransport(RerunXRSession session)
            {
                if(session==null||Seconds<nextSample)return;nextSample=Seconds+.25;
                var gate=DiagnosticField(session,"transportLookaheadGate");if(gate==null)return;
                lock(gate){var queue=DiagnosticField(session,"readyTransportFrames") as ICollection;
                    var sample=new JObject{["realtime"]=Seconds,["ready_frames"]=queue?.Count,["borrowed_frames"]=Convert.ToInt32(DiagnosticField(session,"borrowedTransportFrames")),["queued_bytes"]=Convert.ToInt64(DiagnosticField(session,"queuedTransportBytes")),["serial"]=Convert.ToInt64(DiagnosticField(session,"transportSerial")),["read_status"]=(DiagnosticField(session,"resourceTransportRead")as Task)?.Status.ToString(),["pump_status"]=(DiagnosticField(session,"transportPump")as Task)?.Status.ToString()};
                    if(transportSamples.Count>=256)transportSamples.RemoveAt(0);transportSamples.Add(sample);}
            }
            readonly long origin=System.Diagnostics.Stopwatch.GetTimestamp();readonly double originSeconds;int bytes,dropped,installed;long serial;
            public WireLog(double seconds){originSeconds=seconds;}
            double Seconds=>originSeconds+(System.Diagnostics.Stopwatch.GetTimestamp()-origin)/(double)System.Diagnostics.Stopwatch.Frequency;
            public void Installed(){lock(gate)installed++;}
            public void Add(string direction,string phase,JObject payload)
            {
                if(payload==null)return;var value=(JObject)payload.DeepClone();
                foreach(var property in value.Descendants().OfType<JProperty>().Where(v=>v.Name=="camera_ticket"||v.Name=="token"||v.Name=="pin").ToArray())property.Remove();
                var item=new JObject{["direction"]=direction,["phase"]=phase,["realtime"]=Seconds,["utc"]=DateTime.UtcNow.ToString("O"),["payload"]=value};
                int size=Encoding.UTF8.GetByteCount(item.ToString(Formatting.None))+32;
                lock(gate){if(size>MaximumBytes){dropped++;return;}item["sequence"]=++serial;while(entries.Count>=MaximumEntries||bytes+size>MaximumBytes){bytes-=entries.Dequeue().Bytes;dropped++;}entries.Enqueue((item,size));bytes+=size;}
            }
            public JObject Snapshot(){lock(gate)return new JObject{["transport_samples"]=transportSamples.DeepClone(),["installed_connections"]=installed,["bounded_bytes"]=bytes,["dropped_entries"]=dropped,["entries"]=new JArray(entries.Select(v=>v.Value.DeepClone()))};}
        }
        sealed class TextFragments:IDisposable
        {
            const int MaximumTextBytes=4*1024*1024;readonly object gate=new object();readonly MemoryStream text=new MemoryStream();bool discarded;
            public JObject Accept(ReadOnlyMemory<byte> memory,WebSocketMessageType type,bool end)
            {
                lock(gate)try{
                    if(type!=WebSocketMessageType.Text){text.SetLength(0);discarded=false;return null;}
                    if(text.Length+memory.Length>MaximumTextBytes){discarded=true;text.SetLength(0);}
                    if(!discarded)text.Write(memory.Span);
                    if(!end)return null;var content=discarded?null:Encoding.UTF8.GetString(text.GetBuffer(),0,(int)text.Length);text.SetLength(0);discarded=false;
                    if(content==null)return null;var value=JObject.Parse(content);var kind=(string)value["type"];return kind=="go2_request"||kind=="go2_state"||kind=="go2_result"?value:null;
                }catch{return null;}
            }
            public void Dispose(){lock(gate)text.Dispose();}
        }
        sealed class TracedSocket:WebSocket
        {
            readonly WebSocket inner;readonly WireLog log;readonly TextFragments sent=new TextFragments(),received=new TextFragments();
            public TracedSocket(WebSocket socket,WireLog trace){inner=socket;log=trace;}
            public override WebSocketCloseStatus? CloseStatus=>inner.CloseStatus;
            public override string CloseStatusDescription=>inner.CloseStatusDescription;
            public override string SubProtocol=>inner.SubProtocol;
            public override WebSocketState State=>inner.State;
            public override void Abort()=>inner.Abort();
            public override Task CloseAsync(WebSocketCloseStatus status,string description,CancellationToken cancellation)=>inner.CloseAsync(status,description,cancellation);
            public override Task CloseOutputAsync(WebSocketCloseStatus status,string description,CancellationToken cancellation)=>inner.CloseOutputAsync(status,description,cancellation);
            public override async Task SendAsync(ArraySegment<byte> buffer,WebSocketMessageType type,bool end,CancellationToken cancellation)
            {
                var payload=sent.Accept(new ReadOnlyMemory<byte>(buffer.Array,buffer.Offset,buffer.Count),type,end);log.Add("send","started",payload);
                try{await inner.SendAsync(buffer,type,end,cancellation).ConfigureAwait(false);log.Add("send","completed",payload);}catch{log.Add("send","failed",payload);throw;}
            }
            public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer,CancellationToken cancellation)
            {
                var result=await inner.ReceiveAsync(buffer,cancellation).ConfigureAwait(false);log.Add("receive","completed",received.Accept(new ReadOnlyMemory<byte>(buffer.Array,buffer.Offset,result.Count),result.MessageType,result.EndOfMessage));return result;
            }
            public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer,WebSocketMessageType type,bool end,CancellationToken cancellation=default)
            {
                var payload=sent.Accept(buffer,type,end);log.Add("send","started",payload);try{await inner.SendAsync(buffer,type,end,cancellation).ConfigureAwait(false);log.Add("send","completed",payload);}catch{log.Add("send","failed",payload);throw;}
            }
            public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer,CancellationToken cancellation=default)
            {
                var result=await inner.ReceiveAsync(buffer,cancellation).ConfigureAwait(false);log.Add("receive","completed",received.Accept(buffer.Slice(0,result.Count),result.MessageType,result.EndOfMessage));return result;
            }
            public override void Dispose(){inner.Dispose();sent.Dispose();received.Dispose();}
        }
        void WatchOutcomeOwner()
        {
            var controls=p.Session?.Go2Demo;if(ReferenceEquals(controls,outcomeOwner))return;
            if(outcomeOwner!=null)outcomeOwner.Changed-=ObserveOutcome;outcomeOwner=controls;
            if(outcomeOwner!=null)outcomeOwner.Changed+=ObserveOutcome;
        }
        void ObserveOutcome()
        {
            if(outcomeOwner!=null){var diagnostic=CandidateDiagnostics();var key=diagnostic.ToString(Formatting.None);if(key!=lastControlDiagnostic){lastControlDiagnostic=key;events.Add(new JObject{["title"]="Control state transition",["stage"]=stage,["realtime"]=Now,["diagnostics"]=diagnostic});}}

            // The production session alone correlates confirmation, backend generation,
            // interaction revision and navigation sequence. Record that observed fact at
            // its Changed event, before any later source retirement clears UI feedback.
            if(outcomeOwner==null||expectedOutcomeRequest==null||outcomeReceipt!=null||!ReferenceEquals(outcomeOwner,p.Session?.Go2Demo)||!outcomeOwner.Ready||outcomeOwner.LastOutcome!=expectedTerminal||outcomeOwner.SourceGeneration!=(ulong)expectedOutcomeRequest["source_generation"])return;
            var actual=outcomeOwner.LastControlRequest;
            if(!JToken.DeepEquals(actual?["request_id"],expectedOutcomeRequest["request_id"])||(string)actual?["action"]!=(string)expectedOutcomeRequest["action"])return;
            var backend=outcomeOwner.Backend;
            outcomeReceipt=new JObject{["request_id"]=expectedOutcomeRequest["request_id"].DeepClone(),["action"]=expectedOutcomeRequest["action"].DeepClone(),["source_generation"]=outcomeOwner.SourceGeneration,["outcome"]=outcomeOwner.LastOutcome.ToString(),["observed_realtime"]=Now,["backend_generation"]=backend?["generation"]?.DeepClone(),["nav_sequence"]=backend?["nav_sequence"]?.DeepClone()};
            outcomeReceipts.Add(outcomeReceipt.DeepClone());events.Add(new JObject{["title"]="Observed authoritative "+expectedTerminal+" outcome",["stage"]=stage,["realtime"]=Now,["receipt"]=outcomeReceipt.DeepClone()});
        }
        void RequireOutcomeReceipt(Go2NavigationOutcome outcome)
            =>Need(outcomeReceipt!=null&&(string)outcomeReceipt["outcome"]==outcome.ToString()&&JToken.DeepEquals(outcomeReceipt["request_id"],expectedOutcomeRequest?["request_id"]),"No correlated authoritative "+outcome+" outcome was observed before fresh reacquisition: "+CandidateDiagnostics());
        void CheckPairedConnection()
        {
            if(p.Session?.VerifiedConnection?.Endpoint==pairedEndpoint||connection.Status==TaskStatus.RanToCompletion)pairedConnectionObserved=true;
            if(!pairedConnectionObserved)return;
            var failure=p.ConnectionFailure;
            // Ignore a pre-existing placeholder endpoint failure until this explicit
            // paired attempt has actually attached. Surface the original parser chain.
            if(failure!=null&&!ReferenceEquals(failure,initialConnectionFailure))throw new InvalidOperationException("The actual paired Go2 connection failed: "+p.Status,failure);
            if(p.Session==null)throw new IOException("The actual paired Go2 session was cleared after attachment. "+Diagnostics(),failure!=initialConnectionFailure?failure:null);
        }
        void InjectPixels()
        {
            ReloadCameraFixture();
            var client=p.GetComponentInChildren<Go2CameraClient>(true);if(client==null)return;client.FixtureFramesForVerification=true;
            if(!client.ReadyForCameraFrame)return;
            var provider=client.GetComponent<Go2CameraCapture>();var matrix=new Matrix4x4();var values=(JArray)calibration["room_from_optical"];
            for(int row=0;row<4;row++)for(int col=0;col<4;col++)matrix[row,col]=(float)values[row*4+col];
            client.SubmitFrame(new Go2CameraFrame{CaptureId=++captureId,CaptureTimeNs=(long)(Now*1e9),CapturedAt=Now,CameraGeneration=1,CalibrationGeneration=1,
                TrackingGeneration=provider.TrackingGeneration,Width=(int)calibration["width"],Height=(int)calibration["height"],
                Intrinsics=((JArray)calibration["intrinsics"]).Values<float>().ToArray(),RoomFromOptical=matrix,Gray=pixels});
        }
        void ReloadCameraFixture()
        {
            // The writer publishes immutable pairs before atomically replacing this pointer.
            // Never read a new JSON calibration with a former revision's pixel buffer.
            var manifest=JObject.Parse(File.ReadAllText(Path.Combine(fixtureDirectory,"camera-current.json")));
            long revision=(long)manifest["revision"];Need(revision>0&&revision>=cameraRevision,"Camera fixture revision regressed");
            if(revision==cameraRevision)return;
            var metadataName=(string)manifest["metadata_file"];var grayName=(string)manifest["gray_file"];
            Need(!string.IsNullOrEmpty(metadataName)&&Path.GetFileName(metadataName)==metadataName&&!string.IsNullOrEmpty(grayName)&&Path.GetFileName(grayName)==grayName,"Camera pair must use local immutable filenames");
            var nextCalibration=JObject.Parse(File.ReadAllText(Path.Combine(fixtureDirectory,metadataName)));
            var nextPixels=File.ReadAllBytes(Path.Combine(fixtureDirectory,grayName));
            Need(nextPixels.Length==checked((int)nextCalibration["width"]*(int)nextCalibration["height"]),"Raster fixture byte count");
            var expected=(JArray)manifest["expected_room_from_base"];Need(expected!=null&&expected.Count==16,"Expected room pose oracle missing");
            var pose=new Matrix4x4();for(int row=0;row<4;row++)for(int col=0;col<4;col++)pose[row,col]=(float)expected[row*4+col];
            Need(Mathf.Abs(pose.determinant-1)<.0001f,"Expected room pose oracle must be rigid");
            calibration=nextCalibration;pixels=nextPixels;cameraManifest=manifest;expectedRoomFromBase=pose;cameraRevision=revision;
            Log("Load immutable calibrated camera raster revision "+revision);
        }
        Vector3 ManifestNativePosition()
        {
            var position=(JArray)cameraManifest["native_position"];Need(position!=null&&position.Count==3,"Native pose oracle missing");
            return new Vector3((float)position[0],(float)position[1],(float)position[2]);
        }
        Vector3 ExpectedWorldPosition(Matrix4x4 expected)
        {
            // Oracle only: this matrix never enters SubmitFrame or ApplyObservation.
            var roomPose=Go2RobotOutlinePresenter.UnityRoomFromNativeBase(expected);
            var room=p.view.transform.parent;return (room!=null?room.localToWorldMatrix:Matrix4x4.identity).MultiplyPoint3x4(roomPose.MultiplyPoint3x4(Vector3.zero));
        }
        void RecordInitialObservedPose()
        {
            var observed=p.Go2Outline.WorldFromBase.MultiplyPoint3x4(Vector3.zero);
            Need(Vector3.Distance(observed,ExpectedWorldPosition(expectedRoomFromBase))<.035f,"Initial detected outline differs from calibrated camera/native pose oracle");
            initialExpectedRoomFromBase=expectedRoomFromBase;initialObservedWorldPosition=observed;initialNativePosition=ManifestNativePosition();initialPoseRecorded=true;
            Log("Initial actual detector pose matches native room-space oracle");
        }
        void ValidateObservedPose(string outcome,bool requireMovement)
        {
            Need(initialPoseRecorded,"Initial observed pose required before movement");
            var actual=p.Go2Outline.WorldFromBase.MultiplyPoint3x4(Vector3.zero);var expectedWorld=ExpectedWorldPosition(expectedRoomFromBase);
            Need(Vector3.Distance(actual,expectedWorld)<.035f,"Fresh "+outcome+" detector pose does not match moved physical robot oracle");
            var expectedDelta=expectedWorld-ExpectedWorldPosition(initialExpectedRoomFromBase);var observedDelta=actual-initialObservedWorldPosition;
            var nativeDelta=ManifestNativePosition()-initialNativePosition;
            var roomDelta=new Vector3(-nativeDelta.y,nativeDelta.z,-nativeDelta.x);
            var expectedRoomDelta=expectedRoomFromBase.MultiplyPoint3x4(Vector3.zero)-initialExpectedRoomFromBase.MultiplyPoint3x4(Vector3.zero);
            Need(Vector3.Distance(expectedRoomDelta,roomDelta)<.0001f,"Physical outline displacement must use native metres exactly once without AR XY correction");
            if(requireMovement)Need(expectedDelta.magnitude>.05f,"Movement completion must actually move the detected robot in room space");
            Need(Vector3.Distance(observedDelta,expectedDelta)<.04f,"A reused pre-movement outline cannot establish reacquisition");
            if(requireMovement)movedPoseVerified=true;
            events.Add(new JObject{["title"]=outcome+" moved robot pose verified from actual camera raster",["camera_revision"]=cameraRevision,
                ["native_delta"]=JArray.FromObject(new[]{nativeDelta.x,nativeDelta.y,nativeDelta.z}),
                ["expected_world_delta"]=JArray.FromObject(new[]{expectedDelta.x,expectedDelta.y,expectedDelta.z}),
                ["observed_world_delta"]=JArray.FromObject(new[]{observedDelta.x,observedDelta.y,observedDelta.z})});
        }
        void Look(Vector3 target){var direction=target-p.view.transform.position;if(direction.sqrMagnitude>.0001f)p.view.transform.rotation=Quaternion.Slerp(p.view.transform.rotation,Quaternion.LookRotation(direction,Vector3.up),1-Mathf.Exp(-PresentationTime.DeltaTime*4));}
        void Click(Ray ray){input.SubmitRay(ray,false);input.SubmitRay(ray,true);input.SubmitRay(ray,false);}
        void ClickCostmap(bool second)
        {
            var controls=p.Session.Go2Demo;Need(controls.CanPlan,"Costmap click requires ready planning controls: "+CandidateDiagnostics());
            Need(TryCostmapRay(second,out gesture),"Resident costmap must expose a visible ray clear of overlay controls");
            var before=controls.LastCandidateRequest?["request_id"]?.DeepClone();costmapStops=(int?)FixtureState()["stops"]??0;
            lastCostmapClick=new JObject{["before"]=CandidateDiagnostics(),["nav_overlay_hit"]=p.Go2Navigation.RaycastDistance(gesture,out _),["menu_overlay_hit"]=p.NavigationMenu.RaycastDistance(gesture,out _)};
            input.SubmitRay(gesture,false);input.SubmitRay(gesture,true);lastCostmapClick["pressed_target_kind"]=input.LastTargetKind;lastCostmapClick["pressed"]=CandidateDiagnostics();input.SubmitRay(gesture,false);lastCostmapClick["after"]=CandidateDiagnostics();
            Need((int?)lastCostmapClick["pressed_target_kind"]==28&&(controls.Phase==Go2CandidatePhase.Checking||controls.Phase==Go2CandidatePhase.Frozen)&&!JToken.DeepEquals(before,controls.LastCandidateRequest?["request_id"]),"Costmap pointer did not create a candidate request: "+lastCostmapClick);
            Need(((int?)FixtureState()["stops"]??0)==costmapStops,"Costmap selection activated Stop instead of navigation");
        }
        void AssertCandidatePending()
        {
            Need(((int?)FixtureState()["stops"]??0)==costmapStops,"Costmap selection unexpectedly delivered Stop: "+CandidateDiagnostics());
            Need(p.Session.Go2Demo.Phase==Go2CandidatePhase.Checking||p.Session.Go2Demo.Phase==Go2CandidatePhase.Frozen,"Candidate was rejected or invalidated: "+CandidateDiagnostics());
            Need(Age<=4||p.Session.Go2Demo.Phase==Go2CandidatePhase.Frozen,"Candidate did not freeze within4s: "+CandidateDiagnostics());
        }
        public static bool ClearCostmapOverlayRay(Go2NavigationPresentation navigation,AppNavigationPanel menu,Ray ray)
            =>!(navigation?.RaycastDistance(ray,out _)??false)&&!(menu?.RaycastDistance(ray,out _)??false);
        void ClickToggle()
        {
            var frame=p.NavigationMenu.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t=>t.name=="Screen menu");Need(frame!=null,"Workspace toggle frame missing");
            var point=frame.TransformPoint(new Vector3(110,0,0));var ray=new Ray(point-frame.forward*.2f,frame.forward);Need(p.NavigationMenu.RaycastDistance(ray,out _)&&p.NavigationMenu.ContactFrame(ray)==frame,"Visible workspace toggle must be the actual production input target");Need(p.motion.requested,"Hide gesture requires the visible workspace");Click(ray);Need(!p.motion.requested,"Actual workspace-toggle pointer did not hide the workspace");
        }
        bool ObserveExplicitResume()
        {
            var controls=p.Session.Go2Demo;
            if(!controls.SafetySupported)return true; // Old protocol-v2 has no Resume operation.
            if(!resumeClicked)
            {
                if(Age<1.2||!controls.CanResume)return false;
                Need(controls.SafetyStopped&&!controls.CanPlan,"Explicit Resume must start from an authoritative latched Stop");
                var root=p.Go2Navigation.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t=>t.name=="Go2 Resume control");Need(root!=null&&root.gameObject.activeInHierarchy,"Resume operation control is missing after outline reveal");
                var point=root.TransformPoint(Vector3.zero);var ray=new Ray(point-root.forward*.2f,root.forward);Need(p.Go2Navigation.RaycastDistance(ray,out _),"Visible Resume operation does not expose a production pointer surface");
                var before=controls.LastControlRequest?["request_id"]?.DeepClone();resumeBaselineSequence=controls.SafetySequence;resumeSource=controls.SourceGeneration;Click(ray);
                var request=controls.LastControlRequest;Need((string)request?["action"]=="resume"&&!JToken.DeepEquals(before,request?["request_id"]),"Production Resume pointer failed to send exactly one explicit operation: "+CandidateDiagnostics());
                Need(controls.ResumePending&&!controls.CanPlan&&controls.Phase==Go2CandidatePhase.None,"Resume gesture created navigation or skipped canonical recovery");
                resumeClicked=true;resumeClickedAt=Now;resumeRequest=SafeControl(request);Log("Explicit Resume operation pressed after outline reveal");chapter("Resume operation explicitly before choosing a destination");return false;
            }
            Need(controls.SourceGeneration==resumeSource,"Resume was interrupted by a source change");
            Need(FixtureGoals()==baselineGoals,"Resume operation executed or replayed navigation");
            if(!resumeCanonicalObserved)
            {
                Need(Now-resumeClickedAt<=8,"Explicit Resume did not receive canonical recovery within8s: "+CandidateDiagnostics());
                if(controls.ResumePending)return false;
                Need(controls.LastResumeResult==null||(bool?)controls.LastResumeResult["ok"]!=false,"Explicit Resume was rejected: "+CandidateDiagnostics());
                if(!controls.SafetyFresh||controls.SafetyStopped||controls.SafetySequence<=resumeBaselineSequence)return false;
                resumeCanonicalObserved=true;resumeObservedAt=Now;resumeReceipt=new JObject{["request_id"]=resumeRequest["request_id"],["source_generation"]=resumeSource,["safety_sequence"]=controls.SafetySequence,["stopped"]=false,["realtime"]=Now};
                Log("Fresh canonical safety confirms explicit Resume without goal execution");
            }
            Need(!controls.SafetyStopped,"A newer Stop relatched operation before selection");return Now-resumeObservedAt>=1;
        }
        void ClickNavigation(float x)
        {
            WatchOutcomeOwner();var before=outcomeOwner.LastControlRequest?["request_id"]?.DeepClone();
            var panel=p.Go2Navigation.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t=>t.name=="Go2 navigation confirmation");Need(panel!=null,"Navigation panel missing");
            var point=panel.TransformPoint(new Vector3(x,-35,0));var ray=new Ray(point-panel.forward*.2f,panel.forward);Need(p.Go2Navigation.RaycastDistance(ray,out _),"Navigation control is not interactive");Click(ray);
            var request=outcomeOwner.LastControlRequest;var action=x==0?"stop":"confirm";Need((string)request?["action"]==action&&!JToken.DeepEquals(before,request?["request_id"]),"Production navigation pointer did not issue its explicit "+action+" request");
            expectedTerminal=x==0?Go2NavigationOutcome.Stopped:Go2NavigationOutcome.Succeeded;outcomeReceipt=null;expectedOutcomeRequest=SafeControl(request);expectedOutcomeRequest["source_generation"]=outcomeOwner.SourceGeneration;
        }
        uint Hero=>p.points.SpatialViews?.HeroView??0;
        bool ResidentCostmap()=>p.meshes.PickDraws(Hero).Any(d=>(string)d.Entity.Parameters["entity_path"]==p.Session.Go2Demo.CostmapPath&&d.Mesh!=null&&d.Texture!=null);
        bool ResidentLidar()=>p.points.PickDraws(Hero).Any(d=>d.Count>0);
        bool TryRimRay(out Ray ray)
        {
            for(int angle=0;angle<360;angle+=15){var a=angle*Mathf.Deg2Rad;var point=p.MapBase.transform.TransformPoint(new Vector3(Mathf.Sin(a)*p.MapBase.RimRadius,0,Mathf.Cos(a)*p.MapBase.RimRadius));if(!p.MapBase.IsRim(point))continue;var candidate=new Ray(p.view.transform.position,(point-p.view.transform.position).normalized);if(p.Manipulator.WorkspaceRaycast(candidate,out var distance)&&input.NearestUiDistance(candidate)>distance){ray=candidate;return true;}}
            ray=default;return false;
        }
        bool TryCostmapRay(bool second,out Ray ray)
        {
            foreach(var draw in p.meshes.PickDraws(Hero))
            {
                if((string)draw.Entity.Parameters["entity_path"]!=p.Session.Go2Demo.CostmapPath||draw.Mesh==null||draw.Texture==null||draw.Mesh.Vertices!=4)continue;
                var corners=new Vector3[4];using(var reader=new BinaryReader(new MemoryStream(draw.Mesh.Frame,false))){reader.BaseStream.Position=BinaryHeader.Size+8;for(int i=0;i<4;i++)corners[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());}
                var transform=draw.Scene*draw.RootFromGeometry;var values=second?new[]{.7f,.3f,.5f,.85f,.15f,.95f,.05f,.4f,.6f}:new[]{.3f,.7f,.5f,.15f,.85f,.05f,.95f,.4f,.6f};foreach(var u in values)foreach(var v in values)
                {
                    var local=Vector3.Lerp(Vector3.Lerp(corners[0],corners[1],u),Vector3.Lerp(corners[3],corners[2],u),v);var point=transform.MultiplyPoint3x4(local);
                    var candidate=new Ray(p.view.transform.position,(point-p.view.transform.position).normalized);
                    // Costmap geometry is not UI: even a farther overlay can own the press.
                    // A release hover is insufficient evidence that the preceding press reached the map.
                    if(!float.IsPositiveInfinity(input.NearestUiDistance(candidate))||!ClearCostmapOverlayRay(p.Go2Navigation,p.NavigationMenu,candidate))continue;
                    if(!Go2CostmapPicker.TryPick(p.meshes,Hero,p.Session.Go2Demo.CostmapPath,candidate,out var hit))continue;
                    var offered=p.Session.Go2Demo.OfferViewFromRoot;var context=ViewContext.Read(hit.Entity.Parameters);
                    if(offered!=null&&(offered.Length!=12||context.ViewFromRoot.Where((value,index)=>Math.Abs(value-offered[index])>1e-6*Math.Max(1,Math.Abs(value))).Any()))continue;
                    ray=candidate;return true;
                }
            }
            ray=default;return false;
        }
        JObject FixtureState()=>JObject.Parse(File.ReadAllText(Path.Combine(controlDirectory,"fixture-state.json")));
        int FixtureGoals()=>(FixtureState()["goals"] as JArray)?.Count??0;
        void SendFinish()
        {
            Need(!finishSent,"Fixture finish may execute only once");finishSent=true;var path=Path.Combine(controlDirectory,"fixture-command.json");
            commandId=File.Exists(path)?(long)JObject.Parse(File.ReadAllText(path))["id"]+1:1;
            var temporary=path+".unity.tmp";File.WriteAllText(temporary,new JObject{["id"]=commandId,["action"]="finish",["phase"]="succeeded"}.ToString(Formatting.None));
            if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
        }
        bool FinishAcknowledged()
        {
            var path=Path.Combine(controlDirectory,"fixture-reply.json");if(!File.Exists(path))return false;var reply=JObject.Parse(File.ReadAllText(path));if((long?)reply["id"]!=commandId)return false;Need(reply["error"]?.Type==JTokenType.Null,"Fixture rejected terminal navigation outcome: "+reply["error"]);return true;
        }
    }
}
#endif
