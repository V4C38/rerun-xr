"""Exercise the actual UI play handler while remote clock updates are delayed."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from test_connection_dialog_completion import method, RUNTIME

HARNESS = r'''
using System;
using System.Threading;
using System.Threading.Tasks;
class Facts {public string mode="playing";public long t;}
class Clock {public Facts Current=new Facts();}
class Bounds {public long Start=0,End=10;}
class Definition {public bool IsNavigation;public string name="log_time";public Bounds Bounds=new Bounds();}
class Session {public Clock Timeline=new Clock();public Definition ActiveTimeline=new Definition();public bool? LastPlaying;public Task SetPlayingAsync(bool value,CancellationToken cancellation){LastPlaying=value;return Task.CompletedTask;}}
class Audio {public void MuteImmediately(){}}
class Requests {public bool? PlayingIntent;public void SetPlayingIntent(bool value){PlayingIntent=value;}}
class Owner {
 public bool Ready=true,TimelinePlayingIntent=true;public Session Session=new Session();
 public Requests seekRequests=new Requests();Audio AudioRenderer=new Audio();
 CancellationTokenSource seekResumeCancellation;bool seekResumeIntent,loopPauseRequested;
 public bool Queued;public long Target;public bool Suppressed=>loopPauseRequested;
 void ResetTimelineSeek(){} void QueueTime(string name,long target,bool immediate,bool playing){Queued=true;Target=target;}
 void FinishTimelineGesture(){} void ExecuteReplayControl(Func<Session,CancellationToken,Task> command){command(Session,CancellationToken.None).GetAwaiter().GetResult();}
 /*HANDLER*/
}
class Program {
 static void Need(bool condition,string message){if(!condition)throw new Exception(message);}
 static int Main(){try{
  var waiting=new Owner();waiting.Session.Timeline.Current.t=9;waiting.TogglePlayback();
  Need(waiting.Suppressed&&waiting.Session.LastPlaying==false,"pause must immediately suppress loop while the remote clock still says playing");
  Need(waiting.Session.Timeline.Current.mode=="playing","fixture must retain the delayed backend fact");
  var endpoint=new Owner();endpoint.Session.Timeline.Current.t=10;endpoint.TogglePlayback();
  Need(endpoint.Suppressed&&!endpoint.Queued&&endpoint.Session.LastPlaying==false,"Pause at the endpoint must not enqueue a restart");
  var restart=new Owner{TimelinePlayingIntent=false};restart.Session.Timeline.Current.t=10;restart.Session.Timeline.Current.mode="paused";restart.TogglePlayback();
  Need(!restart.Suppressed&&restart.Queued&&restart.Target==0,"Play at the endpoint must retain the existing exact restart path");
  var pending=new Owner();pending.seekRequests.PlayingIntent=true;pending.TogglePlayback();
  Need(pending.Suppressed&&pending.seekRequests.PlayingIntent==false,"pause during a pending seek must revoke resume intent");
  Console.WriteLine("PASS production play handler: delayed pause, endpoint pause, exact restart and pending-seek pause");return 0;
 }catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
'''


class PlaybackLoopUiTests(unittest.TestCase):
    def test_delayed_remote_pause_and_endpoint_controls(self):
        configuration = Path.home() / ".config/rerun-xr/workspace.json"
        if not configuration.is_file():
            self.skipTest("Requires the configured Unity Mono installation")
        config = json.loads(configuration.read_text())
        development = Path(config["development_root"])
        mono = development / "Applications/Unity" / config["unity_version"] / "Unity.app/Contents/Resources/Scripting/MonoBleedingEdge/bin"
        if not (mono / "mcs").is_file():
            self.skipTest("Unity Mono is unavailable")
        handler = method(RUNTIME / "WorkspacePresenter.cs", "public void TogglePlayback(")
        with tempfile.TemporaryDirectory(prefix="playback-ui-", dir=development / "Temporary/pico-rerun-integration") as folder:
            root = Path(folder)
            source = root / "Program.cs"
            source.write_text(HARNESS.replace("/*HANDLER*/", handler))
            executable = root / "test.exe"
            result = subprocess.run([str(mono / "mcs"), "-langversion:latest", "-out:" + str(executable), str(source)], capture_output=True, text=True, timeout=30)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            result = subprocess.run([str(mono / "mono"), str(executable)], capture_output=True, text=True, timeout=20)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            print(result.stdout, end="")
