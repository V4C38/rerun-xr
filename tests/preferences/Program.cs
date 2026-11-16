using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static void Need(bool condition,string message){if(!condition)throw new Exception(message);}
static void Reject(Action action){try{action();throw new Exception("Invalid setting accepted");}catch(ArgumentException){}}
var store=new MemoryStore();var settings=new WorkspacePreferences(store);
Need(settings.ApplicationCount==0&&store.Flushes==0,"Empty settings wrote defaults");
settings.SaveMapScale("application-A",.25f);settings.SavePlaybackSpeed("application-A",2);settings.SavePanelOffset("application-A","camera/front",new SavedPanelOffset(.4f,-.2f));
settings.SaveMapScale("application-B",.75f);settings.SavePanelOffset("application-B","camera/front",new SavedPanelOffset(-.4f,.3f));
settings=new WorkspacePreferences(store);Need(settings.TryMapScale("application-A",out var scale)&&scale==.25f,"Scale failed reopen");Need(settings.TryMapScale("application-B",out scale)&&scale==.75f,"App isolation failed");Need(settings.TryPanelOffset("application-A","camera/front",out var offset)&&offset.X==.4f&&offset.Y==-.2f,"Panel failed reopen");Need(settings.TryPlaybackSpeed("application-A",out var speed)&&speed==2,"Playback preference failed");
settings.SavePanelOffset("free","window",new SavedPanelOffset(.7f,-.3f,1.2f,1.6f));
settings=new WorkspacePreferences(store);Need(settings.TryPanelOffset("free","window",out var free)&&free.FreePlacement&&free.Z==1.2f&&free.Scale==1.6f,"Free3D panel placement/scale did not reopen");
Need(settings.TryPanelOffset("application-A","camera/front",out var legacy)&&!legacy.FreePlacement&&legacy.Z==0&&legacy.Scale==1,"Old panel offset migration changed");
Reject(()=>new SavedPanelOffset(0,0,float.NaN,1));Reject(()=>new SavedPanelOffset(0,0,0,float.PositiveInfinity));
var bounded=new SavedPanelOffset(99,-99,99,99);Need(bounded.X==99&&bounded.Y== -99&&bounded.Z==99&&bounded.Scale==3,"Free placement safety bounds failed");
settings.SavePanelOffset("free","far",new SavedPanelOffset(6,-5,8,1));settings=new WorkspacePreferences(store);Need(settings.TryPanelOffset("free","far",out var far)&&far.X==6&&far.Y==-5&&far.Z==8,"Room placement was truncated on reload");
settings.ResetApplication("free");
Need(!string.Join("",store.Data.Values).Contains("application-A")&&!string.Join("",store.Data.Values).Contains("camera/front"),"Raw source/application identity persisted");
foreach(var bad in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity,0,-1})Reject(()=>settings.SaveMapScale("A",bad));
foreach(var positive in new[]{float.Epsilon,1001f,float.MaxValue}){settings.SaveMapScale("extreme",positive);settings=new WorkspacePreferences(store);Need(settings.TryMapScale("extreme",out scale)&&scale==positive,"Positive finite scale did not round-trip");}
foreach(var bad in new[]{float.NaN,float.PositiveInfinity,0,-1,17})Reject(()=>settings.SavePlaybackSpeed("A",bad));
Reject(()=>new SavedPanelOffset(float.NaN,0));Reject(()=>new SavedPanelOffset(0,float.PositiveInfinity));offset=new SavedPanelOffset(99,-99);Need(offset.X==1.1f&&offset.Y==-.5f,"Panel safety limits failed");
for(int i=0;i<20;i++)settings.SaveMapScale("eviction-"+i,.3f);Need(settings.ApplicationCount==16&&!settings.TryMapScale("eviction-0",out _),"Application bound/LRU failed");
for(int i=0;i<140;i++)settings.SavePanelOffset("last","panel-"+i,new SavedPanelOffset(.1f,.2f));Need(settings.PanelCount<=16+128&&!settings.TryPanelOffset("last","panel-0",out _),"Panel bound/LRU failed");Need(settings.TryPanelOffset("last","panel-139",out _),"Newest panel evicted");
settings.ResetApplication("last");settings=new WorkspacePreferences(store);Need(!settings.TryPanelOffset("last","panel-139",out _)&&!settings.CanMigrateLegacy("last"),"Reset resurrected legacy panel");
for(int i=0;i<270;i++)settings.ResetApplication("reset-"+i);settings=new WorkspacePreferences(store);Need(!settings.CanMigrateLegacy("arbitrary-old-app"),"Bounded tombstones resurrect legacy state");
for(int i=0;i<12;i++)settings.RememberHost("http://host-"+i+".example:80/");Need(settings.RecentHosts.Length==8&&settings.RecentHosts[0]=="http://host-11.example/","Recent bound or normalization failed");
foreach(var bad in new[]{"https://user:secret@example.com/","https://example.com/?token=secret","https://example.com/#secret","https://example.com/ws","file:///secret","https://example.com/%2Fsecret"})Reject(()=>settings.RememberHost(bad));
settings.RememberHost("http://EXAMPLE.com:80/");Need(settings.RecentHosts[0]=="http://example.com/","Canonical recent origin failed");settings.RememberHost("http://[::1]:8888/");Need(settings.RecentHosts[0]=="http://[::1]:8888/","IPv6 host failed");
settings.ForgetHost("http://example.com/");settings=new WorkspacePreferences(store);Need(!settings.RecentHosts.Contains("http://example.com/"),"Forgotten host resurrected");
settings.RememberHost("https://legacy.example:9880/");settings=new WorkspacePreferences(store);Need(settings.RecentHosts[0]=="http://legacy.example:9880/","Legacy HTTPS host did not migrate to HTTP");
settings.ForgetHosts();settings=new WorkspacePreferences(store);Need(settings.RecentHosts.Length==0,"Forget recent hosts failed");
settings.ResetPresentation();settings=new WorkspacePreferences(store);Need(settings.ApplicationCount==0&&!settings.CanMigrateLegacy("old"),"Presentation reset resurrected legacy state");
var valid=new MemoryStore();var journal=new WorkspacePreferences(valid);journal.SaveMapScale("recover",.2f);journal.SaveMapScale("recover",.4f);var newest=valid.Data.OrderByDescending(p=>JObject.Parse(JObject.Parse(p.Value)["payload"]!.Value<string>()!)["revision"]!.Value<ulong>()).First().Key;valid.Data[newest]="damaged";var recovered=new WorkspacePreferences(valid);Need(recovered.TryMapScale("recover",out scale)&&scale==.2f&&recovered.Diagnostic!=null,"Backup recovery failed");
valid.Data.Clear();valid.Data["rerunxr.settings.v1.a"]=new string('x',WorkspacePreferences.MaxBytes+1);Need(new WorkspacePreferences(valid).ApplicationCount==0,"Oversized journal admitted");
string Envelope(JObject payload){string text=payload.ToString(Newtonsoft.Json.Formatting.None);return new JObject{{"payload",text},{"sha256",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant()}}.ToString(Newtonsoft.Json.Formatting.None);}
JObject Data()=>new(){{"schema",1},{"revision",1},{"applications",new JArray()},{"recent_hosts",new JArray()},{"legacy_disabled",false},{"legacy_blocked",new JArray()}};
var maximum=Data();var apps=(JArray)maximum["applications"]!;for(int a=0;a<16;a++){var panels=new JArray();for(int p=0;p<128;p++)panels.Add(new JObject{{"id",WorkspacePreferences.Identity("panel"+p)},{"x",.1},{"y",.2}});apps.Add(new JObject{{"id",WorkspacePreferences.Identity("app"+a)},{"map_scale",.5},{"playback_speed",1},{"panels",panels}});}
valid.Data.Clear();valid.Data["rerunxr.settings.v1.a"]=Envelope(maximum);Need(Encoding.UTF8.GetByteCount(valid.Data.Values.Single())<=WorkspacePreferences.MaxBytes,"Declared maximum exceeds encoded bound");var loaded=new WorkspacePreferences(valid);Need(loaded.ApplicationCount==16&&loaded.PanelCount==2048,"Maximum bounded journal failed");
((JArray)maximum["applications"]!).Add(((JArray)maximum["applications"]!)[0]!.DeepClone());valid.Data["rerunxr.settings.v1.a"]=Envelope(maximum);Need(new WorkspacePreferences(valid).ApplicationCount==0,"Overcount journal admitted");
foreach(var corrupt in new[]{"{\"payload\":\"x\",\"payload\":\"y\",\"sha256\":\"z\"}",Envelope(Data())+"{}"}){valid.Data["rerunxr.settings.v1.a"]=corrupt;Need(new WorkspacePreferences(valid).ApplicationCount==0&&new WorkspacePreferences(valid).Diagnostic!=null,"Malformed/trailing journal accepted");}
var badHost=Data();badHost["recent_hosts"]=new JArray("https://user:credential@example.com/");valid.Data["rerunxr.settings.v1.a"]=Envelope(badHost);Need(new WorkspacePreferences(valid).RecentHosts.Length==0,"Credential origin loaded");
var blocked=new MemoryStore{Fail=true};var fallback=new WorkspacePreferences(blocked);fallback.SaveMapScale("offline",.5f);Need(fallback.TryMapScale("offline",out scale)&&scale==.5f&&fallback.Diagnostic!=null,"Storage failure broke current settings");
var migrationStore=new LegacyStore();var legacyPrefix="rerunxr.app."+WorkspacePreferences.Identity("legacy-app")+".";migrationStore.Floats[legacyPrefix+"mapScale"]=.6f;migrationStore.Floats[legacyPrefix+"playbackSpeed"]=2;
var presentation=new PresentationPreferences(migrationStore,"legacy-app");Need(presentation.MapScale(.3f)==.6f&&presentation.PlaybackSpeed()==2,"Legacy scalar migration failed");Need(migrationStore.Preferences.TryMapScale("legacy-app",out scale)&&scale==.6f,"Migrated value not journaled");migrationStore.Preferences.ResetApplication("legacy-app");Need(presentation.MapScale(.3f)==.3f&&presentation.PlaybackSpeed()==1,"Reset reimported legacy scalar");presentation.SaveMapScale(3);Need(presentation.MapScale(.3f)==3&&presentation.MapScale(.3f,.2f,2)==3,"Saved content scale was clamped");
var authored=new JObject{{"view_id",1},{"source_uuid","12345678-1234-1234-1234-123456789abc"},{"name","Camera"}};string authoredKey=PanelPreferenceIdentity.ForView(authored);authored["view_id"]=99;authored["name"]="Renamed camera";authored["store_id"]="new-store";Need(PanelPreferenceIdentity.ForView(authored)==authoredKey,"Original authored UUID did not survive store/id/name changes");authored["source_uuid"]="other-source-view";Need(PanelPreferenceIdentity.ForView(authored)!=authoredKey,"Distinct source views shared placement");
var automatic=new JObject{{"view_id",3},{"class","Spatial2D"},{"name","Front camera"},{"space_origin","/camera"},{"filter",new JArray("/camera/**")}};string autoKey=PanelPreferenceIdentity.ForView(automatic);automatic["view_id"]=500;automatic["view_from_root"]=new JArray(9,8,7);automatic["entity_idx"]=new JArray(45,46);Need(PanelPreferenceIdentity.ForView(automatic)==autoKey,"Automatic panel identity changed with source IDs/transform");automatic["filter"]=new JArray("/different/**");Need(PanelPreferenceIdentity.ForView(automatic)!=autoKey,"Different automatic source memberships shared placement");
Console.WriteLine("{\"result\":\"passed\",\"application_bound\":16,\"panel_bound_per_app\":128,\"loaded_max_panels\":2048,\"recent_hosts\":8,\"credential_rejection\":true,\"backup_recovery\":true,\"legacy_reset_tombstones\":true,\"io_failure_nonfatal\":true}");
sealed class MemoryStore:IWorkspacePreferenceStore
{
 public readonly Dictionary<string,string> Data=new();public int Flushes;public bool Fail;
 public string? Read(string key)=>Data.TryGetValue(key,out var value)?value:null;
 public void Write(string key,string value){if(Fail)throw new IOException("Read-only device storage");Data[key]=value;}
 public void Flush(){Flushes++;}
}

sealed class LegacyStore:IPresentationPreferenceStore,IWorkspacePreferenceProvider
{
 public readonly Dictionary<string,float> Floats=new();public WorkspacePreferences Preferences{get;}=new WorkspacePreferences(new MemoryStore());
 public float GetFloat(string key,float fallback)=>Floats.TryGetValue(key,out var value)?value:fallback;
 public void SetFloat(string key,float value)=>Floats[key]=value;
}
