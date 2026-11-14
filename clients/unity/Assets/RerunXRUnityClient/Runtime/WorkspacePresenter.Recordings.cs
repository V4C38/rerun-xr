using System;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        string previousRecordingTimeline;long previousRecordingCursor;double previousRecordingSpeed;
        sealed class RecordingCommand{internal RerunXRSession Owner;internal string Store;internal long Serial;internal CancellationToken Cancellation;}
        RecordingCommand pendingRecording;bool recordingPumpRunning;long recordingCommand;float recordingOpenedAt;bool recordingTimeoutReported;
        public RecordingBrowser RecordingBrowser=>Session?.RecordingBrowser;
        public int RecordingCommandCount=>(recordingPumpRunning?1:0)+(pendingRecording==null?0:1);
        public void ShowRecordings(){EnsureConnectionWizard();UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>()?.CancelCapturedInput();ConnectionWizard.ShowRecordings();ConnectionWizard.Place(view.transform);}
        void ConfigureRecordingBrowser(){ConnectionWizard.ConfigureRecordings(()=>Session?.RecordingBrowser,SelectRecording,CancelRecordingSelection);ConfigureLocalRecordingLibrary();}
        public void CancelRecordingSelection()
        {
            if(Session==null)return;var prior=Session.RecordingBrowser.Cancel();if(prior!=null&&previousRecordingTimeline!=null)Session.RecordingBrowser.AwaitCursor(previousRecordingTimeline,previousRecordingCursor);BeginRecordingTransition();var command=++recordingCommand;
            QueueRecordingChoice(Session,prior,command,lifetime?.Token??CancellationToken.None);
        }
        void BeginRecordingTransition()
        {
            recordingOpenedAt=Time.unscaledTime;recordingTimeoutReported=false;Session?.InvalidateSourceControls();StopTeleop();AudioRenderer?.MuteImmediately();
            UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>()?.CancelCapturedInput();ResetRecordingPresentation();subscriptionPending=false;subscriptionSignature=null;
        }
        void QueueRecordingChoice(RerunXRSession owner,string store,long command,CancellationToken cancellation)
        {
            // One in-flight command and one replaceable pending target, even under repeated pointer clicks.
            pendingRecording=new RecordingCommand{Owner=owner,Store=store,Serial=command,Cancellation=cancellation};
            if(!recordingPumpRunning){recordingPumpRunning=true;_=PumpRecordingChoices();}
        }
        async Task PumpRecordingChoices()
        {
            try
            {
                while(pendingRecording!=null)
                {
                    var target=pendingRecording;pendingRecording=null;
                    try
                    {
                        var owner=target.Owner;var command=target.Serial;var cancellation=target.Cancellation;
                        if(Session!=owner||command!=recordingCommand)continue;
                        if(owner.Links.Current.HasValue)await owner.Links.LeaveAsync(cancellation);
                        if(Session!=owner||command!=recordingCommand)continue;
                        if(target.Store==null)await owner.SetViewsAsync(Array.Empty<uint>(),cancellation);
                        else await owner.SelectRecordingAsync(target.Store,cancellation);
                    }
                    catch(OperationCanceledException){}
                    catch(Exception error){if(Session==target.Owner&&target.Serial==recordingCommand){target.Owner.RecordingBrowser.Fail(error.Message);Status=error.Message;ShowRecordings();}}
                }
            }
            finally{recordingPumpRunning=false;}
        }
        void ObserveRecordingCatalog()
        {
            if(activeSourceResume==null&&!Ready&&Session.RecordingBrowser.Choices.Count>1&&!Session.RecordingBrowser.Pending)ShowRecordings();
        }
        async Task RestoreRecordingCursor(RerunXRSession owner,CancellationToken cancellation)
        {
            if(activeSourceResume!=null)return;
            var browser=owner.RecordingBrowser;
            try{if(browser.Pending&&!browser.AwaitingHeader&&browser.ExpectedTimeline!=null)await owner.SendAsync(new{type="time_request",timeline=browser.ExpectedTimeline,t=browser.ExpectedCursor,mode="paused",speed=previousRecordingSpeed},cancellation);}
            catch(OperationCanceledException){}catch(Exception error){if(Session==owner){browser.Fail(error.Message);ShowRecordings();}}
        }
        bool AdmitRecordingScene()
        {
            if(stoppingRecovery||(activeSourceResume!=null&&!activeSourceResume.SceneAccepted))return false;
            if(!Session.RecordingBrowser.ObserveScene(Session.Scene.Timeline,Session.Scene.Cursor))return false;
            ConnectionWizard?.RecordingPresented();return true;
        }
        void UpdateRecordingBrowser()
        {
            if(Session?.RecordingBrowser.Pending==true&&!recordingTimeoutReported&&Time.unscaledTime-recordingOpenedAt>45){recordingTimeoutReported=true;Session.RecordingBrowser.Fail("Opening is taking longer than45 seconds. Retry the recording or cancel to restore the previous source.");ShowRecordings();}
        }
        void ResetRecordingPresentation(BundledRecordingInfo example=null)
        {
            Manipulator?.InvalidateSourceCapture();
            if(motion!=null)foreach(var window in PanelWindowController.Windows)
                if(window!=null&&!window.Standalone&&window.Target!=null&&window.Target.GetComponent<PanelGrabAnchor>()?.Workspace==motion)window.ResetForSource();
            arkitPosePlot=null;arkitPoseFrame=null;arkitBlueprint=null;
            rendererChanges=null;rendererChangeOwner=null;rendererChangeRevision=-1;
            if(panelMotion!=null)panelMotion.requested=false;if(panelCanvas!=null)PanelWindowController.PresentCanvas(panelCanvas,panelMotion,false);
            ResetExamplePresentation(example);TimelineLoopEnabled=true;WorkspacePanelLayout.Reset(motion);motion.SpatialPresentation?.Reset();motion.PanelDiscRadius=0;motion.HasLayoutCenter=false;motion.LayoutYawInitialized=false;Ready=fitted=hasFittedGeometry=false;sceneHalfHeight=fittedExtent=0;ResetTimelineSeek();
            haveSourceBounds=haveWorkspaceBounds=false;SetSelection(null);PresentationError=null;motion.ContentReady=false;
            foreach(var oldPlot in plotPanels.Values)Destroy(oldPlot.gameObject);plotPanels.Clear();ResetRecordedTextPanels();
            ResetAudio();ResetMaps();ResetPicking();ResetCategories();ResetTables();ResetGraphs();ResetTensors();ResetSplats();ReleasePointPresentation();points.PoseResources?.Clear();points.SetScene(Array.Empty<SceneEntity>());
            RecordedCanvases?.ResetScene();labels.ResetScene();grids.ResetScene();voxels.ResetScene();images.ResetScene();depths.ResetScene();volumes?.ResetScene();points.Residency?.Volumes?.Clear();depthPanels.ResetScene();videos.ResetScene();
            WorkspacePanels?.Apply(null,null,Array.Empty<SceneEntity>());
            appliedSceneRevision=0;meshSceneRevision=-1;meshMembershipDirty=true;
        }
    }
}
