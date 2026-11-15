"""Execute production connection/wizard methods without launching Unity or building an APK."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(os.environ.get("CONNECTION_UI_SOURCE_ROOT", Path(__file__).resolve().parents[1]))
RUNTIME = ROOT / "clients/unity/Assets/RerunXRUnityClient/Runtime"


def method(path, signature):
    source = path.read_text()
    begin = source.index(signature)
    brace = source.index("{", begin)
    depth = 1
    end = brace + 1
    while depth:
        depth += (source[end] == "{") - (source[end] == "}")
        end += 1
    return source[begin:end]


HARNESS = r'''
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
class Credentials { public Uri Endpoint=new Uri("wss://localhost/rerun-xr"); public string Token="test"; }
enum RecoveryPhase { ShutdownBlocked, Backoff, RetryRequired, TrustRequired, SourceUnavailable }
class TransportRecovery {
    public bool Cancelled; public RecoveryPhase Phase; public Exception LastFailure;
    public string Status=""; public event Action Changed;
    public void BeginShutdown() {} public void Cancel(){Cancelled=true;}
}
class View { public object transform; }
class ConnectionCredentials : Credentials { public static TaskCompletionSource<ConnectionCredentials> Bootstrap; public Task<ConnectionCredentials> ResolveBootstrapAsync(CancellationToken cancellation){return Bootstrap?.Task??Task.FromResult(this);} }
class Presenter {
    public bool isActiveAndEnabled=true, blockedTransport;
    CancellationTokenSource localOpenCancellation;
    object resumePoint,resumePanels,Session,gracefulStopSession;
    ConnectionCredentials pairedConnection;
    string endpoint,token; public string Status;
    public Exception ConnectionFailure;
    TaskCompletionSource<bool> connectionCompletion;
    Task recoveryTask,gracefulStopTask,gracefulFinishTask;
    public TransportRecovery recoveryOwner;
    public Wizard ConnectionWizard;
    View view=new View();
    public bool SynchronousHello;
    public TaskCompletionSource<bool> Attempt;
    void ClearRecoveryIntents() {} void RevokeTransportInput() {}
    void EnsureConnectionWizard() {}
    public int StopCount;public TaskCompletionSource<bool> HeldStop;
    public void AttachSource(){Session=new object();}
    Task StopBeforeTransportClose(object session){StopCount++;return HeldStop?.Task??Task.CompletedTask;}
    public int FinishCount;
    async Task FinishTransportShutdown(object session,Task stop){await stop;FinishCount++;}
    Task RunRecoveryOwner(TransportRecovery owner,Task previous,Task stop,bool retainSource){
        Attempt=connectionCompletion;
        if(SynchronousHello)Attempt?.TrySetResult(true);
        return Task.CompletedTask;
    }
    public void Connect(){StartTransportRecovery(false);}
    /*PRESENTER*/
}
class Scanner { public int Starts;public void Begin(){Starts++;} }
class Wizard {
    readonly Scanner scanner=new Scanner();
    public int ScanStarts=>scanner.Starts;
    public bool Visible=true,Finished,Busy;
    bool busy; int generation;
    CancellationTokenSource operation;
    public Exception LastFailure;
    public string Page="home",Message;
    public TaskCompletionSource<bool> Transition=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Func<ConnectionCredentials,CancellationToken,Task> connect;
    public Wizard(Func<ConnectionCredentials,CancellationToken,Task> connect){this.connect=connect;}
    public void Begin(){FoundCode(new ConnectionCredentials());}
    public void Cancel(){generation++;busy=false;operation.Cancel();Page="home";}
    /*BEGIN_OPERATION*/
    void Show(string page){Page=page;}
    void SetMessage(string message){Message=message;}
    void Remember(ConnectionCredentials credentials){}
    bool PresentRecoveryFailure(){return false;}
    void FinishConnection(){Finished=true;Visible=false;operation.Cancel();Transition.TrySetResult(true);}
    public void ShowRecovery(RecoveryPhase phase,string status){} public void Place(object transform){}
    /*WIZARD*/
}
class Program {
    static void Need(bool value,string reason){if(!value)throw new Exception(reason);}
    static async Task Complete(Task task){
        Need(await Task.WhenAny(task,Task.Delay(3000))==task,"connection continuation did not finish");
        await task;
    }
    static async Task Cancelled(Task task){
        try {await Complete(task);throw new Exception("connection unexpectedly succeeded");}
        catch(OperationCanceledException){}
    }
    static async Task Run(){
        var draining=new Presenter{HeldStop=new TaskCompletionSource<bool>()};draining.AttachSource();
        draining.CancelTransportRecovery();draining.CancelTransportRecovery();
        Need(draining.StopCount==1,"repeated cancellation started concurrent source retirement");
        var firstDrainOwner=draining.recoveryOwner=new TransportRecovery();draining.CancelTransportRecovery();
        var replacementDrainOwner=draining.recoveryOwner=new TransportRecovery();draining.CancelTransportRecovery();
        draining.HeldStop.SetResult(true);await Task.Delay(20);
        Need(draining.StopCount==1&&draining.FinishCount==1,"shared source ran terminal cleanup more than once");
        Need(firstDrainOwner.Cancelled&&replacementDrainOwner.Cancelled,"shared shutdown missed a captured transport owner");
        draining.CancelTransportRecovery();await Task.Delay(20);
        Need(draining.StopCount==1&&draining.FinishCount==1,"completed shutdown ran again for the same source");
        Console.WriteLine("PASS repeated close shares one retirement and terminal finish while canceling every owner");
        var p=new Presenter();
        var first=p.ConnectVerifiedAsync(new ConnectionCredentials(),CancellationToken.None);
        Need(!first.IsCompleted,"fresh request was canceled by its own teardown");
        var oldAttempt=p.Attempt;var oldOwner=p.recoveryOwner;
        var second=p.ConnectVerifiedAsync(new ConnectionCredentials(),CancellationToken.None);
        await Cancelled(first);
        Need(oldOwner.Cancelled,"superseded owner remained active");
        Need(!oldAttempt.TrySetResult(true)&&!second.IsCompleted,"stale hello completed the replacement");
        p.Attempt.TrySetResult(true);await Complete(second);
        Console.WriteLine("PASS supersession, stale hello and successful completion");

        p=new Presenter();using(var stop=new CancellationTokenSource()){
            var pending=p.ConnectVerifiedAsync(new ConnectionCredentials(),stop.Token);
            stop.Cancel();await Cancelled(pending);
            Need(p.recoveryOwner.Cancelled,"user cancellation left the transport active");
        }
        Console.WriteLine("PASS user cancellation");

        p=new Presenter();using(var stop=new CancellationTokenSource()){
            var pending=p.ConnectVerifiedAsync(new ConnectionCredentials(),stop.Token);
            p.Attempt.TrySetResult(true);await Complete(pending);stop.Cancel();
            Need(!p.recoveryOwner.Cancelled,"completed request retained its cancellation registration");
        }
        Console.WriteLine("PASS cancellation registration released after hello");

        p=new Presenter{SynchronousHello=true};await Complete(p.ConnectVerifiedAsync(new ConnectionCredentials(),CancellationToken.None));
        Console.WriteLine("PASS synchronous hello");

        p=new Presenter{isActiveAndEnabled=false};await Cancelled(p.ConnectVerifiedAsync(new ConnectionCredentials(),CancellationToken.None));
        p=new Presenter{blockedTransport=true};
        try {await Complete(p.ConnectVerifiedAsync(new ConnectionCredentials(),CancellationToken.None));throw new Exception("blocked transport succeeded");}
        catch(IOException){}
        Console.WriteLine("PASS inactive and blocked presenters terminate the request");

        p=new Presenter();var wizard=new Wizard(p.ConnectVerifiedAsync);p.ConnectionWizard=wizard;wizard.Begin();
        Need(wizard.Visible&&!wizard.Finished,"wizard closed before hello");
        p.Attempt.TrySetResult(true);await Complete(wizard.Transition.Task);
        Need(!wizard.Visible&&wizard.Finished,"successful connect left the checking dialog visible");
        Need(!p.recoveryOwner.Cancelled,"closing the successful dialog canceled its transport");
        Console.WriteLine("PASS production wizard closes after hello and keeps transport alive");
        wizard=new Wizard((credentials,cancel)=>Task.FromException(new IOException("Host unavailable")));wizard.Begin();await Task.Delay(30);Need(wizard.Page=="scan"&&wizard.Message.Contains("Host unavailable")&&wizard.ScanStarts==1,"QR failure lost scan recovery or actionable status");
        Console.WriteLine("PASS QR failure remains in scan flow without PIN entry");
        wizard=new Wizard((credentials,cancel)=>Task.FromCanceled(new CancellationToken(true)));wizard.Begin();await Task.Delay(30);Need(wizard.Page=="scan"&&wizard.Message.Contains("timed out")&&wizard.ScanStarts==1,"QR timeout left a busy or silent dialog");
        Console.WriteLine("PASS QR timeout provides scan recovery");
        int connections=0;ConnectionCredentials.Bootstrap=new TaskCompletionSource<ConnectionCredentials>();
        wizard=new Wizard((credentials,cancel)=>{connections++;return Task.CompletedTask;});wizard.Begin();wizard.Cancel();
        ConnectionCredentials.Bootstrap.SetResult(new ConnectionCredentials());await Task.Delay(30);
        Need(connections==0&&wizard.Page=="home"&&!wizard.Finished,"canceled bootstrap connected or navigated after returning Home");ConnectionCredentials.Bootstrap=null;
        var staleFailure=new TaskCompletionSource<bool>();wizard=new Wizard((credentials,cancel)=>staleFailure.Task);wizard.Begin();wizard.Cancel();staleFailure.SetException(new IOException("old failure"));await Task.Delay(30);
        Need(wizard.LastFailure==null&&wizard.Page=="home","stale connection failure poisoned the replacement flow");
        Console.WriteLine("PASS canceled bootstrap and stale failure cannot mutate the new flow");
    }
    static int Main(){try {Run().GetAwaiter().GetResult();return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
'''


class ConnectionDialogCompletionTests(unittest.TestCase):
    def test_delayed_tutorial_close_preserves_replacement(self):
        body=method(RUNTIME / "WorkspacePresenter.Connectivity.cs", "public async Task CloseTutorialRecordingAsync(")
        source=r'''
using System;
using System.Threading.Tasks;
class Presenter {
 public bool Ready=true;Task gracefulStopTask;public TaskCompletionSource<bool> Drain=new TaskCompletionSource<bool>();
 void CancelLocalOpening(){Ready=false;gracefulStopTask=Drain.Task;}
 /*CLOSE*/
}
class Program { static async Task Main(){
 var p=new Presenter();var closing=p.CloseTutorialRecordingAsync();
 if(p.Ready||closing.IsCompleted)throw new Exception("close did not hide synchronously and await retirement");
 p.Ready=true;p.Drain.SetResult(true);await closing;
 if(!p.Ready)throw new Exception("old tutorial close hid replacement recording");
 Console.WriteLine("PASS delayed tutorial close preserves replacement workspace");
} }
'''
        from csharp_harness import execute
        execute(source.replace("/*CLOSE*/",body))

    def test_local_presentation_failure_reopens_recovery_once(self):
        body=method(RUNTIME / "WorkspacePresenter.LocalReplay.cs", "void FailLocalPresentation(")
        source=r'''
using System;
class Audio { public int Muted;public void MuteImmediately(){Muted++;} }
class Tour { public int Cancelled;public void CancelSampleIntroduction(){Cancelled++;} }
class Motion { public bool OpeningHeld=true; }
class Wizard { public int Reports;public string Error;public void ReportFailure(string error){Reports++;Error=error;} }
class Presenter {
 bool localPresentationFailed;public bool Ready=true;public string Status,PresentationError;
 public Audio AudioRenderer=new Audio();public Tour Onboarding=new Tour();public Motion motion=new Motion();public Wizard ConnectionWizard;
 void EnsureConnectionWizard(){ConnectionWizard??=new Wizard();}
 /*FAIL*/
 public void Fail(){FailLocalPresentation(new Exception("Upload rejected"));}
}
class Program { static void Main(){
 var p=new Presenter();p.Fail();p.Fail();
 if(p.Ready||p.motion.OpeningHeld||p.AudioRenderer.Muted!=1||p.Onboarding.Cancelled!=1||p.ConnectionWizard.Reports!=1||p.ConnectionWizard.Error!="Upload rejected"||p.PresentationError!="Upload rejected")throw new Exception("local failure did not release recovery UI exactly once");
 Console.WriteLine("PASS local presentation failure releases intro, mutes audio and opens actionable recovery once");
} }
'''
        from csharp_harness import execute
        execute(source.replace("/*FAIL*/", body))

    def test_production_connection_and_wizard_lifecycle(self):
        presenter = "\n".join([
            method(RUNTIME / "WorkspacePresenter.Connectivity.cs", "public async Task ConnectVerifiedAsync("),
            method(RUNTIME / "WorkspacePresenter.Recovery.cs", "public void CancelTransportRecovery("),
            method(RUNTIME / "WorkspacePresenter.Recovery.cs", "static async Task CancelOwnerAfterShutdown("),
            method(RUNTIME / "WorkspacePresenter.Recovery.cs", "void StartTransportRecovery("),
        ])
        wizard = method(RUNTIME / "Connectivity/ConnectWizard.cs", "async void FoundCode(")
        source = HARNESS.replace("/*PRESENTER*/", presenter).replace("/*WIZARD*/", wizard).replace("/*BEGIN_OPERATION*/", method(RUNTIME / "Connectivity/ConnectWizard.cs", "int BeginOperation("))
        source += "\nstatic class UiLocalization { public static string Text(string value)=>value; }\n"
        from csharp_harness import execute
        execute(source)


if __name__ == "__main__":
    unittest.main()
