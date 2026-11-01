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
class ConnectionCredentials : Credentials { public Task<ConnectionCredentials> ResolveBootstrapAsync(CancellationToken cancellation){return Task.FromResult(this);} }
class Presenter {
    public bool isActiveAndEnabled=true, blockedTransport;
    CancellationTokenSource localOpenCancellation;
    object resumePoint,resumePanels,Session,gracefulStopSession;
    ConnectionCredentials pairedConnection;
    string endpoint,token; public string Status;
    public Exception ConnectionFailure;
    TaskCompletionSource<bool> connectionCompletion;
    Task recoveryTask,gracefulStopTask;
    public TransportRecovery recoveryOwner;
    public Wizard ConnectionWizard;
    View view=new View();
    public bool SynchronousHello;
    public TaskCompletionSource<bool> Attempt;
    void ClearRecoveryIntents() {} void RevokeTransportInput() {}
    void EnsureConnectionWizard() {}
    Task StopBeforeTransportClose(object session){return Task.CompletedTask;}
    Task FinishTransportShutdown(TransportRecovery owner,object session,Task stop){owner?.Cancel();return Task.CompletedTask;}
    Task RunRecoveryOwner(TransportRecovery owner,Task previous,Task stop,bool retainSource){
        Attempt=connectionCompletion;
        if(SynchronousHello)Attempt?.TrySetResult(true);
        return Task.CompletedTask;
    }
    public void Connect(){StartTransportRecovery(false);}
    /*PRESENTER*/
}
class Wizard {
    public bool Visible=true,Finished,Busy;
    bool busy; int generation;
    CancellationTokenSource operation;
    public Exception LastFailure;
    public string Page="home",Message;
    public TaskCompletionSource<bool> Transition=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Func<ConnectionCredentials,CancellationToken,Task> connect;
    public Wizard(Func<ConnectionCredentials,CancellationToken,Task> connect){this.connect=connect;}
    public void Begin(){FoundCode(new ConnectionCredentials());}
    public void Cancel(){operation.Cancel();}
    int BeginOperation(){operation=new CancellationTokenSource();busy=true;return ++generation;}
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
    }
    static int Main(){try {Run().GetAwaiter().GetResult();return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
'''


class ConnectionDialogCompletionTests(unittest.TestCase):
    def test_production_connection_and_wizard_lifecycle(self):
        config_path = Path.home() / ".config/rerun-xr/workspace.json"
        if not config_path.exists():
            self.skipTest("Requires the configured external Unity Mono installation")
        config = json.loads(config_path.read_text())
        development = Path(config["development_root"])
        mono_root = development / "Applications/Unity" / config["unity_version"] / "Unity.app/Contents/Resources/Scripting/MonoBleedingEdge"
        if not (mono_root / "bin/mono").is_file():
            self.skipTest("Unity Mono is unavailable")
        presenter = "\n".join([
            method(RUNTIME / "WorkspacePresenter.Connectivity.cs", "public async Task ConnectVerifiedAsync("),
            method(RUNTIME / "WorkspacePresenter.Recovery.cs", "public void CancelTransportRecovery("),
            method(RUNTIME / "WorkspacePresenter.Recovery.cs", "void StartTransportRecovery("),
        ])
        wizard = method(RUNTIME / "Connectivity/ConnectWizard.cs", "async void FoundCode(")
        source = HARNESS.replace("/*PRESENTER*/", presenter).replace("/*WIZARD*/", wizard)
        temporary = development / "Temporary/pico-rerun-integration"
        with tempfile.TemporaryDirectory(prefix="connection-dialog-", dir=temporary) as directory:
            path = Path(directory)
            (path / "Program.cs").write_text(source)
            result = subprocess.run([str(mono_root / "bin/mcs"), "-langversion:latest", "-out:" + str(path / "test.exe"), str(path / "Program.cs")], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            result = subprocess.run([str(mono_root / "bin/mono"), str(path / "test.exe")], capture_output=True, text=True, timeout=20)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            print(result.stdout, end="")


if __name__ == "__main__":
    unittest.main()
