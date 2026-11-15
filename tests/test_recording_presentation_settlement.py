"""A coherent scene cursor alone is not proof that registered GPU fronts are current."""
import unittest
from test_connection_dialog_completion import RUNTIME
from csharp_harness import execute

class RecordingPresentationSettlementTests(unittest.TestCase):
    def test_pending_registered_depth_front_blocks_capture(self):
        source=(RUNTIME.parent/'Editor/UiExamplesReplayVerification.cs').read_text()
        settled=next(line.strip() for line in source.splitlines() if 'static bool Settled(' in line)
        execute(r'''
using System;using System.Linq;using System.Collections.Generic;
class Motion {public bool ContentReady=true;}
class Session {public long PresentedRevision=4,SceneRevision=4;}
class Depths {public IEnumerable<ulong> PendingDepthBlobIds=Array.Empty<ulong>();}
class WorkspacePresenter {public bool Ready=true,Loading,OpeningComplete=true;public Motion motion=new Motion();public Session Session=new Session();public Depths depths=new Depths();}
class Program {
/*SETTLED*/
static void Main(){
 var p=new WorkspacePresenter();if(!Settled(p))throw new Exception("current complete front rejected");
 p.depths.PendingDepthBlobIds=new ulong[]{42};if(Settled(p))throw new Exception("scene cursor accepted while old depth/color front remains displayed");
 p.depths.PendingDepthBlobIds=Array.Empty<ulong>();if(!Settled(p))throw new Exception("published registered front not admitted");
 p.Session.PresentedRevision--;if(Settled(p))throw new Exception("stale scene admitted");
 Console.WriteLine("PASS actual recording capture gate waits for registered depth/color front publication as well as coherent scene revision");
}}
'''.replace('/*SETTLED*/',settled))
