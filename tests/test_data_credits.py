"""Exact retained attribution and production notice pagination, without Unity or a browser."""
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'clients/unity/Assets/RerunXRUnityClient'
STREAMING = ROOT / 'clients/unity/Assets/StreamingAssets/RerunXRExamples'


class DataCreditsTests(unittest.TestCase):
    def test_production_document_keeps_model_grants_separate_from_pending_recording(self):
        from csharp_harness import execute
        from test_connection_dialog_completion import method
        source = (APP / 'Runtime/Connectivity/DataCreditsDocument.cs').read_text()
        formatter = method(APP / 'Runtime/Connectivity/ConnectWizard.DataCredits.cs', 'static string CreditDocument(')
        execute(source + r'''
namespace RerunXR.Presentation {static class UiLocalization {public static string Text(string value)=>value;}}
namespace RerunXR.Presentation.Connectivity {
partial class ConnectWizard {
 static string CreditValue(string value)=>string.IsNullOrWhiteSpace(value)?"Not confirmed":value;
 /*FORMATTER*/
 public static string Render(DataRecordingCredit credit)=>CreditDocument(credit);
}}
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  var model=new RerunXR.Presentation.Connectivity.DataRecordingCredit{id="hero-hand",title="Hand",creator="Artec Group inc.",source_url="https://example.org/model",license="CC BY 3.0",license_url="https://creativecommons.org/licenses/by/3.0/",changes="Decimated and rescaled",original_notice_text="Full original notice\r\nNo endorsement.\n许可",source_sha256=new string('b',64),rights=new RerunXR.Presentation.Connectivity.DataRecordingRights{distribution_cleared=true}};
  var recording=new RerunXR.Presentation.Connectivity.DataRecordingCredit{creator="Recording creator",license="Unresolved recording licence",changes="Selected original frames",original_notice_text="Original recording notice",rights=new RerunXR.Presentation.Connectivity.DataRecordingRights{distribution_cleared=false},asset_credits=new[]{model}};
  string text=RerunXR.Presentation.Connectivity.ConnectWizard.Render(recording);
  foreach(var value in new[]{recording.creator,recording.license,recording.changes,recording.original_notice_text,model.title,model.creator,model.source_url,model.license,model.license_url,model.changes,model.original_notice_text,model.source_sha256,"Model credits","Source SHA-256: "})Need(text.Contains(value),"Full nested attribution must be visible: "+value);
  Need(text.Split("Recording permission is pending.").Length==2,"Permitted hero must not clear unresolved recording or add a false hero warning");
  var pages=RerunXR.Presentation.Connectivity.DataCreditsText.Split(text,p=>p.Length<=173);Need(string.Concat(pages)==text,"All nested original terms survive pagination");
  Console.WriteLine("PASS production nested-model credits, full original notice/hash, distinct pending recording and pagination");
 }
}
'''.replace('/*FORMATTER*/', formatter))

    def test_credits_preserve_library_back_history_and_reopen_only_when_needed(self):
        from csharp_harness import execute
        from test_connection_dialog_completion import method
        path = APP / 'Runtime/Connectivity/ConnectWizard.DataCredits.cs'
        show_list = method(path, 'public void ShowDataCredits(')
        show_detail = method(path, 'public bool ShowRecordingCredit(')
        execute(r'''
using System;
using System.Collections.Generic;
class Credit {public string id="pandaset";}
class Catalogue {public Credit[] recordings=new[]{new Credit()};}
class Wizard {
 public bool Visible=true,menuClosing,openingLocal,NarrativeSuppressed;
 public string Page="home";public int Reopens,Cancelled,creditPage;Credit selectedCredit;
 Stack<string> navigation=new Stack<string>();
 Catalogue LoadDataCredits()=>new Catalogue();
 public void Show(string target){if(target!=Page)navigation.Push(Page);Page=target;}
 public void Back(){Page=navigation.Count>0?navigation.Pop():"home";}
 void SetNarrativeSuppressed(bool value){NarrativeSuppressed=value;}
 void CancelOpening(){if(openingLocal){Cancelled++;openingLocal=false;}}
 void Reopen(){Reopens++;navigation.Clear();Page="home";Visible=true;menuClosing=false;NarrativeSuppressed=false;}
 /*LIST*/
 /*DETAIL*/
}
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  var library=new Wizard{NarrativeSuppressed=true};library.Show("local-library");library.ShowDataCredits();
  Need(library.Reopens==0&&!library.NarrativeSuppressed,"Visible library must preserve its navigation and reveal credits");
  library.Show("data-credit");library.Back();Need(library.Page=="data-credits","Notice Back returns to credit list");
  library.Back();Need(library.Page=="local-library","Credit-list Back must return to Library");
  library.Back();Need(library.Page=="home","Original home history remains intact");
  foreach(var wizard in new[]{new Wizard{Visible=false},new Wizard{menuClosing=true},new Wizard{openingLocal=true}}){
   bool wasOpening=wizard.openingLocal;wizard.Show("local-library");wizard.ShowDataCredits();
   Need(wizard.Reopens==1&&wizard.Visible&&!wizard.menuClosing,"Closed/closing/opening lifecycle reopens exactly once");
   Need(!wizard.openingLocal&&wizard.Cancelled==(wasOpening?1:0),"Pending local opening is cancelled");
   wizard.Back();Need(wizard.Page=="home","External credit entry has clean home Back destination");
  }
  var direct=new Wizard();direct.Show("local-library");Need(direct.ShowRecordingCredit("pandaset"),"Known external direct credit");
  Need(direct.Reopens==1&&direct.Page=="data-credit","Direct-recording route retains original clean reopen semantics");
  direct.Back();Need(direct.Page=="home","External direct credit returns to home");
  var unknown=new Wizard{Visible=false};Need(!unknown.ShowRecordingCredit("missing")&&unknown.Reopens==0,"Unknown external credit must not alter menu lifecycle");
  Console.WriteLine("PASS actual credits entry: Library Back history, lifecycle reopening and external direct routes");
 }
}
'''.replace('/*LIST*/', show_list).replace('/*DETAIL*/', show_detail))

    @unittest.skipUnless((STREAMING / "data-notices.json").is_file(), "Private recording notices are generated during APK materialization")
    def test_all_six_runtime_credits_preserve_original_notice_and_rights(self):
        runtime = json.loads((APP / 'Resources/RerunXR/Examples/DataCredits.json').read_text())
        packaged = json.loads((STREAMING / 'data-notices.json').read_text())
        ledger = json.loads((ROOT / 'preparation/selection-six/rights.json').read_text())
        credits = {item['id']: item for item in runtime['recordings']}
        self.assertEqual(runtime['schema'], 1)
        self.assertEqual(set(credits), set(ledger['recordings']))
        self.assertEqual(len(credits), 6)
        for packaged_item in packaged['recordings']:
            credit = credits[packaged_item['id']]
            notice = json.loads((STREAMING / packaged_item['original_notice_files'][0]).read_text())
            self.assertEqual(credit['original_notice_text'], notice.get('original_publisher_notice', ''), credit['id'])
            self.assertEqual(credit['changes'], packaged_item['changes'], credit['id'])
            self.assertEqual(credit['rights'], ledger['recordings'][credit['id']], credit['id'])
            for key in ('creator', 'source_url', 'license', 'license_url'):
                if key in notice:
                    self.assertEqual(credit[key], notice[key], (credit['id'], key))
            self.assertIsInstance(credit['original_notice_text'], str)
        self.assertTrue(credits['go2-moving']['rights']['distribution_cleared'])
        self.assertIn('Apache-2.0', credits['go2-moving']['license'])
        self.assertIn('Copyright 2025 Dimensional Inc.', credits['go2-moving']['original_notice_text'])
        self.assertFalse(credits['mast3r-slam']['rights']['distribution_cleared'])
        nuscenes = credits['nuscenes']['original_notice_text']
        for section in ('Terms of Use', 'Privacy', 'No endorsement', 'No association', 'Miscellaneous'):
            self.assertIn(section, nuscenes)
        assets = {item['id']: item for item in runtime['assets']}
        self.assertEqual(set(assets), {item['id'] for item in ledger['assets']})
        self.assertEqual(len(assets), 6)
        for asset_grant in ledger['assets']:
            asset = assets[asset_grant['id']]
            self.assertEqual(asset['rights'], asset_grant)
            notice = json.loads((STREAMING / asset['original_notice_files'][0]).read_text())
            self.assertEqual(asset['original_notice_text'], notice['original_publisher_notice'])
            self.assertEqual(asset['source_sha256'], asset_grant['source_sha256'])
            for ident in asset_grant['recording_ids']:
                self.assertIn(asset, credits[ident]['asset_credits'])

    def test_production_pagination_preserves_full_unicode_notice_and_bounds(self):
        from csharp_harness import execute
        source = (APP / 'Runtime/Connectivity/DataCreditsDocument.cs').read_text()
        execute(source + r'''
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Main(){
  var text="Creator: AIST\n\n许可 e\u0301 🧠\n"+new string('x',400)+"\nOriginal notice\n"+new string('条',900);
  var pages=RerunXR.Presentation.Connectivity.DataCreditsText.Split(text,page=>page.Length<=73);
  Need(string.Concat(pages)==text,"Entire notice, whitespace and Unicode must be preserved");
  Need(pages.Count>10,"Long unbroken notices must paginate");
  foreach(var page in pages){
   Need(page.Length>0&&page.Length<=73,"Measured page capacity");
   Need(!char.IsLowSurrogate(page[0])&&!char.IsHighSurrogate(page[page.Length-1]),"Unicode surrogate boundary");
   Need(page[0]!='\u0301',"Combining mark must stay attached");
  }
  Need(RerunXR.Presentation.Connectivity.DataCreditsText.Split("",_=>true).Count==1,"Empty document remains accessible");
  bool rejected=false;try{RerunXR.Presentation.Connectivity.DataCreditsText.Split("x",_=>false);}catch(InvalidOperationException){rejected=true;}
  Need(rejected,"Impossible layout must fail rather than drop text or hang");
  foreach(var url in new[]{"https://example.org/data","http://example.org/license"})Need(RerunXR.Presentation.Connectivity.DataCreditsText.WebLink(url),"Web source link");
  foreach(var url in new[]{"file:///private/data","javascript:alert(1)","/relative",null,""})Need(!RerunXR.Presentation.Connectivity.DataCreditsText.WebLink(url),"Only HTTP(S) external links");
  Console.WriteLine("PASS exact full-notice pagination, measured bounds, Unicode and source-link schemes");
 }
}
''')


