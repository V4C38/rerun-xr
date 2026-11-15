"""Run the production catalogue getter on tracked fixtures and materialized metadata."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from test_connection_dialog_completion import method, ROOT, RUNTIME

class BundledMetadataRuntimeTests(unittest.TestCase):
    def test_actual_catalogue_null_and_invalid_optional_objects(self):
        path=RUNTIME/'WorkspacePresenter.BundledExamples.cs'
        source=path.read_text()
        info=source[source.index('    public sealed class BundledRecordingInfo'):source.index('    public sealed partial class WorkspacePresenter')]
        getter=method(path,'public IReadOnlyList<BundledRecordingInfo> BundledRecordings')
        optional=method(path,'static JObject OptionalExampleObject(')
        configure=method(RUNTIME/'ReplayWorkspacePanels.cs','public void ConfigureSourceAdmissionDefaults(')
        admit=method(RUNTIME/'ReplayWorkspacePanels.cs','void AdmitSourceDefaults(')
        hash_method='static bool ExampleHash(string value)=>value!=null&&value.Length==64&&value.All(c=>c>=\'0\'&&c<=\'9\'||c>=\'a\'&&c<=\'f\');'
        catalogue=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json'
        with tempfile.TemporaryDirectory(prefix='rerun-xr-catalogue-') as directory:
            folder=Path(directory)
            canonical=json.loads((ROOT/'preparation/selection-six/catalogue.json').read_text())
            fixture={"schema":1,"recordings":[{
                "id":entry["id"],"archive_file":entry["id"]+".rxba.zst",
                "archive_sha256":"a"*64,"manifest_sha256":"b"*64,
                "archive_bytes":1,"unpacked_bytes":1,"spatial_fit":None,
                "runtime_qualification":None,"initial_cursor":None,
            } for entry in canonical["recordings"]]}
            fixture_path=folder/'null-metadata-fixture.json'
            fixture_path.write_text(json.dumps(fixture))
            catalogues=[fixture_path]
            if catalogue.is_file():catalogues.append(catalogue)
            harness=r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json.Linq;using RerunXR.Presentation;
public struct Vector3 { public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public float sqrMagnitude=>x*x+y*y+z*z;public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator -(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);public static Vector3 operator /(Vector3 a,float b)=>new(a.x/b,a.y/b,a.z/b); }
public struct Bounds {public Vector3 center,size;public Bounds(Vector3 c,Vector3 s){center=c;size=s;} }
class SourceFloorFit {public static SourceFloorFit Read(JToken t,string source)=>null;}
class TextAsset {public string text;public byte[] bytes=>System.Text.Encoding.UTF8.GetBytes(text);}
static class Resources {public static string Text;public static T Load<T>(string path) where T:class=>new TextAsset{text=Text} as T;}
/*INFO*/
class Presenter {
 IReadOnlyList<BundledRecordingInfo> bundledRecordings;bool retireObsoleteBundledContent;
 static HashSet<string> LocalPackageFeatures()=>new HashSet<string>(JObject.Parse(Resources.Text)["recordings"].SelectMany(e=>e["required_features"]??new JArray()).Select(e=>(string)e));
 /*GETTER*/
 /*OPTIONAL*/
 /*HASH*/
}
class Admission {
 class Row {public string Path;public uint Id;}
 readonly List<Row> source=new();readonly HashSet<string> pendingSourceDefaults=new(StringComparer.Ordinal);readonly HashSet<uint> hiddenSources=new();
 /*CONFIGURE*/
 /*ADMIT*/
 public static void Check(){
  var a=new Admission();a.ConfigureSourceAdmissionDefaults(new[]{"/world/prior_map"});a.AdmitSourceDefaults();
  a.source.Add(new Row{Id=10,Path="/world/prior_map"});a.source.Add(new Row{Id=11,Path="/world/instantaneous_lidar"});a.AdmitSourceDefaults();
  if(!a.hiddenSources.SetEquals(new uint[]{10}))throw new Exception("initial prior default did not precede source visibility or hid live LiDAR");
  a.hiddenSources.Remove(10);a.AdmitSourceDefaults();if(a.hiddenSources.Count!=0)throw new Exception("ordinary scene refresh overwrote user enable choice");
  a.ConfigureSourceAdmissionDefaults(new[]{"/world/prior_map"});a.source.Clear();a.hiddenSources.Clear();a.AdmitSourceDefaults();
  a.source.Add(new Row{Id=20,Path="/world/prior_map"});a.AdmitSourceDefaults();if(!a.hiddenSources.SetEquals(new uint[]{20}))throw new Exception("second load did not restore default off after previous enable");
 }
}
class Program {static void Main(string[] args){
 Admission.Check();
 var source=new string('a',64);var authored=new JObject{["schema"]=1,["source_sha256"]=source,["initial_content_multiplier"]=4,["source_floor_plane"]=new JObject{["coordinate_frame"]="recorded_root",["normal"]=new JArray(0,0,1),["height"]=-.1}};
 authored["default_hidden_paths"]=new JArray("/world/prior_map");
 var profile=RecordingPresentationProfile.Read(authored,source);if(profile.DefaultHiddenPaths.Count!=1||profile.DefaultHiddenPaths[0]!="/world/prior_map")throw new Exception("source default paths missing");
 foreach(var badPaths in new JToken[]{new JValue("bad"),new JArray("relative"),new JArray("/world/prior_map","/world/prior_map"),new JArray(JValue.CreateNull())}){var invalid=(JObject)authored.DeepClone();invalid["default_hidden_paths"]=badPaths;try{_ =RecordingPresentationProfile.Read(invalid,source);throw new Exception("invalid initial hidden path admitted");}catch(InvalidDataException){}}if(profile.InitialContentMultiplier!=4||profile.SourceFloorPlane?.NormalZ!=1||Math.Abs(profile.SourceFloorPlane.Height+.1f)>1e-7)throw new Exception("source-bound authored floor profile not admitted");
 foreach(var badFloor in new JToken[]{new JObject{["coordinate_frame"]="world",["normal"]=new JArray(0,0,1),["height"]=-.1},new JObject{["coordinate_frame"]="recorded_root",["normal"]=new JArray(0,0,0),["height"]=-.1},new JObject{["coordinate_frame"]="recorded_root",["normal"]=new JArray(0,0,1),["height"]=double.PositiveInfinity}}){
  var invalid=(JObject)authored.DeepClone();invalid["source_floor_plane"]=badFloor;
  try{_ =RecordingPresentationProfile.Read(invalid,source);throw new Exception("invalid authored floor admitted");}catch(InvalidDataException){}
 }
 try{_ =RecordingPresentationProfile.Read(authored,new string('b',64));throw new Exception("floor profile from another source admitted");}catch(InvalidDataException){}

 foreach(var path in args){
 var actual=File.ReadAllText(path);Resources.Text=actual;
 if(new Presenter().BundledRecordings.Count!=6)throw new Exception("actual catalogue failed admission");
 foreach(var field in new[]{"spatial_fit","initial_fit","runtime_qualification","presentation_profile"}){
  foreach(bool explicitNull in new[]{false,true}){
   var root=JObject.Parse(actual);foreach(JObject entry in root["recordings"]){if(explicitNull)entry[field]=JValue.CreateNull();else entry.Remove(field);entry["initial_cursor"]=JValue.CreateNull();}
   Resources.Text=root.ToString();if(new Presenter().BundledRecordings.Count!=6)throw new Exception("optional null/missing rejected");
  }
  foreach(JToken bad in new JToken[]{new JValue("bad"),new JValue(1),new JArray()}){
   var root=JObject.Parse(actual);root["recordings"][0][field]=bad;Resources.Text=root.ToString();
   try{_ =new Presenter().BundledRecordings;throw new Exception("invalid optional object admitted");}catch(InvalidDataException){}
  }
 }
 var initialRoot=JObject.Parse(actual);var first=(JObject)initialRoot["recordings"][0];first["source_sha256"]=source;first["spatial_fit"]=JValue.CreateNull();first["presentation_profile"]=JValue.CreateNull();first["runtime_qualification"]=JValue.CreateNull();
 first["initial_fit"]=new JObject{["schema"]=1,["source_sha256"]=source,["coordinate_frame"]="recording_root",["bounds_min"]=new JArray(-11.475,3.675,-.575),["bounds_max"]=new JArray(5.525,27.475,1.275)};
 Resources.Text=initialRoot.ToString();var fit=new Presenter().BundledRecordings[0].InitialSpatialFit;if(!fit.HasValue||Math.Abs(fit.Value.size.y-23.8f)>1e-5)throw new Exception("source-bound unfiltered initial fit not admitted independently of full recording union");
 first["initial_fit"]["source_sha256"]=new string('b',64);Resources.Text=initialRoot.ToString();try{_=new Presenter().BundledRecordings;throw new Exception("initial fit from other source admitted");}catch(InvalidDataException){}
 Console.WriteLine("PASS production catalogue "+Path.GetFileName(path)+": six entries, missing/null metadata and invalid optional object rejection");
 }
}}
'''
            harness=harness.replace('/*INFO*/',info).replace('/*GETTER*/',getter).replace('/*OPTIONAL*/',optional).replace('/*HASH*/',hash_method).replace('/*CONFIGURE*/',configure).replace('/*ADMIT*/',admit)
            (folder/'Program.cs').write_text(harness)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            profile=RUNTIME/'RecordingPresentationProfile.cs'
            (folder/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /><Compile Include="{profile}" /></ItemGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),'--artifacts-path',str(folder/'artifacts'),'--',*[str(path) for path in catalogues]],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)
