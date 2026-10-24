using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<RecoveryPhase> recoveryPhase;Action retryRecovery,cancelRecovery,chooseRecoverySource;
        public void ConfigureRecovery(Func<RecoveryPhase> phase,Action retry,Action cancel,Action chooseSource){recoveryPhase=phase;retryRecovery=retry;cancelRecovery=cancel;chooseRecoverySource=chooseSource;}
        public void ShowRecovery(RecoveryPhase phase,string status)
        {
            if(phase==RecoveryPhase.Connected){RecoveryPresented();return;}
            gameObject.SetActive(true);busy=false;ClearPage();page="recovery";SetPageLayout("recovery");
            SetMessage(status);
            Label("Recovery uses this session's verified host identity. Commands, selected goals and linked groups are revoked. Release held input before using controls again.",new Rect(-300,36,600,100));
            Label("Original source, cursor, layout, rates, tensor and map choices restore when available. Plot/log/table/audio/category windows reset to recorded defaults. Source changes require explicit choice.",new Rect(-300,-65,600,100));
            if(phase==RecoveryPhase.SourceUnavailable)Button("recovery-source","Choose a recording on this trusted host",new Rect(-300,-175,600,40),()=>chooseRecoverySource?.Invoke());
            else if(phase!=RecoveryPhase.TrustRequired&&phase!=RecoveryPhase.ShutdownBlocked&&phase!=RecoveryPhase.Stopped)Button("recovery-retry","Retry verified host now",new Rect(-300,-175,600,40),()=>retryRecovery?.Invoke());
            else if(phase==RecoveryPhase.Stopped)Button("recovery-retry","Reconnect verified host",new Rect(-300,-175,600,40),()=>retryRecovery?.Invoke());
            Button("recovery-cancel","Cancel recovery",new Rect(-300,-235,290,40),()=>{cancelRecovery?.Invoke();ShowRecovery(RecoveryPhase.Stopped,"Disconnected. No automatic retries are pending.");});
            Button("recovery-options","Main menu",new Rect(10,-235,290,40),()=>{cancelRecovery?.Invoke();Reopen();});
            AddMainMenuControl(()=>{cancelRecovery?.Invoke();Reopen();});
        }
        public void RecoveryPresented(){if(page=="recovery")gameObject.SetActive(false);}
        bool PresentRecoveryFailure()
        {
            var phase=recoveryPhase?.Invoke()??RecoveryPhase.Idle;
            return page=="recovery"||phase==RecoveryPhase.RetryRequired||phase==RecoveryPhase.TrustRequired||phase==RecoveryPhase.SourceUnavailable||phase==RecoveryPhase.ShutdownBlocked;
        }
    }
}