class DataCreditsCodecTests(unittest.TestCase):
    def test_production_loader_uses_existing_json_codec_and_preserves_nested_credits(self):
        import subprocess
        import tempfile
        from test_connection_dialog_completion import method
        loader = method(APP / 'Runtime/Connectivity/ConnectWizard.DataCredits.cs', 'DataCreditsCatalogue LoadDataCredits(')
        document = (APP / 'Runtime/Connectivity/DataCreditsDocument.cs').read_text()
        harness = r'''
class TextAsset {public string text;public TextAsset(string value){text=value;}}
static class Resources {
 public static TextAsset Asset;public static int Loads;
 public static T Load<T>(string name)where T:class{if(name!="RerunXR/Examples/DataCredits")throw new Exception("Resource identity changed");Loads++;return Asset as T;}
}
static class JsonUtility {public static T FromJson<T>(string text){throw new Exception("Recursive Unity serialization codec must not be called");}}
namespace RerunXR.Presentation.Connectivity {
public partial class ConnectWizard {
 const string DataCreditsResource="RerunXR/Examples/DataCredits";DataCreditsCatalogue dataCredits;
 /*LOADER*/
 public DataCreditsCatalogue Read()=>LoadDataCredits();
}}
class Program {
 static void Need(bool value,string message){if(!value)throw new Exception(message);}
 static void Credit(Newtonsoft.Json.Linq.JObject expected,RerunXR.Presentation.Connectivity.DataRecordingCredit actual){
  Need(actual!=null,"Credit disappeared");
  foreach(var field in new[]{"id","title","creator","source_url","license","license_url","changes","original_notice_text","source_sha256"})
   Need((string)typeof(RerunXR.Presentation.Connectivity.DataRecordingCredit).GetField(field).GetValue(actual)==(string)expected[field],"Credit field changed: "+field);
  var rights=expected["rights"] as Newtonsoft.Json.Linq.JObject;
  Need((rights==null)==(actual.rights==null),"Rights presence changed");
  if(rights!=null)Need(actual.rights.distribution_cleared==((bool?)rights["distribution_cleared"]??false),"Distribution rights changed");
  var children=expected["asset_credits"] as Newtonsoft.Json.Linq.JArray;
  Need((children?.Count??0)==(actual.asset_credits?.Length??0),"Nested asset count changed");
  if(children!=null)for(int i=0;i<children.Count;i++)Credit((Newtonsoft.Json.Linq.JObject)children[i],actual.asset_credits[i]);
 }
 static void Check(string json){
  var expected=Newtonsoft.Json.Linq.JObject.Parse(json);Resources.Asset=new TextAsset(json);Resources.Loads=0;
  var owner=new RerunXR.Presentation.Connectivity.ConnectWizard();var actual=owner.Read();
  Need(actual!=null&&actual.schema==1,"Valid catalogue unavailable");
  var rows=(Newtonsoft.Json.Linq.JArray)expected["recordings"];Need(actual.recordings.Length==rows.Count,"Recording count changed");
  for(int i=0;i<rows.Count;i++)Credit((Newtonsoft.Json.Linq.JObject)rows[i],actual.recordings[i]);
  Resources.Asset=new TextAsset("{}");Need(ReferenceEquals(owner.Read(),actual)&&Resources.Loads==1,"Catalogue cache changed");
 }
 static void Main(string[] args){
  var node=new Newtonsoft.Json.Linq.JObject{["id"]="nested-model",["creator"]="Creator",["license"]="CC0-1.0",["original_notice_text"]=string.Concat("Original notice",(char)13,(char)10,"许可 — exact"),["rights"]=new Newtonsoft.Json.Linq.JObject{["distribution_cleared"]=true}};
  for(int i=0;i<12;i++)node=new Newtonsoft.Json.Linq.JObject{["id"]="recording-"+i,["original_notice_text"]=string.Concat("Preserve line one",(char)10,"Line two"),["rights"]=new Newtonsoft.Json.Linq.JObject{["distribution_cleared"]=false},["asset_credits"]=new Newtonsoft.Json.Linq.JArray(node)};
  Check(new Newtonsoft.Json.Linq.JObject{["schema"]=1,["recordings"]=new Newtonsoft.Json.Linq.JArray(node)}.ToString());
  foreach(var path in args)Check(System.IO.File.ReadAllText(path));
  foreach(var invalid in new[]{"null","{}",new Newtonsoft.Json.Linq.JObject{["schema"]=2,["recordings"]=new Newtonsoft.Json.Linq.JArray()}.ToString(),new Newtonsoft.Json.Linq.JObject{["schema"]=1,["recordings"]=Newtonsoft.Json.Linq.JValue.CreateNull()}.ToString()}){Resources.Asset=new TextAsset(invalid);Need(new RerunXR.Presentation.Connectivity.ConnectWizard().Read()==null,"Unsupported/missing catalogue admitted");}
  Resources.Asset=null;Need(new RerunXR.Presentation.Connectivity.ConnectWizard().Read()==null,"Missing resource admitted");
  Console.WriteLine("PASS actual credits loader: cached metadata, exact nested grants/notices/Unicode, twelve asset levels and no Unity codec");
 }
}
'''
        source = 'using System;using Newtonsoft.Json;' + chr(10) + document + harness.replace('/*LOADER*/', loader)
        with tempfile.TemporaryDirectory(prefix='rerun-xr-credit-codec-') as directory:
            folder=Path(directory)
            (folder/'Program.cs').write_text(source)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            (folder/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /></ItemGroup></Project>')
            catalogue=APP/'Resources/RerunXR/Examples/DataCredits.json'
            args=[str(catalogue)] if catalogue.is_file() else []
            result=subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),'--artifacts-path',str(folder/'artifacts'),'--',*args],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)


if __name__ == '__main__':
    unittest.main()
