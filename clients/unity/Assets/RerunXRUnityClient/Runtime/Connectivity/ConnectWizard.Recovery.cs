using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        RecoveryPhase visibleRecoveryPhase;string recoveryStatus;
        Func<RecoveryPhase> recoveryPhase;Action retryRecovery,cancelRecovery,chooseRecoverySource;
        public void ConfigureRecovery(Func<RecoveryPhase> phase,Action retry,Action cancel,Action chooseSource){recoveryPhase=phase;retryRecovery=retry;cancelRecovery=cancel;chooseRecoverySource=chooseSource;}
        public void ShowRecovery(RecoveryPhase phase,string status)
        {
            if(phase==RecoveryPhase.Connected){RecoveryPresented();return;}
            visibleRecoveryPhase=phase;recoveryStatus=UiLocalization.Original(status);gameObject.SetActive(true);busy=false;ClearPage();page="recovery";SetPageLayout("recovery");
            SetMessage(status);
            Label(UiLocalization.Text("Reconnecting to the same computer. Release held input before using controls again."),new Rect(-330,100,660,120));
            Label(UiLocalization.Text("Original source, cursor, layout, rates, tensor and map choices restore when available. Plot/log/table/audio/category windows reset to recorded defaults. Source changes require explicit choice."),new Rect(-330,-32,660,120));
            if(phase==RecoveryPhase.SourceUnavailable)Button("recovery-source",UiLocalization.Text("Choose a recording on this computer"),new Rect(-330,-136,660,64),()=>chooseRecoverySource?.Invoke());
            else if(phase!=RecoveryPhase.ConnectionFailed&&phase!=RecoveryPhase.ShutdownBlocked&&phase!=RecoveryPhase.Stopped)Button("recovery-retry",UiLocalization.Text("Retry connection"),new Rect(-330,-136,660,64),()=>retryRecovery?.Invoke());
            else if(phase==RecoveryPhase.Stopped)Button("recovery-retry",UiLocalization.Text("Reconnect"),new Rect(-330,-136,660,64),()=>retryRecovery?.Invoke());
            Button("recovery-cancel",UiLocalization.Text("Cancel recovery"),new Rect(-330,-224,660,64),()=>{cancelRecovery?.Invoke();ShowRecovery(RecoveryPhase.Stopped,UiLocalization.Text("Disconnected. No automatic retries are pending."));});
            Button("recovery-options",UiLocalization.Text("Main menu"),new Rect(10,-235,290,40),()=>{cancelRecovery?.Invoke();Reopen();});
            AddMainMenuControl(()=>{cancelRecovery?.Invoke();Reopen();});
        }
        public void RecoveryPresented(){if(page=="recovery")DismissPresented();}
        bool PresentRecoveryFailure()
        {
            var phase=recoveryPhase?.Invoke()??RecoveryPhase.Idle;
            return page=="recovery"||phase==RecoveryPhase.RetryRequired||phase==RecoveryPhase.ConnectionFailed||phase==RecoveryPhase.SourceUnavailable||phase==RecoveryPhase.ShutdownBlocked;
        }
    }
}
