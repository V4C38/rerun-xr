"""Exercise actual standalone preparation and cue identity against the production ledger."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from test_connection_dialog_completion import method, ROOT, RUNTIME


class StandaloneNarrationIdentityTests(unittest.TestCase):
    def test_deliberate_reopen_is_fresh_but_visual_and_source_refresh_are_not(self):
        intro = RUNTIME / 'ExampleIntroductionController.cs'
        screen = RUNTIME / 'NarrativeScreen.cs'
        scope = next(line.strip() for line in intro.read_text().splitlines()
                     if 'public string StandaloneNarrationScope=>' in line)
        methods = '\n'.join([method(intro, 'public void PrepareStandalone('),
                             method(intro, 'public void CancelImmediately(')])
        identity = method(screen, 'string AuthoredCueIdentity(')
        harness = r'''
using System;using RerunXR.Client.Assistant;
class Source {public long SourceGeneration=1;}
class Motion {public bool OpeningHeld;}
class Wizard {public void SetNarrativeSuppressed(bool value){}}
class Owner {public long SourcePresentationRequest=1;public Source Session=new();public Motion motion=new();public Wizard ConnectionWizard=new();}
class Visual {public void HideImmediately(){}}
class Intro {
 enum Phase{Hidden,Preparing} Phase phase;public Owner owner=new();public bool Standalone;bool menuCovered;Action revealed;Visual hero=new(),narration=new();float seconds;Source sourceOwner,preparingOwner;long preparingGeneration,request;
 int GetInstanceID()=>17;
 /*SCOPE*/
 /*PREPARE*/
}
class OnboardingController {public static OnboardingController Active;public bool Running=true,SampleIntroductionOnly=true;public NarrativeScreen Narration;public Intro intro;public string NarrationScope="full-tour:1:Robot";public string StandaloneNarrationScope=>intro.StandaloneNarrationScope;}
class NarrativeScreen {
 public long NarrationRevision=1;int GetInstanceID()=>42;
 /*IDENTITY*/
 public string Cue(string line)=>AuthoredCueIdentity(line);
}
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  var intro=new Intro();intro.PrepareStandalone();var screen=new NarrativeScreen();var tour=new OnboardingController{Narration=screen,intro=intro};OnboardingController.Active=tour;
  var ledger=new AuthoredNarrationLedger();string title=screen.Cue("example.go2-moving.title"),transition=screen.Cue("example.go2-moving.transition");
  Need(title!=transition&&title.StartsWith("example-screen:"),"Standalone title/transition did not get distinct introduction cue identities");
  foreach(string cue in new[]{title,transition}){Need(ledger.Prepare(cue),"First opening rejected a cue");ledger.Started(cue);ledger.Complete(cue);}
  screen.NarrationRevision++;intro.owner.Session.SourceGeneration++;
  Need(screen.Cue("example.go2-moving.title")==title&&screen.Cue("example.go2-moving.transition")==transition,"Incidental visual/source generation replayed introduction");
  Need(!ledger.CanStart(title)&&!ledger.CanStart(transition),"Same introduction replayed consumed PCM");
  // The request is captured at PrepareStandalone, never read live from a later source request.
  intro.owner.SourcePresentationRequest++;
  Need(screen.Cue("example.go2-moving.title")==title,"In-flight introduction changed identity before new preparation");
  intro.PrepareStandalone();string nextTitle=screen.Cue("example.go2-moving.title"),nextTransition=screen.Cue("example.go2-moving.transition");
  Need(nextTitle!=title&&nextTransition!=transition,"Deliberately reopening the same recording reused completed cues");
  Need(ledger.CanStart(nextTitle)&&ledger.CanStart(nextTransition)&&ledger.Completed(title)&&ledger.Completed(transition),"Fresh opening erased prior actual completion or blocked new PCM");
  tour.SampleIntroductionOnly=false;string full=screen.Cue("example.go2-moving.title");
  intro.owner.SourcePresentationRequest++;intro.PrepareStandalone();screen.NarrationRevision++;
  Need(full==screen.Cue("example.go2-moving.title")&&full.StartsWith("tutorial-screen:"),"Standalone opening altered full-tour once-per-step identity");
  tour.NarrationScope="full-tour:2:Robot";Need(full!=screen.Cue("example.go2-moving.title"),"Explicit new full tour did not get a fresh cue");
  Console.WriteLine("STANDALONE_NARRATION_IDENTITY_PASS actual_prepare=captured_request same_request=stable visual_source_refresh=no_replay deliberate_reopen=fresh full_tour=unchanged");
 }
}
'''.replace('/*SCOPE*/', scope).replace('/*PREPARE*/', methods).replace('/*IDENTITY*/', identity)
        with tempfile.TemporaryDirectory(prefix='rerun-xr-standalone-cue-') as directory:
            folder = Path(directory)
            (folder / 'Program.cs').write_text(harness)
            project = ROOT / 'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (folder / 'Harness.csproj').write_text(
                f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                f'<TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup>'
                f'<ProjectReference Include="{project}" /></ItemGroup></Project>')
            result = subprocess.run(['dotnet', 'run', '--project', str(folder / 'Harness.csproj'),
                                     '--artifacts-path', str(folder / 'artifacts')],
                                    capture_output=True, text=True, timeout=120)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            print(result.stdout)
