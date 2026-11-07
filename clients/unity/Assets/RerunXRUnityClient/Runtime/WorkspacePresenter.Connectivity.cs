using System;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Connectivity;
using RerunXR.Presentation.Connectivity;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        ConnectionCredentials pairedConnection;TaskCompletionSource<bool> connectionCompletion;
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
                else if(!string.IsNullOrWhiteSpace(token))after=()=>Connect();
                Onboarding=gameObject.AddComponent<OnboardingController>();Onboarding.Initialize(this,after);return;
            }
            if(!string.IsNullOrWhiteSpace(code))
            {
                EnsureConnectionWizard();
                try{var credentials=ConnectionCredentials.Parse(code);ConnectionWizard.ConnectCode(credentials);}catch(ArgumentException){Status="The connect code is incomplete. Scan the current host QR code or enter its IP/PIN.";ConnectionWizard.Reopen();}
            }
            else if(string.IsNullOrWhiteSpace(token))EnsureConnectionWizard();
        }
        void HandleConnectionLink(string value)
        {
            if(value==null||!value.StartsWith("rerun-xr://",StringComparison.Ordinal))return;
            if(Onboarding?.Running==true){Onboarding.QueueConnection(()=>HandleConnectionLink(value));return;}ShowConnectionWizard();
            try{ConnectionWizard.ConnectCode(ConnectionCredentials.Parse(value));}catch(ArgumentException){ConnectionWizard.ReportFailure("The connect code is incomplete. Scan the current host QR code or enter its IP/PIN.");}
        }
        void DisposeConnectivity(){Application.deepLinkActivated-=HandleConnectionLink;if(NavigationMenu!=null)Destroy(NavigationMenu.gameObject);}
        void EnsureNavigationMenu()
        {
            if(NavigationMenu!=null)return;
            var root=new GameObject("Application menu",typeof(RectTransform));NavigationMenu=root.AddComponent<AppNavigationPanel>();
            NavigationMenu.Initialize(theme,view,()=>Onboarding?.Restricted!=true&&ConnectionWizard?.OpenRequested==true,ShowMainMenu,()=>ConnectionWizard?.CloseMenu(),()=>DominantRight);
        }
        public void ShowMainMenu(){if(Onboarding?.Step==TutorialStep.Boot)return;ShowConnectionWizard();Onboarding?.MenuOpened();}
        void EnsureConnectionWizard()
        {
            if(ConnectionWizard!=null)return;var obj=new GameObject("Connect wizard",typeof(RectTransform));ConnectionWizard=obj.AddComponent<ConnectWizard>();ConnectionWizard.Initialize(theme,(credentials,cancel)=>{Onboarding?.SourceRequested();return ConnectVerifiedAsync(credentials,cancel);});ConnectionWizard.ConfigurePresentation(()=>Ready);ConfigureSettingsWizard();ConfigureRecordingBrowser();ConfigureRecoveryWizard();ConnectionWizard.Place(view.transform);
        }
        public void ShowConnectionWizard(){UnityEngine.Object.FindFirstObjectByType<TimelinePointerInput>()?.CancelCapturedInput();EnsureConnectionWizard();ConnectionWizard.Reopen();ConnectionWizard.Place(view.transform);}
        public async Task CloseTutorialRecordingAsync(){
            CancelLocalOpening();if(gracefulStopTask!=null)await gracefulStopTask;
            Ready=false;motion.HideImmediately();motion.ContentReady=false;panelMotion?.HideImmediately();MapBase?.HideImmediately();GetComponent<WristTimeline>()?.HideImmediately();
        }
        public async Task ConnectVerifiedAsync(ConnectionCredentials credentials,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();pairedConnection=credentials??throw new ArgumentNullException(nameof(credentials));endpoint=credentials.Endpoint.ToString();token=credentials.Token;
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            resumePoint=null;resumePanels=null;ClearRecoveryIntents();StartTransportRecovery(false,completion);var owned=recoveryOwner;
            using(cancellation.Register(()=>{completion.TrySetCanceled();owned?.Cancel();}))await completion.Task;
        }
    }
}
