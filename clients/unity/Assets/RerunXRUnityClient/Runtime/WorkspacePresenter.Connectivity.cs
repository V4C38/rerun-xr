using System;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
using RerunXR.Presentation.Connectivity;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        ConnectionTarget pairedConnection;TaskCompletionSource<bool> connectionCompletion;
        public ConnectWizard ConnectionWizard{get;private set;}
        public OnboardingController Onboarding {get;private set;}
        public AppNavigationPanel NavigationMenu {get;private set;}
        void InitializeConnectivity()
        {
            Application.deepLinkActivated+=HandleConnectionLink;
            EnsureNavigationMenu();
            var code=Environment.GetEnvironmentVariable("RERUN_XR_CONNECT_CODE");if(string.IsNullOrEmpty(code)&&Application.absoluteURL.StartsWith("rerun-xr://",StringComparison.Ordinal))code=Application.absoluteURL;
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))using(var activity=player.GetStatic<AndroidJavaObject>("currentActivity"))using(var intent=activity.Call<AndroidJavaObject>("getIntent")){var data=intent.Call<string>("getDataString");if(!string.IsNullOrEmpty(data)&&data.StartsWith("rerun-xr://",StringComparison.Ordinal))code=data;}
#endif
            if(OnboardingController.EnabledForLaunch){
                EnsureConnectionWizard();var pendingCode=code;Action after=null;
                if(!string.IsNullOrWhiteSpace(pendingCode))after=()=>HandleConnectionLink(pendingCode);
                else if(ConnectOnLaunch)after=()=>Connect();
                Onboarding=gameObject.AddComponent<OnboardingController>();Onboarding.Initialize(this,after);return;
            }
            if(!string.IsNullOrWhiteSpace(code))
            {
                EnsureConnectionWizard();
                try{var credentials=ConnectionTarget.Parse(code);ConnectionWizard.ConnectCode(credentials);}catch(ArgumentException){Status=UiLocalization.Text("The connect code is incomplete. Scan the computer QR code or enter its PIN.");ConnectionWizard.Reopen();}
            }
            else if(!ConnectOnLaunch)EnsureConnectionWizard();
        }
        void HandleConnectionLink(string value)
        {
            if(value==null||!value.StartsWith("rerun-xr://",StringComparison.Ordinal))return;
            if(Onboarding?.Running==true){Onboarding.QueueConnection(()=>HandleConnectionLink(value));return;}ShowConnectionWizard();
            try{ConnectionWizard.ConnectCode(ConnectionTarget.Parse(value));}catch(ArgumentException){ConnectionWizard.ReportFailure(UiLocalization.Text("The connect code is incomplete. Scan the computer QR code or enter its PIN."));}
        }
        void DisposeConnectivity(){Application.deepLinkActivated-=HandleConnectionLink;if(NavigationMenu!=null)Destroy(NavigationMenu.gameObject);}
        void EnsureNavigationMenu()
        {
            if(NavigationMenu!=null)return;
            var root=new GameObject("Application menu",typeof(RectTransform));NavigationMenu=root.AddComponent<AppNavigationPanel>();
            NavigationMenu.Initialize(theme,view,()=>ConnectionWizard?.PresentationOpen==true,ShowMainMenu,()=>ConnectionWizard?.CloseMenu(),()=>DominantRight);
        }
        public void ShowMainMenu(){ShowConnectionWizard();Onboarding?.MenuOpened();}
        internal void ShowMainMenuFromRecording()
        {
            OpenConnectionWizard(true);
            Onboarding?.MenuOpened();
        }
        void EnsureConnectionWizard()
        {
            if(ConnectionWizard!=null)return;var obj=new GameObject("Connect wizard",typeof(RectTransform));ConnectionWizard=obj.AddComponent<ConnectWizard>();ConnectionWizard.Initialize(theme,(credentials,cancel)=>{Onboarding?.SourceRequested();return ConnectToHostAsync(credentials,cancel);});ConnectionWizard.ConfigurePresentation(()=>Ready);ConfigureSettingsWizard();ConfigureRecordingBrowser();ConfigureRecoveryWizard();ConnectionWizard.Place(view.transform);
        }
        public void ShowConnectionWizard()=>OpenConnectionWizard(false);
        void OpenConnectionWizard(bool fromRecordingToolbar)
        {
            var input=GetComponent<TimelinePointerInput>();
            if(fromRecordingToolbar)input?.RequireInputRelease();else input?.CancelCapturedInput();
            EnsureConnectionWizard();ConnectionWizard.Reopen();
            ConnectionWizard.Place(view.transform,fromRecordingToolbar);
        }
        (RerunXRSession Session,long Generation,string Store,string Timeline) menuPlaybackSource;
        Task menuPlaybackCommand=Task.CompletedTask;
        long menuPlaybackEpoch;
        bool menuPaused,menuResume;

        (RerunXRSession Session,long Generation,string Store,string Timeline) CurrentMenuPlaybackSource
            =>(Session,Session?.SourceGeneration??-1,(string)Session?.Recording?["store_id"],Session?.ActiveTimeline?.name);

        public void DiscardMenuPlaybackResume(){menuResume=false;}

        void UpdateMenuPlayback(bool menuOpen)
        {
            var source=CurrentMenuPlaybackSource;
            if(menuPlaybackSource!=source)
            {
                menuPlaybackSource=source;
                menuPlaybackEpoch++;
                menuPlaybackCommand=Task.CompletedTask;
                menuPaused=menuResume=false;
            }
            if(menuOpen&&!menuPaused&&Ready)
            {
                EndSettingsGrabs();motion.SpatialPresentation?.ClearPreview();
                if(MapBase!=null)MapBase.ScaleGatePreview=0;
                menuPaused=true;menuResume=TimelinePlayingIntent;
                if(menuResume)RequestMenuPlayback(false);
            }
            if(!menuOpen&&menuPaused)
            {
                menuPaused=false;
                if(menuResume&&Ready)RequestMenuPlayback(true);
                menuResume=false;
            }
        }
        void RequestMenuPlayback(bool playing)
        {
            if(Session==null||lifetime==null||Session.ActiveTimeline?.IsNavigation!=false)return;
            loopPauseRequested=!playing;AudioRenderer?.MuteImmediately();
            if(seekRequests.PlayingIntent.HasValue){seekRequests.SetPlayingIntent(playing);return;}
            seekResumeCancellation?.Cancel();seekResumeIntent=false;
            CancelPickInput();
            menuPlaybackCommand=ApplyMenuPlaybackAsync(menuPlaybackCommand,menuPlaybackSource,menuPlaybackEpoch,playing,lifetime.Token);
        }
        async Task ApplyMenuPlaybackAsync(Task previous,(RerunXRSession Session,long Generation,string Store,string Timeline) source,long epoch,bool playing,CancellationToken cancellation)
        {
            try
            {
                // The host can still be acknowledging Pause when the user closes the menu.
                // Send explicit playback states in order and retain the originating source.
                await previous;
                if(cancellation.IsCancellationRequested||epoch!=menuPlaybackEpoch||source!=CurrentMenuPlaybackSource)return;
                if(playing&&source.Session.Timeline.Current.t>=source.Session.ActiveTimeline.Bounds.End)return;
                await source.Session.SetPlayingAsync(playing,cancellation);
            }
            catch(OperationCanceledException){}
            catch(Exception error){if(source==CurrentMenuPlaybackSource&&!cancellation.IsCancellationRequested)Status=error.Message;}
        }
        public async Task CloseTutorialRecordingAsync(){
            // Cancellation hides this source synchronously. After retirement a newer
            // source may already own the workspace; never hide that replacement here.
            CancelLocalOpening();var retirement=gracefulStopTask;if(retirement!=null)await retirement;
        }
        public async Task ConnectToHostAsync(ConnectionTarget credentials,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();pairedConnection=credentials??throw new ArgumentNullException(nameof(credentials));endpoint=credentials.Endpoint.ToString();
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            resumePoint=null;resumePanels=null;ClearRecoveryIntents();StartTransportRecovery(false,completion);var owned=recoveryOwner;
            using(cancellation.Register(()=>{completion.TrySetCanceled();owned?.Cancel();}))await completion.Task;
        }
    }
}
