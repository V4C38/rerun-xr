"""Exercise actual MRI cut acknowledgement against the actual canonical controls method."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from test_connection_dialog_completion import ROOT, RUNTIME, method

class MriCutAcknowledgement(unittest.TestCase):
    def test_presentation_metadata_does_not_block_cut_or_reset_ack(self):
        source=r'''
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TensorPanelRenderer=Panel;
class Parameters {
 public JObject Selection;
 public double Gamma=>1;
 public JObject Raw=JObject.Parse("{\"colormap\":\"Grayscale\",\"filter\":\"Nearest\"}");
 /*CONTROLS*/
}
class Entity {public uint entity_idx=7;}
class Panel {public Entity Entity=new Entity();public Parameters Parameters=new Parameters();}
class Owner {
 readonly Dictionary<int,Panel> tensorPanels=new Dictionary<int,Panel>();
 readonly Dictionary<int,JObject> mriPendingCuts=new Dictionary<int,JObject>();
 readonly Dictionary<uint,int> mriEnabledCuts=new Dictionary<uint,int>();
 readonly Dictionary<uint,Dictionary<int,JObject>> mriResetSelections=new Dictionary<uint,Dictionary<int,JObject>>();
 readonly Dictionary<uint,JObject> mriSharedStyle=new Dictionary<uint,JObject>();
 static readonly string[] MriStyleFields={"colormap","gamma","filter","value_range"};
 bool sendingTensorControl;int sent,queued;JObject lastQueued;
 bool IsMriPanel(Panel panel)=>true;
 JObject DesiredTensorControls(Panel panel)=>panel.Parameters.Controls();
 void QueueTensorControls(Panel panel,JObject controls){queued++;lastQueued=(JObject)controls.DeepClone();}
 void SendTensorControls(){sent++;}
 /*STYLE*/
 /*OBSERVE*/
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 public static void Main(){
  var owner=new Owner();var panel=new Panel();owner.tensorPanels[1]=panel;
  panel.Parameters.Selection=JObject.Parse("{\"width\":{\"dimension\":2},\"height\":{\"dimension\":1},\"indices\":{\"0\":85},\"sliders\":[0],\"source_width\":256,\"source_height\":156}");
  var canonical=(JObject)panel.Parameters.Controls()["selection"];
  Need(canonical["source_width"]==null&&panel.Parameters.Selection["source_width"]!=null,"canonical controls modified presentation metadata");
  owner.mriPendingCuts[1]=(JObject)canonical.DeepClone();panel.Parameters.Selection["indices"]["0"]=86;
  owner.ObserveMriCuts();Need(owner.mriPendingCuts.Count==1&&!owner.mriEnabledCuts.ContainsKey(7),"unacknowledged index enabled cut");
  panel.Parameters.Selection["indices"]["0"]=85;owner.ObserveMriCuts();
  Need(owner.mriPendingCuts.Count==0&&owner.mriEnabledCuts[7]==1,"accepted source-axis cut ignored presentation metadata");
  var reset=(JObject)canonical.DeepClone();reset["indices"]["0"]=128;owner.mriResetSelections[7]=new Dictionary<int,JObject>{{1,reset}};
  owner.ObserveMriCuts();Need(owner.mriEnabledCuts[7]==1,"unacknowledged reset removed cut");
  panel.Parameters.Selection["indices"]["0"]=128;owner.ObserveMriCuts();
  Need(owner.mriResetSelections.Count==0&&!owner.mriEnabledCuts.ContainsKey(7),"accepted reset ignored presentation metadata");
  panel.Parameters.Raw["value_range"]=new JArray(0,2780);
  var style=panel.Parameters.Controls();owner.mriSharedStyle[7]=style;
  for(int i=0;i<250;i++)owner.EnsureMriStyle(panel);
  Need(owner.queued==0&&owner.sent==0,"Automatic range acknowledgement caused runaway style requests");
  style["colormap"]="Inferno";owner.EnsureMriStyle(panel);
  Need(owner.queued==1&&owner.sent==1&&(string)owner.lastQueued["colormap"]=="Inferno","New palette did not queue");
  panel.Parameters.Raw["colormap"]="Inferno";
  for(int i=0;i<250;i++)owner.EnsureMriStyle(panel);
  Need(owner.queued==1&&owner.sent==1,"Accepted palette kept queuing automatic-range requests");
  style["value_range"]=new JArray(50,2000);owner.EnsureMriStyle(panel);
  Need(owner.queued==2,"Explicit range change was ignored");
  panel.Parameters.Raw["value_range_override"]=new JArray(50,2000);
  for(int i=0;i<250;i++)owner.EnsureMriStyle(panel);
  Need(owner.queued==2&&owner.sent==2,"Acknowledged explicit range kept resubmitting");
  Console.WriteLine("PASS actual canonical MRI controls: cut/reset acknowledgement, stale index rejected, automatic/explicit ranges quiescent across750 refreshes");
 }
}
'''
        source=source.replace('/*CONTROLS*/',method(ROOT/'clients/unity/Packages/com.rerunxr.client/Runtime/TensorParameters.cs','public JObject Controls(')).replace('/*OBSERVE*/',method(RUNTIME/'WorkspacePresenter.Tensors.cs','void ObserveMriCuts(')).replace('/*STYLE*/',method(RUNTIME/'WorkspacePresenter.Tensors.cs','void EnsureMriStyle('))
        with tempfile.TemporaryDirectory(prefix='rerun-xr-mri-cut-') as directory:
            root=Path(directory)
            (root/'Program.cs').write_text(source)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (root/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /></ItemGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(root/'Harness.csproj'),'--artifacts-path',str(root/'artifacts')],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout,end='')
