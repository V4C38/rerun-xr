#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public enum Go2CandidatePhase { None, Checking, Frozen, Submitting, Executing }
    public enum Go2NavigationOutcome { None, Succeeded, Failed, Stopped, Superseded }

    /// <summary>Authenticated owner-context Go2 control. Drafts are bounded, single-use and never recovered.</summary>
    public sealed class Go2DemoSession : IDisposable
    {
        readonly Func<object,CancellationToken,Task> send;
        readonly Func<double> now;
        ulong serial,pendingCandidate,pendingConfirm,revision;
        double candidateDeadline,pendingDeadline;
        bool disposed,negotiated;ulong motionBaseline;
        public bool MotionUncertain{get;private set;}
        public bool LocalTrackingValid{get;private set;}
        JObject? state;
        sealed class ExecutionFeedback
        {public JToken? ConfirmationBaseline;public ulong BackendGeneration,NavSequence,StopRevision;public bool Stopping;}
        Task trackingRetirement=Task.CompletedTask,ownedRetirement=Task.CompletedTask;ulong ownedRetirementGeneration,ownedRetirementIntent,localIntentGeneration;
        Task workspaceSync=Task.CompletedTask;ulong workspaceSyncGeneration;bool? workspaceSyncedVisible;
        ExecutionFeedback? executionFeedback;double outcomeUntil;string reason="Go2 demo unavailable";
        JObject? lastControlRequest,lastCandidateRequest,lastCandidateResult;ulong lastCandidateRequestId;string? candidateFeedback;double candidateFeedbackUntil;
        public const double SafetyFreshnessSeconds=2,ResumeTimeoutSeconds=6;
        bool safetyKnown,safetyStopped,safetyCanResume;string? safetyStopId,safetyEpoch,resumeEpoch,resumeStopId,resumeFeedback;
        ulong safetySequence,safetyBackendGeneration,pendingResume,resumeSourceGeneration,resumeSafetySequence;double safetyReceivedAt=double.NegativeInfinity,resumeDeadline,resumeFeedbackUntil;
        JObject? lastResumeResult;
        public bool SafetySupported=>safetyKnown;
        public ulong SafetySequence=>safetySequence;
        public bool SafetyStopped=>safetyKnown&&safetyStopped;
        public string? SafetyStopId=>safetyStopId;
        public bool SafetyFresh=>safetyKnown&&Ready&&safetyBackendGeneration!=0&&!string.IsNullOrEmpty(safetyEpoch)&&now()-safetyReceivedAt<=SafetyFreshnessSeconds&&(bool?)state?["backend"]?["connected"]==true&&Unsigned(state?["backend"]?["generation"])==safetyBackendGeneration&&safetyEpoch==(string?)state?["backend"]?["interaction"]?["epoch"];
        public bool ResumePending=>pendingResume!=0;
        public bool CanResume=>Ready&&LocalTrackingValid&&SafetyFresh&&SafetyStopped&&safetyCanResume&&!SharedMotionActive&&!MotionUncertain&&!ResumePending&&Phase==Go2CandidatePhase.None&&!string.IsNullOrEmpty(safetyEpoch)&&!string.IsNullOrEmpty(safetyStopId)&&state?["backend"]?["interaction"]?["authority"]?.Type==JTokenType.Null;
        public JObject? LastResumeResult=>lastResumeResult==null?null:(JObject)lastResumeResult.DeepClone();
        public JObject? LastControlRequest=>lastControlRequest==null?null:(JObject)lastControlRequest.DeepClone();
        public JObject? LastCandidateRequest=>lastCandidateRequest==null?null:(JObject)lastCandidateRequest.DeepClone();
        public JObject? LastCandidateResult=>lastCandidateResult==null?null:(JObject)lastCandidateResult.DeepClone();
        public string? LastInvalidationReason{get;private set;}
        public bool CandidateFeedbackVisible=>Ready&&Phase==Go2CandidatePhase.None&&candidateFeedback!=null&&now()<candidateFeedbackUntil;
        public Go2NavigationOutcome LastOutcome{get;private set;}
        public bool TerminalFeedbackVisible=>Ready&&LocalTrackingValid&&!SharedMotionActive&&now()<outcomeUntil;
        public bool SharedMotionActive=>state?["backend"] is JObject backend&&((string?)backend["nav"]?["state"]=="following_path"||backend["interaction"]?["active_goal"]is JToken goal&&goal.Type!=JTokenType.Null);
        string StatusReason()
        {
            if(Ready&&SharedMotionActive)return "Robot moving";
            if(Ready&&!LocalTrackingValid)return "Headset tracking unavailable. Hold still to continue.";
            if(ResumePending)return "Resuming operation…";
            if(resumeFeedback!=null&&now()<resumeFeedbackUntil)return resumeFeedback;
            if(CandidateFeedbackVisible)return candidateFeedback!;
            if(TerminalFeedbackVisible)switch(LastOutcome)
            {case Go2NavigationOutcome.Succeeded:return "Navigation completed · looking for marker";case Go2NavigationOutcome.Failed:return "Navigation failed · looking for marker";case Go2NavigationOutcome.Stopped:return "Robot stopped · looking for marker";case Go2NavigationOutcome.Superseded:return "Navigation changed by another controller";}
            if(Ready&&SafetySupported&&!SafetyFresh)return "Waiting for fresh robot safety status…";
            if(Ready&&SafetyStopped)return CanResume?"Stopped · Resume operation":"Waiting for robot recovery…";
            return reason;
        }
        public Go2DemoSession(Func<object,CancellationToken,Task> sender,Func<double>? clock=null){send=sender;now=clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d);}
        public bool Enabled=>negotiated&&state!=null&&!disposed;
        public bool Ready=>Enabled&&(bool?)state?["ready"]==true;
        public bool CanPlan=>Ready&&LocalTrackingValid&&!SharedMotionActive&&!MotionUncertain&&!ResumePending&&(!SafetySupported||SafetyFresh&&!SafetyStopped)&&(MotionPhase==null||MotionPhase=="stationary");
        public ulong SourceGeneration=>state?["source_generation"]==null?0:StrictJson.Unsigned64(state["source_generation"]);
        public ulong Revision=>revision;
        public ulong InvalidationGeneration{get;private set;}
        public string Reason {get=>StatusReason();private set=>reason=value;}
        public string? CostmapPath=>(string?)state?["costmap_path"];
        public string? StoreId=>(string?)state?["store_id"];
        public string? Timeline=>(string?)state?["timeline"];
        public uint OfferViewId=>state?["offer_view_id"]?.Type==JTokenType.Integer?checked((uint)StrictJson.Unsigned64(state["offer_view_id"])):0;
        public double[]? OfferViewFromRoot=>state?["offer_view_from_root"] is JArray matrix?matrix.Values<double>().ToArray():null;
        public ulong OfferId=>state?["offer_id"]?.Type==JTokenType.Integer?StrictJson.Unsigned64(state["offer_id"]):0;
        public long OfferSampleTime=>(long?)state?["offer_sample_time"]??0;
        public ulong ReacquisitionGeneration=>state?["reacquisition_generation"]==null?0:StrictJson.Unsigned64(state["reacquisition_generation"]);
        public string? MotionPhase=>(string?)state?["motion_phase"];
        public bool DetectorAvailable=>Ready&&(bool?)state?["detector_status"]?["available"]==true;
        public string? DetectorReason=>(string?)state?["detector_status"]?["reason"];
        public bool OutlineEligible=>Ready&&DetectorAvailable&&LocalTrackingValid&&!MotionUncertain&&!SharedMotionActive&&(bool?)state?["outline_eligible"]==true;
        public string? CameraTicket=>(string?)state?["camera_ticket"];
        public string? CameraPath=>(string?)state?["camera_path"];
        public JObject? Backend=>state?["backend"] is JObject backend?(JObject)backend.DeepClone():null;
        public Go2CandidatePhase Phase {get;private set;}
        public string? CandidateId {get;private set;}
        double[]? candidatePosition;
        public double[]? CandidatePosition=>candidatePosition==null?null:(double[])candidatePosition.Clone();
        public double RemainingSeconds=>Phase==Go2CandidatePhase.Frozen?Math.Max(0,candidateDeadline-now()):0;
        public event Action? Changed;
        public void Negotiate(JObject hello){negotiated=(hello["extensions"]as JArray)?.Values<string>().Contains("go2_demo")==true;if(!negotiated)Invalidate("Go2 demo unavailable");}
        public void ReceiveState(JObject value)
        {
            if(!negotiated)throw new InvalidDataException("Go2 demo was not negotiated");
            if(value["source_generation"]?.Type!=JTokenType.Integer||value["ready"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Malformed Go2 state");
            ValidateSafety(value["backend"]);
            var generation=StrictJson.Unsigned64(value["source_generation"]);
            var effective=value["candidate_position"]is JArray point?ReadPosition(point):null;
            var effectiveGoal=value["effective_goal_position"]is JArray goal?ReadPosition(goal):null;
            if(generation==0)throw new InvalidDataException("Go2 source generation must be nonzero");
            if(state!=null&&generation<SourceGeneration)return;
            if(state!=null&&generation!=SourceGeneration){candidateFeedback=null;MotionUncertain=false;ClearFeedback();ResetSafety();Invalidate("Robot source changed");}
            if(state!=null&&Unsigned(value["backend"]?["generation"])!=Unsigned(state["backend"]?["generation"])) {ResetSafety();ClearFeedback();Invalidate("Robot source changed");}
            state=(JObject)value.DeepClone();ObserveSafety();Reason=(string?)value["reason"]??(Ready?"Ready":"Robot not ready");
            if(!Ready){ClearFeedback();Invalidate(Reason);}
            if(MotionUncertain&&!SharedMotionActive&&ReacquisitionGeneration>motionBaseline&&(MotionPhase=="reacquiring"||MotionPhase=="stationary"))MotionUncertain=false;
            if(Phase==Go2CandidatePhase.Executing&&!MotionUncertain&&(MotionPhase=="reacquiring"||MotionPhase=="stationary")){Phase=Go2CandidatePhase.None;candidatePosition=null;Reason="Robot stopped · looking for marker";}
            else if(Phase==Go2CandidatePhase.Executing||MotionPhase=="executing")Reason="Robot moving";
            else if(MotionPhase=="stopping")Reason="Stopping robot…";
            else if(MotionPhase=="reacquiring")Reason="Waiting for a fresh Go2 sighting…";
            ObserveExecutionFeedback();
            if(Phase==Go2CandidatePhase.Frozen&&effective!=null)candidatePosition=effective;
            if((Phase==Go2CandidatePhase.Submitting||Phase==Go2CandidatePhase.Executing)&&effectiveGoal!=null)candidatePosition=effectiveGoal;
            revision++;Changed?.Invoke();
        }
        public async Task CandidateAsync(ulong offer,uint view,string path,string origin,long sample,double[] position,CancellationToken cancellation)
        {
            Tick();if(!CanPlan||Phase!=Go2CandidatePhase.None||offer==0||offer!=OfferId)throw new InvalidOperationException(Reason);
            ValidatePosition(position);if(path!=CostmapPath||string.IsNullOrEmpty(origin)||!origin.StartsWith("/",StringComparison.Ordinal))throw new ArgumentException("Destination source differs from configured costmap");
            resumeFeedback=null;candidateFeedback=null;lastCandidateResult=null;localIntentGeneration=checked(localIntentGeneration+1);ClearFeedback();var id=checked(++serial);lastCandidateRequestId=pendingCandidate=id;pendingDeadline=now()+3;Phase=Go2CandidatePhase.Checking;Reason="Checking destination…";candidatePosition=(double[])position.Clone();Changed?.Invoke();
            var generation=SourceGeneration;
            try{await SendControlAsync(new{type="go2_request",action="candidate",request_id=id,offer_id=offer,source_generation=generation,view_id=view,entity_path=path,space_origin=origin,sample_time=sample,position,yaw=0d},cancellation);}
            catch{if(pendingCandidate==id){RejectCandidate("Destination request failed");}throw;}
        }
        public async Task ConfirmAsync(CancellationToken cancellation)
        {
            Tick();if(!CanPlan||Phase!=Go2CandidatePhase.Frozen||CandidateId==null)throw new InvalidOperationException("Select a fresh destination");
            // Consume before awaiting transport: repeated pointers cannot submit twice.
            BeginExecutionFeedback(false);MarkMotionUncertain();var candidate=CandidateId;CandidateId=null;Phase=Go2CandidatePhase.Submitting;var id=checked(++serial);pendingConfirm=id;pendingDeadline=now()+3;Changed?.Invoke();
            try{await SendControlAsync(new{type="go2_request",action="confirm",request_id=id,source_generation=SourceGeneration,candidate_id=candidate},cancellation);}
            catch{if(pendingConfirm==id)Invalidate("Goal submission uncertain · Stop before retry");throw;}
        }
        /// <summary>Explicit operator action only. A result ACK never substitutes for a fresh canonical safety snapshot.</summary>
        public async Task ResumeAsync(CancellationToken cancellation)
        {
            Tick();if(!CanResume)throw new InvalidOperationException("Resume operation is not available");
            var id=checked(++serial);pendingResume=id;resumeSourceGeneration=SourceGeneration;resumeSafetySequence=safetySequence;resumeEpoch=safetyEpoch;resumeStopId=safetyStopId;resumeDeadline=now()+ResumeTimeoutSeconds;
            resumeFeedback=null;lastResumeResult=null;candidateFeedback=null;Changed?.Invoke();
            try{await SendControlAsync(new{type="go2_request",action="resume",request_id=id,source_generation=resumeSourceGeneration,epoch=resumeEpoch,stop_id=resumeStopId},cancellation);}
            catch{if(pendingResume==id)FinishResume("Resume failed. Try again when safe.");throw;}
        }
        static void ValidateSafety(JToken? backend)
        {
            var safety=backend?["safety"];if(safety==null||safety.Type==JTokenType.Null)return;
            if(safety.Type!=JTokenType.Object||safety["stopped"]?.Type!=JTokenType.Boolean||safety["can_resume"]?.Type!=JTokenType.Boolean||backend?["safety_sequence"]?.Type!=JTokenType.Integer||Unsigned(backend["safety_sequence"])==0)
                throw new InvalidDataException("Malformed robot safety state");
            bool stopped=(bool)safety["stopped"]!,canResume=(bool)safety["can_resume"]!;var identity=safety["stop_id"];
            if(canResume&&!stopped||identity!=null&&identity.Type!=JTokenType.Null&&identity.Type!=JTokenType.String||stopped&&(identity?.Type!=JTokenType.String||string.IsNullOrWhiteSpace((string?)identity))||((string?)identity)?.Length>256)
                throw new InvalidDataException("Malformed robot Stop identity");
        }
        void ResetSafety()
        {
            safetyKnown=safetyStopped=safetyCanResume=false;safetyStopId=safetyEpoch=null;safetySequence=safetyBackendGeneration=0;safetyReceivedAt=double.NegativeInfinity;ClearResume();resumeFeedback=null;lastResumeResult=null;
        }
        void ClearResume(){pendingResume=0;resumeEpoch=resumeStopId=null;}
        void FinishResume(string message){ClearResume();resumeFeedback=message;resumeFeedbackUntil=now()+3;revision++;Changed?.Invoke();}
        void ObserveSafety()
        {
            var backend=state?["backend"];var safety=backend?["safety"];
            // An advertised safety policy cannot disappear within one backend generation and silently enable planning.
            if(safety==null||safety.Type==JTokenType.Null){if(safetyKnown)safetyReceivedAt=double.NegativeInfinity;return;}
            var sequence=Unsigned(backend?["safety_sequence"]);if(safetyKnown&&sequence<=safetySequence)return;
            bool stopped=(bool)safety["stopped"]!;var identity=(string?)safety["stop_id"];var epoch=(string?)backend?["interaction"]?["epoch"];
            bool newStop=stopped&&(!safetyKnown||!safetyStopped||identity!=safetyStopId||epoch!=safetyEpoch);
            safetyKnown=true;safetyStopped=stopped;safetyCanResume=(bool)safety["can_resume"]!;safetyStopId=identity;safetyEpoch=epoch;safetySequence=sequence;safetyBackendGeneration=Unsigned(backend?["generation"]);safetyReceivedAt=now();
            if(pendingResume!=0)
            {
                if(SourceGeneration!=resumeSourceGeneration||epoch!=resumeEpoch||stopped&&identity!=resumeStopId)FinishResume("Stop changed. Review robot status before resuming.");
                else if(!stopped&&sequence>resumeSafetySequence)FinishResume("Operation resumed. Select a destination.");
            }
            if(newStop){resumeFeedback=null;candidateFeedback=null;if(executionFeedback?.Stopping!=true)ClearFeedback();Invalidate("Stopped · Resume operation");}
        }
        public Task CancelAsync(CancellationToken cancellation){candidateFeedback=null;Invalidate("Destination cancelled");return CommandAsync("cancel",cancellation);}
        public Task StopAsync(CancellationToken cancellation){BeginExecutionFeedback(true);MarkMotionUncertain();Invalidate("Stopping robot…");return CommandAsync("stop",cancellation);}
        /// <summary>Automatic lifecycle retirement is decided by the native actor's ordered ownership state, never a cached client phase.</summary>
        public Task RetireOwnedAsync(CancellationToken cancellation)
        {
            if(disposed||!Enabled)return Task.CompletedTask;
            if(!ownedRetirement.IsCompleted&&ownedRetirementGeneration==SourceGeneration&&ownedRetirementIntent==localIntentGeneration)return ownedRetirement;
            RetireOwnedPresentation();ownedRetirementGeneration=SourceGeneration;ownedRetirementIntent=localIntentGeneration;
            return ownedRetirement=CommandAsync("retire",cancellation);
        }
        void RetireOwnedPresentation()
        {
            bool ownIntent=Phase==Go2CandidatePhase.Submitting||Phase==Go2CandidatePhase.Executing||MotionUncertain&&executionFeedback!=null&&!executionFeedback.Stopping;
            var retiringReason=Phase==Go2CandidatePhase.Checking||Phase==Go2CandidatePhase.Frozen?"Destination cancelled":reason;
            if(ownIntent){MarkMotionUncertain();retiringReason="Stopping robot…";}
            // Conditional retirement may have cancelled only a draft or protected a foreign goal.
            // Its delivery must not be presented as this controller's Stop/completion outcome.
            ClearFeedback();Invalidate(retiringReason);
        }
        public Task HeartbeatAsync(CancellationToken cancellation)=>CommandAsync("heartbeat",cancellation);
        /// <summary>Retire local intent once on tracking loss. A passive observer never issues global Stop.</summary>
        public Task SetLocalTrackingValidAsync(bool valid,CancellationToken cancellation)
        {
            if(disposed)return Task.CompletedTask;
            if(LocalTrackingValid==valid)return valid?Task.CompletedTask:trackingRetirement;
            LocalTrackingValid=valid;
            if(valid){revision++;Changed?.Invoke();return Task.CompletedTask;}
            bool draft=Phase==Go2CandidatePhase.Checking||Phase==Go2CandidatePhase.Frozen;
            bool ownMotion=Phase==Go2CandidatePhase.Submitting||Phase==Go2CandidatePhase.Executing||MotionUncertain&&executionFeedback!=null&&!executionFeedback.Stopping;
            if(draft||ownMotion)return trackingRetirement=RetireOwnedAsync(cancellation);
            Invalidate("Headset tracking unavailable. Hold still to continue.");
            return trackingRetirement.IsCompleted?Task.CompletedTask:trackingRetirement;
        }
        public Task WorkspaceAsync(bool visible,CancellationToken cancellation)
        {
            if(!visible){BeginExecutionFeedback(true);MarkMotionUncertain();Invalidate("Workspace hidden · stopping robot…");}
            if(!Enabled)return Task.CompletedTask;
            workspaceSyncGeneration=SourceGeneration;workspaceSyncedVisible=visible;
            return workspaceSync=SendControlAsync(new{type="go2_request",action="workspace",request_id=checked(++serial),visible},cancellation);
        }
        /// <summary>Reconcile initial/programmatic visibility without globally stopping another controller's goal.</summary>
        public Task SyncWorkspaceAsync(bool visible,CancellationToken cancellation)
        {
            if(!Enabled)return Task.CompletedTask;
            if(workspaceSyncGeneration==SourceGeneration&&workspaceSyncedVisible==visible)return workspaceSync;
            if(!visible)RetireOwnedPresentation();
            workspaceSyncGeneration=SourceGeneration;workspaceSyncedVisible=visible;
            return workspaceSync=SendControlAsync(new{type="go2_request",action="workspace",request_id=checked(++serial),visible,stop_scope="owned"},cancellation);
        }
        static ulong Unsigned(JToken? value)=>value?.Type==JTokenType.Integer?StrictJson.Unsigned64(value):0;
        void ClearFeedback(){executionFeedback=null;LastOutcome=Go2NavigationOutcome.None;outcomeUntil=0;}
        void BeginExecutionFeedback(bool stopping)
        {
            ClearResume();resumeFeedback=null;candidateFeedback=null;
            var backend=state?["backend"];
            ClearFeedback();executionFeedback=new ExecutionFeedback{ConfirmationBaseline=backend?["last_confirmation"]?.DeepClone(),BackendGeneration=Unsigned(backend?["generation"]),NavSequence=Unsigned(backend?["nav_sequence"]),StopRevision=Unsigned(backend?["interaction"]?["revision"]),Stopping=stopping};
        }
        void ObserveExecutionFeedback()
        {
            var feedback=executionFeedback;var backend=state?["backend"];
            if(feedback==null||backend==null)return;
            if(Unsigned(backend["generation"])!=feedback.BackendGeneration){ClearFeedback();return;}
            // Host execution retirement and fresh measured stopping remain the control authority.
            if(MotionUncertain||SharedMotionActive||MotionPhase!="reacquiring"&&MotionPhase!="stationary")return;
            var nav=backend["nav"];var interaction=backend["interaction"];var sequence=Unsigned(backend["nav_sequence"]);var currentRevision=Unsigned(interaction?["revision"]);
            if(feedback.Stopping)
            {
                if(sequence>feedback.NavSequence&&currentRevision>feedback.StopRevision&&((string?)nav?["state"]=="idle"||(string?)nav?["state"]=="resolved"))FinishFeedback(Go2NavigationOutcome.Stopped);
                return;
            }
            if(!CurrentAdmission(feedback,backend,out var admission))return;
            if((bool?)backend["confirmed_target_superseded"]==true){FinishFeedback(Go2NavigationOutcome.Superseded);return;}
            if(currentRevision<=admission||sequence<=feedback.NavSequence||(string?)nav?["state"]!="resolved")return;
            if((string?)nav?["outcome"]=="succeeded")FinishFeedback(Go2NavigationOutcome.Succeeded);
            else if((string?)nav?["outcome"]=="failed")FinishFeedback(Go2NavigationOutcome.Failed);
        }
        static bool CurrentAdmission(ExecutionFeedback feedback,JToken backend,out ulong admission)
        {
            admission=Unsigned(backend["confirmed_goal_revision"]);var confirmation=backend["last_confirmation"];var epoch=(string?)confirmation?["epoch"];
            return Unsigned(backend["generation"])==feedback.BackendGeneration&&confirmation!=null&&!JToken.DeepEquals(confirmation,feedback.ConfirmationBaseline)&&(string?)confirmation["status"]=="accepted"&&!string.IsNullOrEmpty(epoch)&&epoch==(string?)backend["interaction"]?["epoch"]&&backend["confirmed_goal"]?.Type==JTokenType.Object&&admission>=Unsigned(confirmation["revision"]);
        }
        void FinishFeedback(Go2NavigationOutcome outcome){LastOutcome=outcome;outcomeUntil=now()+3;executionFeedback=null;}
        void MarkMotionUncertain(){MotionUncertain=true;motionBaseline=ReacquisitionGeneration;}
        Task CommandAsync(string action,CancellationToken cancellation)=>!Enabled?Task.CompletedTask:SendControlAsync(new{type="go2_request",action,request_id=checked(++serial)},cancellation);
        Task SendControlAsync(object value,CancellationToken cancellation)
        {
            var snapshot=JObject.FromObject(value);var action=(string?)snapshot["action"];
            if(action!="heartbeat")lastControlRequest=snapshot;
            if(action=="candidate")lastCandidateRequest=(JObject)snapshot.DeepClone();
            return send(value,cancellation);
        }
        void RejectCandidate(string message){candidateFeedback=message;candidateFeedbackUntil=now()+3;Invalidate(message);}
        public void ReceiveResult(JObject value)
        {
            if(!negotiated||value["request_id"]?.Type!=JTokenType.Integer||value["ok"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Malformed Go2 result");
            var id=StrictJson.Unsigned64(value["request_id"]);bool ok=(bool)value["ok"]!;
            if(id==pendingResume){lastResumeResult=(JObject)value.DeepClone();if(!ok)FinishResume("Resume failed. Try again when safe.");return;}
            if(id==lastCandidateRequestId)lastCandidateResult=(JObject)value.DeepClone();
            if(id==pendingCandidate&&Phase==Go2CandidatePhase.Checking)
            {
                if(!ok){RejectCandidate((string?)value["reason"]??"Destination rejected");return;}
                var candidate=(string?)value["candidate_id"];if(string.IsNullOrEmpty(candidate)||candidate!.Length>256)throw new InvalidDataException("Missing candidate identity");
                var position=value["candidate_position"]is JArray target?ReadPosition(target):candidatePosition;
                if(value["expires_in_ms"]!=null&&value["expires_in_ms"]!.Type!=JTokenType.Integer)throw new InvalidDataException("Candidate expiry must be integer milliseconds");
                var expires=Math.Min(10000,Math.Max(0,(long?)value["expires_in_ms"]??10000));
                pendingCandidate=0;candidatePosition=position;CandidateId=candidate;candidateDeadline=now()+expires/1000d;Phase=Go2CandidatePhase.Frozen;Reason="Confirm destination";Changed?.Invoke();
            }
            else if(id==pendingConfirm&&Phase==Go2CandidatePhase.Submitting)
            {pendingConfirm=0;if(!ok){ClearFeedback();Invalidate((string?)value["reason"]??"Goal rejected");return;}Phase=Go2CandidatePhase.Executing;Reason="Navigation submitted";Changed?.Invoke();}
        }
        public bool Tick(){if(ResumePending&&now()>=resumeDeadline)FinishResume("Resume timed out. Check robot status and try again.");if((Phase==Go2CandidatePhase.Checking||Phase==Go2CandidatePhase.Submitting)&&now()>=pendingDeadline){RejectCandidate("Request timed out · Stop before retry");return true;}if(Phase==Go2CandidatePhase.Frozen&&now()>=candidateDeadline){RejectCandidate("Destination expired · select again");return true;}return false;}
        public void Invalidate(string reason){LastInvalidationReason=reason;InvalidationGeneration++;ClearResume();pendingCandidate=pendingConfirm=0;CandidateId=null;candidatePosition=null;Phase=Go2CandidatePhase.None;Reason=reason;revision++;Changed?.Invoke();}
        static double[] ReadPosition(JArray value){if(value.Count!=3||value.Any(v=>v.Type!=JTokenType.Float&&v.Type!=JTokenType.Integer))throw new InvalidDataException("Malformed Go2 destination");var position=value.Values<double>().ToArray();ValidatePosition(position);return position;}
        static void ValidatePosition(double[] values){if(values==null||values.Length!=3||values.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||Math.Abs(v)>float.MaxValue))throw new ArgumentException("Destination must contain three finite coordinates");}
        public void Dispose(){if(disposed)return;Invalidate("Connection closed");disposed=true;state=null;}
    }
}
