using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public TeleopPad Teleop {get;private set;}
        public NavigationGoalMarker GoalMarker{get;private set;}
        public int TeleopTwistsDelivered{get;private set;}
        public int TeleopStopsDelivered{get;private set;}
        public bool GoalDeliveryAcknowledged{get;private set;}
        readonly GoalFeedback goalFeedback = new GoalFeedback();
        ulong goalObservationGeneration; bool goalObservationPending; double nextGoalObservation;
        public GoalFeedbackPhase GoalPosePhase => goalFeedback.Phase;
        public string GoalPoseStatus => goalFeedback.Status;
        public int GoalPoseObservations => goalFeedback.AcceptedObservations;
        public long? GoalPoseSourceTime => goalFeedback.LastSourceTime;
        void ClearGoalFeedback() { goalObservationGeneration++; GoalDeliveryAcknowledged=false; goalFeedback.Clear(); GoalMarker?.Clear(); }
        void UpdateGoalFeedback()
        {
            var session=Session;if(session==null)return;
            if(goalFeedback.Phase==GoalFeedbackPhase.None)return;
            if(!motion.requested||!session.Writeback.Supports("click")||!goalFeedback.ConfigurationMatches(session.Writeback.GoalFeedbackConfiguration)){ClearGoalFeedback();return;}
            if(goalFeedback.StoreId!=(string)session.Recording?["store_id"] || goalFeedback.Timeline!=session.ActiveTimeline?.name){ClearGoalFeedback();return;}
            var now=UnityEngine.Time.realtimeSinceStartupAsDouble;goalFeedback.Tick(now);
            if(goalFeedback.Phase==GoalFeedbackPhase.Reached){GoalMarker?.Clear();return;}
            if(!GoalDeliveryAcknowledged||session.Writeback.GoalFeedbackConfiguration==null||goalObservationPending||now<nextGoalObservation||lifetime==null)return;
            nextGoalObservation=now+.25;ObserveGoalPose(session,goalObservationGeneration);
        }
        async void ObserveGoalPose(RerunXRSession session,ulong generation)
        {
            goalObservationPending=true;var sourceRevision=session.Writeback.SourceRevision;
            try {
                var observation=await session.Writeback.ObservePoseAsync(lifetime.Token);
                if(Session!=session||generation!=goalObservationGeneration||sourceRevision!=session.Writeback.SourceRevision)return;
                if(observation["cursor"]?.Type!=JTokenType.Integer||observation["planner_position"] is not JArray position||position.Count!=3)throw new InvalidOperationException("Malformed recorded pose observation");
                var values=new double[3];for(var i=0;i<3;i++){if(position[i].Type!=JTokenType.Integer&&position[i].Type!=JTokenType.Float)throw new InvalidOperationException("Malformed recorded pose coordinate");values[i]=position[i].Value<double>();}
                long? sourceTime=null;if(observation["source_time"]?.Type==JTokenType.Integer)sourceTime=observation["source_time"].Value<long>();else if(observation["source_time"]?.Type!=JTokenType.Null)throw new InvalidOperationException("Malformed recorded pose source timestamp");
                goalFeedback.Observe((string)observation["store_id"],(string)observation["timeline"],(string)observation["pose_path"],(string)observation["frame_id"],observation["cursor"].Value<long>(),sourceTime,values,UnityEngine.Time.realtimeSinceStartupAsDouble);
                if(goalFeedback.Phase==GoalFeedbackPhase.Reached)GoalMarker?.Clear();
                Status=goalFeedback.Status;Teleop?.SetGoal(false,Status);
            } catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&generation==goalObservationGeneration){goalFeedback.InvalidateObservation("Recorded pose unavailable · "+error.Message);Status=goalFeedback.Status;Teleop?.SetGoal(false,Status);}}
            finally{goalObservationPending=false;}
        }
        PickResult goalHit;double goalSelectedAt;ulong goalGeneration;
        TeleopCommands teleopCommands;bool teleopAvailable;string teleopReason;ulong teleopSourceRevision;
        void InitializeTeleop()
        {
            GoalMarker=gameObject.AddComponent<NavigationGoalMarker>();GoalMarker.Initialize(this);
            Teleop=gameObject.AddComponent<TeleopPad>();Teleop.Initialize(theme,motion,view,view.transform.parent);
            Teleop.TwistRequested+=(linear,angular)=>{if(ReleaseChangedTeleopSource())return;try{teleopCommands?.Twist(linear,angular);}catch(Exception error){Teleop.SetResult(false,error.Message);}};
            Teleop.StopRequested+=()=>teleopCommands?.Stop();
            WorkspacePanels.VisibilityChanged+=()=>{goalGeneration++;GoalDeliveryAcknowledged=false;goalHit=null;ClearGoalFeedback();Teleop?.SetGoal(false,UiLocalization.Text("Select a goal, then send explicitly"));StopTeleop();};
            PickResolved+=hit=>{ClearGoalFeedback();goalGeneration++;goalHit=hit;goalSelectedAt=UnityEngine.Time.realtimeSinceStartupAsDouble;Teleop.SetGoal(Session?.Writeback.Supports("click")==true,Session?.Writeback.Supports("click")==true?UiLocalization.Text("Send selected goal to DimOS"):UiLocalization.Text("Goal navigation needs host calibration"));};
            Teleop.GoalRequested+=()=>{var hit=goalHit;if(hit!=null&&UnityEngine.Time.realtimeSinceStartupAsDouble-goalSelectedAt<=3)WritebackPick(hit);else Teleop.SetGoal(false,UiLocalization.Text("Goal expired · select again"));};
        }
        void ConfigureTeleop(RerunXRSession session)
        {
            goalGeneration++;Teleop?.Release();Teleop?.SetAvailable(false,"Connecting",false);GoalDeliveryAcknowledged=false;goalHit=null;ClearGoalFeedback();
            session.LocalNavigationRequested+=()=>{if(Session==session){goalGeneration++;CancelPickInput();Teleop?.Release();GoalDeliveryAcknowledged=false;goalHit=null;ClearGoalFeedback();Teleop?.SetGoal(false,UiLocalization.Text("Select a goal, then send explicitly"));}};
            teleopCommands=new TeleopCommands(async(command,cancellation)=>{
                if(command.Stop)await session.Writeback.StopAsync(cancellation);
                else await session.Writeback.TwistAsync(command.Linear,command.Angular,cancellation);
                if(Session==session){if(command.Stop){if(TeleopStopsDelivered<int.MaxValue)TeleopStopsDelivered++;}else if(TeleopTwistsDelivered<int.MaxValue)TeleopTwistsDelivered++;Teleop?.SetResult(true,null);}
            },error=>{if(Session==session)Teleop?.SetResult(false,error.Message);});
            teleopAvailable=false;teleopReason=null;teleopSourceRevision=session.Writeback.SourceRevision;
        }
        bool ReleaseChangedTeleopSource()
        {
            if(Session==null||teleopSourceRevision==Session.Writeback.SourceRevision)return false;
            teleopSourceRevision=Session.Writeback.SourceRevision;
            Teleop?.Release();teleopCommands?.Stop();
            return true;
        }
        void UpdateTeleop()
        {
            if(stoppingRecovery){Teleop?.SetAvailable(false,"Connection unavailable",false);return;}
            if(Teleop==null||teleopCommands==null||Session==null||lifetime==null)return;
            ReleaseChangedTeleopSource();
            UpdateGoalFeedback();
            if(goalHit!=null&&UnityEngine.Time.realtimeSinceStartupAsDouble-goalSelectedAt>3){goalHit=null;Teleop.SetGoal(false,UiLocalization.Text("Goal expired · select again"));}
            var available=Session.Writeback.Supports("twist");var reason=Session.Writeback.Reason;
            teleopCommands.SetConnected(available);
            if(available!=teleopAvailable||reason!=teleopReason){teleopAvailable=available;teleopReason=reason;Teleop.SetAvailable(available,reason,Session.Writeback.Configured);}
            // The pump returns existing bounded work; pointer release can send priority Stop immediately.
            _=teleopCommands.PumpAsync(lifetime.Token);
        }
        async void WritebackPick(PickResult hit)
        {
            var session=Session;if(session==null||lifetime==null||!session.Writeback.Supports("click"))return;
            var sourceRevision=session.Writeback.SourceRevision;var requestedGoalGeneration=goalGeneration;GoalDeliveryAcknowledged=false;
            ClearGoalFeedback();
            goalFeedback.Begin(session.Writeback.GoalFeedbackConfiguration,(string)session.Recording?["store_id"],session.ActiveTimeline?.name,hit.SpaceOrigin,session.Timeline.Current.t,hit.Position,UnityEngine.Time.realtimeSinceStartupAsDouble);
            GoalMarker?.Present(hit);
            try {await session.Writeback.ClickAsync(hit.RequestId,hit.OfferId,lifetime.Token);CompleteGoalDelivery(session,sourceRevision,requestedGoalGeneration,hit);}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&sourceRevision==session.Writeback.SourceRevision&&requestedGoalGeneration==goalGeneration){goalFeedback.Delivery(false);Status=error.Message;Teleop?.SetGoal(false,Status);}}
        }
        bool CompleteGoalDelivery(RerunXRSession session,ulong sourceRevision,ulong requestedGoalGeneration,PickResult hit)
        {
            if(Session!=session||sourceRevision!=session.Writeback.SourceRevision||requestedGoalGeneration!=goalGeneration)return false;
            GoalDeliveryAcknowledged=true;goalFeedback.Delivery(true);goalHit=null;Status=goalFeedback.Status;Teleop?.SetGoal(false,Status);return true;
        }
        void StopTeleop()
        {
            Teleop?.Release();teleopCommands?.Stop();
            if(lifetime!=null&&teleopCommands!=null)_=teleopCommands.PumpAsync(lifetime.Token);
        }
    }
}
