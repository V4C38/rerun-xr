"""Execute production local-open completion paths, including ignored cancellation."""
from pathlib import Path
import unittest
from test_connection_dialog_completion import method, RUNTIME
from csharp_harness import execute

class LocalOpenDialogRecoveryTests(unittest.TestCase):
    def test_terminal_and_stale_completions(self):
        production = '\n'.join(method(RUNTIME/'Connectivity/ConnectWizard.Library.cs', signature) for signature in ('public long OpeningCancellationRevision', 'async void OpenRecording(', 'public void DismissPresented(', 'void CancelOpening('))
        production += '\n' + method(RUNTIME/'Connectivity/ConnectWizard.cs', 'void AbortOperation(')
        production += '\n' + method(RUNTIME/'Connectivity/ConnectWizard.cs', 'void OnDisable(')
        execute(r'''
using System;
using System.Threading;
using System.Threading.Tasks;
class Texture {}
class Scanner {public void Cancel(){}}
static class UiLocalization { public static string Text(string s)=>s; }
class Wizard {
 bool busy,openingLocal; string openingTitle,openingStage; Texture openingThumbnail;float openingFraction;
 int generation;CancellationTokenSource operation;Scanner scanner=new Scanner();bool Captured;
 public Action CancelLocalOpening;public bool Visible=true,Closing;
 public void Disable(){OnDisable();Visible=false;}
 public void CancelOpen(){CancelOpening();}
 void ReportOpeningProgress(float value,string text){}
 void CloseMenu(){CancelOpening();AbortOperation();Closing=true;}
 public Exception LastFailure;public string Page="home",Message;
 public bool Busy=>busy;public bool Opening=>openingLocal;
 /*BEGIN_OPERATION*/
 void Show(string page){Page=page;}void SetMessage(string s){Message=s;}
 public void Open(Func<CancellationToken,Task> action){OpenRecording(action);}
 public void Home(){CancelOpening();AbortOperation();Page="home";}
 /*PRODUCTION*/
}
class Program {
 static void Need(bool value,string why){if(!value)throw new Exception(why);}
 static async Task Run(){
  var w=new Wizard();w.Open(c=>Task.FromCanceled(new CancellationToken(true)));await Task.Delay(20);
  Need(!w.Busy&&!w.Opening&&w.Page=="local-library"&&w.OpeningCancellationRevision==1,"cancellation stranded opening UI or missing cancellation revision");
  w.Open(c=>Task.FromException(new Exception("bad archive")));await Task.Delay(20);
  Need(!w.Busy&&!w.Opening&&w.LastFailure?.Message=="bad archive","failure stranded opening UI");
  var stale=new TaskCompletionSource<bool>();w=new Wizard();w.Open(c=>stale.Task);w.Home();
  var replacement=new TaskCompletionSource<bool>();w.Open(c=>replacement.Task);stale.SetException(new Exception("stale"));await Task.Delay(20);
  Need(w.LastFailure==null&&w.Busy&&w.Opening,"stale failure mutated replacement");
  w.Home();var revision=w.OpeningCancellationRevision;replacement.SetCanceled();await Task.Delay(20);Need(w.Page=="home"&&!w.Busy&&!w.Opening&&w.OpeningCancellationRevision==revision,"late cancellation escaped Home or incremented revision");
  w=new Wizard();var presented=new TaskCompletionSource<bool>();w.Open(c=>presented.Task);int cancels=0;w.CancelLocalOpening=()=>cancels++;
  w.DismissPresented();Need(w.Visible&&w.Closing&&!w.Opening&&w.OpeningCancellationRevision==0&&cancels==0,"successful close fade was mistaken for cancellation");
  w.Disable();presented.SetResult(true);await Task.Delay(20);Need(w.OpeningCancellationRevision==0&&cancels==0,"successful disable canceled the presented source");
  w=new Wizard();var cancelPending=new TaskCompletionSource<bool>();w.Open(c=>cancelPending.Task);w.CancelOpen();Need(w.OpeningCancellationRevision==1&&!w.Opening,"explicit cancellation did not signal once");w.CancelOpen();Need(w.OpeningCancellationRevision==1,"duplicate cancellation signaled twice");cancelPending.SetCanceled();await Task.Delay(20);Need(w.OpeningCancellationRevision==1,"stale canceled completion signaled twice");
  Console.WriteLine("PASS current cancellation/failure releases busy/opening and stale completion cannot mutate Home/replacement");
 }
 static void Main(){Run().GetAwaiter().GetResult();}
}
'''.replace('/*PRODUCTION*/',production).replace('/*BEGIN_OPERATION*/', method(RUNTIME/'Connectivity/ConnectWizard.cs', 'int BeginOperation(')))
