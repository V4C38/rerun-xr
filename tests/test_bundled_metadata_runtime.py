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
public struct Bounds {public Bounds(Vector3 c,Vector3 s){} }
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
class Program {static void Main(string[] args){
 foreach(var path in args){
 var actual=File.ReadAllText(path);Resources.Text=actual;
 if(new Presenter().BundledRecordings.Count!=6)throw new Exception("actual catalogue failed admission");
 foreach(var field in new[]{"spatial_fit","runtime_qualification","presentation_profile"}){
  foreach(bool explicitNull in new[]{false,true}){
   var root=JObject.Parse(actual);foreach(JObject entry in root["recordings"]){if(explicitNull)entry[field]=JValue.CreateNull();else entry.Remove(field);entry["initial_cursor"]=JValue.CreateNull();}
   Resources.Text=root.ToString();if(new Presenter().BundledRecordings.Count!=6)throw new Exception("optional null/missing rejected");
  }
  foreach(JToken bad in new JToken[]{new JValue("bad"),new JValue(1),new JArray()}){
   var root=JObject.Parse(actual);root["recordings"][0][field]=bad;Resources.Text=root.ToString();
   try{_ =new Presenter().BundledRecordings;throw new Exception("invalid optional object admitted");}catch(InvalidDataException){}
  }
 }
 Console.WriteLine("PASS production catalogue "+Path.GetFileName(path)+": six entries, missing/null metadata and invalid optional object rejection");
 }
}}
'''
            harness=harness.replace('/*INFO*/',info).replace('/*GETTER*/',getter).replace('/*OPTIONAL*/',optional).replace('/*HASH*/',hash_method)
            (folder/'Program.cs').write_text(harness)
            project=ROOT/'clients/dotnet/RerunXRClient/RerunXRClient.csproj'
            profile=RUNTIME/'RecordingPresentationProfile.cs'
            (folder/'Harness.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="{project}" /><Compile Include="{profile}" /></ItemGroup></Project>')
            result=subprocess.run(['dotnet','run','--project',str(folder/'Harness.csproj'),'--artifacts-path',str(folder/'artifacts'),'--',*[str(path) for path in catalogues]],capture_output=True,text=True,timeout=120)
            self.assertEqual(result.returncode,0,result.stdout+result.stderr)
            print(result.stdout)
