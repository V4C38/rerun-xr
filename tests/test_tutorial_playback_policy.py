"""Run actual tutorial admission/cue methods against the production speech reducer."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from test_connection_dialog_completion import method, ROOT, RUNTIME

class TutorialPlaybackPolicyTests(unittest.TestCase):
    def test_tutorial_only_play_pin_and_once_per_entry_cue(self):
        controller=RUNTIME/'OnboardingController.cs'
        guidance=RUNTIME/'OnboardingController.Guidance.cs'
        methods='\n'.join([method(controller,'void AcceptTutorialPlay('),method(guidance,'void BeginRobotPlaybackNarration('),method(guidance,'void AdvanceRobotPlaybackNarration('),method(guidance,'bool GuidanceNarrationFinished {')])
        properties='\n'.join(line.strip() for line in guidance.read_text().splitlines() if any(name in line for name in ('public bool RobotPlaybackNarrationComplete=>','public bool RobotPlaybackNarrationRetired=>','bool RobotPlaybackNarrationFinished=>')))
        harness=r'''
using System;using System.Linq;using RerunXR.Client.Assistant;
struct Vector3 {}
class Spatial {public bool SubjectPinned;public void SetSubjectPin(bool value){SubjectPinned=value;}}
class Motion {public Spatial SpatialPresentation=new();}
class Map {public Vector3 Center;}
class Owner {public bool TimelinePlayingIntent;public string ActiveExampleId="go2-moving";public Motion motion=new();public Narrator AssistantNarrator=new();public Map MapBase=new();public int AnchorUpdates;public void UpdateRecordedSubjectPin(){AnchorUpdates++;}public bool TryRecordedSubjectHighlight(out Vector3 point){point=default;return true;}}
class Narrator {
 public AssistantCoordinator Coordinator=new();public int Accepted;readonly AuthoredNarrationLedger ledger=new();string current;
 public Narrator(){Coordinator.Changed+=state=>{if(current==null)return;if(state.SpokenCueIds.Contains(current))ledger.Complete(current);else if(state.ActiveSpeech==null)ledger.Retire(current);};}
 public bool AuthoredCueCompleted(string id)=>ledger.Completed(id);
 public bool AuthoredCueFinished(string id)=>ledger.Finished(id);
 public bool TryNarrateLabel(string id,string text,Func<Vector3> anchor){
  if(!ledger.CanStart(id)||Coordinator.Phase!=AssistantPhase.Idle)return false;
  var focus=new AssistantFocus(id,text,AssistantTargetKind.Ui);
  if(!Coordinator.TrySetFocus(Coordinator.Stamp,focus,out var stamp))return false;
  bool accepted=Coordinator.TryStartSpeech(stamp,new NarrationCue(id,text,NarrationSource.HighlightLabel,"en",id));if(accepted){ledger.Prepare(id);current=id;Accepted++;}return accepted;
 }
}
class Screen {public bool Visible;}
class AuthoredNarrationCatalogue {public static AuthoredNarrationCatalogue Current=new();public Row Get(string id)=>new Row();public class Row {public string Text="Watch the Go2 move through the office while its laser scans and camera images change.";}}
enum TutorialStep {Play,Done,RobotPlayback,Move,Scale,Camera,Entities,AccumulatedMap}
class Tutorial {
 public Owner owner=new();public TutorialStep Step;public bool SampleIntroductionOnly,LeavingHighlight;public Screen Narration=new();public bool playRequested,playPauseAccepted;public long guidanceRevision,narrationRun;public string NarrationScope=>GetInstanceID()+":"+narrationRun+":"+Step;string guidanceCue,robotPlaybackNarrationCue;bool robotPlaybackNarrationStarted;
 int GetInstanceID()=>42;
 void RetireGuidanceNarration(float seconds){owner.AssistantNarrator.Coordinator.UserInteraction();}
 /*METHODS*/
 /*PROPERTIES*/
 public void Play()=>AcceptTutorialPlay();public void Begin()=>BeginRobotPlaybackNarration();public void Advance()=>AdvanceRobotPlaybackNarration();public string Cue=>robotPlaybackNarrationCue;public bool CanAdvance=>GuidanceNarrationFinished;
}
class Program {static void Need(bool value,string message){if(!value)throw new Exception(message);}static void Main(){
 var tour=new Tutorial{Step=TutorialStep.Play};tour.owner.motion.SpatialPresentation.SubjectPinned=false;
 // Intro autoplay is already running. An accepted pause marks only the pause;
 // a later accepted resume may advance the lesson. Backend intent is the
 // production value after TimelinePanel has applied the accepted control.
 tour.owner.TimelinePlayingIntent=true;tour.Play();Need(!tour.playPauseAccepted&&!tour.playRequested,"already-playing intro advanced without an accepted pause/resume");
 tour.owner.TimelinePlayingIntent=false;tour.Play();Need(tour.playPauseAccepted&&!tour.playRequested,"accepted pause advanced before resume");
 Need(tour.owner.motion.SpatialPresentation.SubjectPinned&&tour.owner.AnchorUpdates==2,"accepted tutorial pause did not restore Go2 follow after scaling released PIN");
 tour.owner.TimelinePlayingIntent=true;tour.Play();Need(tour.playPauseAccepted&&tour.playRequested,"accepted resume did not advance the paused lesson");
 var alreadyPaused=new Tutorial{Step=TutorialStep.Play,playPauseAccepted=true};alreadyPaused.owner.TimelinePlayingIntent=true;alreadyPaused.Play();Need(alreadyPaused.playRequested,"paused lesson entry could not resume");
 var normal=new Tutorial{Step=TutorialStep.Done};normal.owner.motion.SpatialPresentation.SubjectPinned=false;normal.Play();Need(!normal.owner.motion.SpatialPresentation.SubjectPinned&&normal.owner.AnchorUpdates==0&&!normal.playRequested,"normal Play overwrote user PIN choice");
 var standalone=new Tutorial{Step=TutorialStep.Play,SampleIntroductionOnly=true};standalone.Play();Need(!standalone.owner.motion.SpatialPresentation.SubjectPinned&&!standalone.playRequested,"standalone introduction changed PIN");
 var narration=new Tutorial{Step=TutorialStep.RobotPlayback};var coordinator=narration.owner.AssistantNarrator.Coordinator;coordinator.OpenSource(1,null);narration.Begin();string first=narration.Cue;Need(coordinator.State.ActiveSpeech?.Id==first,"actual speech reducer did not admit lesson cue");
 coordinator.UserInteraction();for(int i=0;i<20;i++)narration.Advance();Need(narration.owner.AssistantNarrator.Accepted==1&&coordinator.State.ActiveSpeech==null,"PIN interaction restarted an accepted lesson cue");Need(!coordinator.State.SpokenCueIds.Contains(first)&&narration.RobotPlaybackNarrationRetired&&narration.CanAdvance&&!narration.RobotPlaybackNarrationComplete,"cancellation fabricated completion or blocked lesson advancement");
 narration.guidanceRevision++;narration.Begin();Need(narration.Cue==first&&narration.owner.AssistantNarrator.Accepted==1,"visual revision replayed the same logical tour instruction");
 narration.narrationRun++;narration.Begin();string second=narration.Cue;Need(first!=second&&narration.owner.AssistantNarrator.Accepted==2,"new tour could not narrate once with fresh identity");var stamp=coordinator.Stamp;Need(coordinator.TrySpeechPlaybackStarted(stamp,second)&&coordinator.TryFinishSpeech(stamp,second),"actual playback completion receipt rejected");for(int i=0;i<20;i++)narration.Advance();Need(narration.RobotPlaybackNarrationComplete&&narration.owner.AssistantNarrator.Accepted==2,"completed lesson requeued");
 Console.WriteLine("PASS actual tutorial-only Play PIN admission and production speech reducer cancellation/completion/visual-revision immunity/new-tour identity");
}}
'''.replace('/*METHODS*/',methods).replace('/*PROPERTIES*/',properties)
        with tempfile.TemporaryDirectory(prefix='rerun-xr-tutorial-policy-') as directory:
            folder=Path(directory);(folder/'Program.cs').write_text(harness)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (folder/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /></ItemGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),'--artifacts-path',str(folder/'artifacts')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)
