using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        TransportRecovery recoveryOwner;
        Task recoveryTask,recoveryFinishTask;
        Exception recoveryPresentationFailure;
        RecoveryAttempt currentRecoveryAttempt;
        ReplayResumePoint resumePoint;
        RecoveryPanelState resumePanels;
        SourceResume activeSourceResume;
        bool recoveryPanelsApplied,blockedTransport,stoppingRecovery,recoveryDestroyed;
        bool resumeWorkspaceRequested=true,recoveryRecordingResetDone;
        int recoveryPanelSkips;
        public JObject RecoveryDiagnostics=>new JObject{["header_accepted"]=activeSourceResume?.HeaderAccepted,["scene_accepted"]=activeSourceResume?.SceneAccepted,["source_completed"]=activeSourceResume?.Completed,["recording_reset_done"]=recoveryRecordingResetDone,["panels_applied"]=recoveryPanelsApplied,["saved_visibility_count"]=resumePanels?.VisibilityCount,["saved_hidden_sources"]=resumePanels?.HiddenSourceCount,["panel_skips"]=recoveryPanelSkips,["saved_visibility"]=resumePanels==null?null:JObject.FromObject(resumePanels.Visibility),["finish_task"]=recoveryFinishTask?.Status.ToString(),["query_wait"]=recoveryQueryStatus,["query_task"]=recoveryConditionSignal?.Task.Status.ToString(),["requested_mode"]=resumePoint?.Mode,["requested_speed"]=resumePoint?.Speed,["actual_mode"]=Session?.Timeline.Current.mode,["actual_speed"]=Session?.Timeline.Current.speed,["desired_rates"]=Session?.NetworkStatus?["budget"]?["desired_rates"],["class_caps"]=Session==null?null:JObject.FromObject(Session.Scene.ClassRates)};
        Task gracefulStopTask,gracefulFinishTask;RerunXRSession gracefulStopSession;
        public RecoveryPhase RecoveryState=>recoveryOwner?.Phase??RecoveryPhase.Idle;
        public bool SubscriptionStateSettled
        {
            get
            {
                if(Session==null||subscriptionPending||subscriptionSending)return false;
                // requested is workspace visibility intent, not an outstanding-send flag.
                var desired=subscriptionRequested?(WorkspacePanels?.VisibleViews??new uint[]{0}):Array.Empty<uint>();
                return new HashSet<uint>(Session.SubscribedViews).SetEquals(desired);
            }
        }
        public int RecoveryAttempts=>recoveryOwner?.Attempts??0;
        public string RecoveryStatus=>recoveryOwner?.Status??"Disconnected";
        public bool RecoveryPending=>RecoveryState==RecoveryPhase.Connecting||RecoveryState==RecoveryPhase.AwaitingHello||RecoveryState==RecoveryPhase.Restoring||RecoveryState==RecoveryPhase.Backoff;
        public void RetryConnection()
        {
            if(recoveryOwner?.Retry()==true)return;
            if(RecoveryState==RecoveryPhase.Stopped&&isActiveAndEnabled)StartTransportRecovery(true);
        }
        public void CancelTransportRecovery()
        {
            var owner=recoveryOwner;var session=Session;owner?.BeginShutdown();connectionCompletion?.TrySetCanceled();
            // One source owns both its drain and terminal cleanup. Each transport
            // owner still receives cancellation, including superseded connection attempts.
            if(gracefulStopSession!=session||gracefulStopTask==null){
                RevokeTransportInput();
                gracefulStopSession=session;gracefulStopTask=StopBeforeTransportClose(session);
                gracefulFinishTask=FinishTransportShutdown(session,gracefulStopTask);
            }
            _=CancelOwnerAfterShutdown(owner,gracefulFinishTask);
        }
        static async Task CancelOwnerAfterShutdown(TransportRecovery owner,Task finish)
        {
            if(finish!=null)await finish;
            owner?.Cancel();
        }

        async Task StopBeforeTransportClose(RerunXRSession session)
        {
            if(session==null)return;
            if(session.IsLocal){await StopLocalBeforeCloseAsync(session);return;}
            using var deadline=new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try{await session.StopControlsAsync(deadline.Token);}catch(Exception){} // Offline peers cannot acknowledge Stop; the host's lease watchdog still applies.
        }
        async Task FinishTransportShutdown(RerunXRSession session,Task stop)
        {
            try{await stop;}
            catch(Exception error){
                // This method is intentionally fire-and-forget; observe retirement failures
                // here while retaining the faulted task for callers that await shutdown.
                if(!recoveryDestroyed&&gracefulStopSession==session){
                    blockedTransport=true;ConnectionFailure=error;Status=error.Message;
                    EnsureConnectionWizard();ConnectionWizard.ReportFailure(error.Message);
                }
                return;
            }
            if(recoveryDestroyed||Session!=session)return;
            RevokeTransportControls();lifetime?.Cancel();session?.Dispose();
        }
        void StartTransportRecovery(bool retainSource,TaskCompletionSource<bool> connecting=null)
        {
            localOpenCancellation?.Cancel();
            if(!isActiveAndEnabled){connecting?.TrySetCanceled();return;}
            if(blockedTransport){(connecting??connectionCompletion)?.TrySetException(new IOException("An old transport did not shut down; restart the app before connecting again"));return;}
            if(!retainSource){resumePoint=null;resumePanels=null;ClearRecoveryIntents();}
            var previous=recoveryTask;
            CancelTransportRecovery();
            // Teardown cancels the previous wizard request. Install the new one
            // afterwards so this connection's hello can complete its dialog.
            connectionCompletion=connecting;
            var stop=gracefulStopTask;
            var owner=new TransportRecovery(connecting==null?null:new RecoveryOptions{MaximumAttempts=1,HelloTimeout=TimeSpan.FromSeconds(10)});recoveryOwner=owner;
            owner.Changed+=()=>{
                if(recoveryOwner!=owner)return;
                Status=owner.Status;
                if(owner.Phase==RecoveryPhase.ShutdownBlocked)blockedTransport=true;
                if(owner.Phase==RecoveryPhase.Backoff||owner.Phase==RecoveryPhase.RetryRequired||owner.Phase==RecoveryPhase.ConnectionFailed||owner.Phase==RecoveryPhase.SourceUnavailable||owner.Phase==RecoveryPhase.ShutdownBlocked){
                    ConnectionFailure=owner.LastFailure;
                    if(owner.Phase!=RecoveryPhase.Backoff)connectionCompletion?.TrySetException(owner.LastFailure??new IOException(owner.Status));
                    EnsureConnectionWizard();ConnectionWizard.ShowRecovery(owner.Phase,owner.Status);ConnectionWizard.Place(view.transform);
                }
                else if(ConnectionWizard!=null&&ConnectionWizard.Page=="recovery")ConnectionWizard.ShowRecovery(owner.Phase,owner.Status);
            };
            recoveryTask=RunRecoveryOwner(owner,previous,stop,retainSource);
        }
        async Task RunRecoveryOwner(TransportRecovery owner,Task previous,Task stop,bool retainSource)
        {
            try{
                // A newly entered host/code never overlaps a previous generation's teardown.
                if(stop!=null)await stop;
                if(previous!=null)await previous;
                if(recoveryOwner!=owner||!isActiveAndEnabled)return;
                if(!retainSource){resumePoint=null;resumePanels=null;ClearRecoveryIntents();}
                stoppingRecovery=false;
                await owner.RunAsync(RunConnectionAttempt);
            }catch(Exception error){if(recoveryOwner==owner){ConnectionFailure=error;Status=error.Message;connectionCompletion?.TrySetException(error);}}
        }
        void CaptureTransportResume(RerunXRSession session)
        {
            if(recoveryOwner==null)return;
            if(activeSourceResume!=null&&!activeSourceResume.Completed)return;
            var point=ReplayResumePoint.Capture(session);if(point==null)return;
            resumePoint=point;resumePanels=WorkspacePanels?.CaptureRecoveryState();resumeWorkspaceRequested=motion.requested;
        }
        void RevokeTransportInput()
        {
            stoppingRecovery=true;Ready=false;if(motion!=null)motion.ContentReady=false;
            StopTeleop();AudioRenderer?.MuteImmediately();
            goalGeneration++;goalHit=null;GoalDeliveryAcknowledged=false;GoalMarker?.Clear();Teleop?.SetGoal(false,"Select a new goal after reconnecting");Teleop?.SetAvailable(false,"Connection unavailable",false);
            UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>()?.RequireInputRelease();
            CancelPickInput();ResetTimelineSeek();pendingRecording=null;recordingCommand++;
        }
        void RevokeTransportControls()
        {
            RevokeTransportInput();
            Session?.InvalidateSourceControls();Session?.Writeback.Reset("Connection lost; commands require new input");Session?.Links.Revoke("Connection lost; join again explicitly");
            subscriptionPending=subscriptionSending=false;subscriptionSignature=null;
        }
        void RestoreRecoveryPanels(RerunXRSession session)
        {
            if(!recoveryRecordingResetDone||recoveryPanelsApplied||activeSourceResume==null||!activeSourceResume.HeaderAccepted||session.Blueprint==null||resumePanels==null)return;
            WorkspacePanels.Apply(session.Blueprint,session.Recording,session.Scene.Representations);
            int skipped=WorkspacePanels.RestoreRecoveryState(resumePanels);recoveryPanelSkips=skipped;recoveryPanelsApplied=true;
            if(skipped>0)Status=skipped+" source/view choices changed and were reset explicitly";
            SetSubscription(motion.requested);subscriptionSignature=null;
        }
        void UpdateTransportRecovery()
        {
            PollRecoveryCondition();UpdateDeferredRecoveryIntents();
            var attempt=currentRecoveryAttempt;var source=activeSourceResume;var session=Session;
            if(session==null||attempt==null||!attempt.IsCurrent)return;
            if(source==null){if(Ready&&!Loading&&SubscriptionStateSettled)attempt.PresentationRestored();return;}
            RestoreRecoveryPanels(session);
            if(!Ready||Loading||!SubscriptionStateSettled||!source.SceneAccepted)return;
            if(recoveryFinishTask==null)recoveryFinishTask=FinishTransportPresentation(source,session,attempt);
            if(recoveryFinishTask.IsFaulted){var error=recoveryFinishTask.Exception?.GetBaseException();recoveryPresentationFailure=new SourceResumeException(error?.Message??"Source restore failed");ConnectionFailure=recoveryPresentationFailure;Status=recoveryPresentationFailure.Message;lifetime.Cancel();return;}
            if(source.Completed&&recoveryFinishTask.IsCompleted){attempt.PresentationRestored();ConnectionWizard?.RecoveryPresented();}
        }
        async Task FinishTransportPresentation(SourceResume source,RerunXRSession session,RecoveryAttempt attempt)
        {
            await RestoreRecoveryIntents(session,attempt.Cancellation);
            if(!attempt.IsCurrent||Session!=session)return;
            await WaitRecoveryCondition(()=>Session==session&&Ready&&!Loading&&SubscriptionStateSettled,attempt.Cancellation);
            await source.FinishAsync(session,attempt.Cancellation);
        }
        void ConfigureRecoveryWizard()
        {
            ConnectionWizard.ConfigureRecovery(()=>RecoveryState,RetryConnection,CancelTransportRecovery,()=>{
                CancelTransportRecovery();resumePoint=null;resumePanels=null;ClearRecoveryIntents();StartTransportRecovery(false);
            });
        }
    }
}
