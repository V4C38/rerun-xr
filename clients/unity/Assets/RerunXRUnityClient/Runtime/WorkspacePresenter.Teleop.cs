using System;
using System.Threading.Tasks;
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
        PickResult goalHit;double goalSelectedAt;ulong goalGeneration;
        TeleopCommands teleopCommands;bool teleopAvailable;string teleopReason;ulong teleopSourceRevision;
        void InitializeTeleop()
        {
            GoalMarker=gameObject.AddComponent<NavigationGoalMarker>();GoalMarker.Initialize(this);
            Teleop=gameObject.AddComponent<TeleopPad>();Teleop.Initialize(theme,motion,view,view.transform.parent);
            Teleop.TwistRequested+=(linear,angular)=>{if(ReleaseChangedTeleopSource())return;try{teleopCommands?.Twist(linear,angular);}catch(Exception error){Teleop.SetResult(false,error.Message);}};
            Teleop.StopRequested+=()=>teleopCommands?.Stop();
            WorkspacePanels.VisibilityChanged+=()=>{goalGeneration++;GoalDeliveryAcknowledged=false;goalHit=null;GoalMarker?.Clear();Teleop?.SetGoal(false,"Select a goal, then send explicitly");StopTeleop();};
            PickResolved+=hit=>{goalGeneration++;goalHit=hit;goalSelectedAt=UnityEngine.Time.realtimeSinceStartupAsDouble;Teleop.SetGoal(Session?.Writeback.Supports("click")==true,Session?.Writeback.Supports("click")==true?"Send selected goal to DimOS":"Goal navigation needs host calibration");};
            Teleop.GoalRequested+=()=>{var hit=goalHit;if(hit!=null&&UnityEngine.Time.realtimeSinceStartupAsDouble-goalSelectedAt<=3)WritebackPick(hit);else Teleop.SetGoal(false,"Goal expired · select again");};
        }
        void ConfigureTeleop(RerunXRSession session)
        {
            goalGeneration++;Teleop?.Release();Teleop?.SetAvailable(false,"Connecting",false);GoalDeliveryAcknowledged=false;goalHit=null;GoalMarker?.Clear();
            session.LocalNavigationRequested+=()=>{if(Session==session){goalGeneration++;CancelPickInput();Teleop?.Release();GoalDeliveryAcknowledged=false;goalHit=null;GoalMarker?.Clear();Teleop?.SetGoal(false,"Select a goal, then send explicitly");}};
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
            if(goalHit!=null&&UnityEngine.Time.realtimeSinceStartupAsDouble-goalSelectedAt>3){goalHit=null;Teleop.SetGoal(false,"Goal expired · select again");}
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
            try {await session.Writeback.ClickAsync(hit.RequestId,hit.OfferId,lifetime.Token);CompleteGoalDelivery(session,sourceRevision,requestedGoalGeneration,hit);}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session&&sourceRevision==session.Writeback.SourceRevision&&requestedGoalGeneration==goalGeneration)Status=error.Message;}
        }
        bool CompleteGoalDelivery(RerunXRSession session,ulong sourceRevision,ulong requestedGoalGeneration,PickResult hit)
        {
            if(Session!=session||sourceRevision!=session.Writeback.SourceRevision||requestedGoalGeneration!=goalGeneration)return false;
            GoalDeliveryAcknowledged=true;GoalMarker?.Present(hit);goalHit=null;Status="Goal delivery acknowledged; arrival unverified";Teleop?.SetGoal(false,Status);return true;
        }
        void StopTeleop()
        {
            Teleop?.Release();teleopCommands?.Stop();
            if(lifetime!=null&&teleopCommands!=null)_=teleopCommands.PumpAsync(lifetime.Token);
        }
    }
}
