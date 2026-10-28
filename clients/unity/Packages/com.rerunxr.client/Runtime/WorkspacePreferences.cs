#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public interface IWorkspacePreferenceStore
    {
        string? Read(string key);
        void Write(string key,string value);
        void Flush();
    }
    public readonly struct SavedPanelOffset
    {
        public readonly float X,Y,Z,Scale;
        public readonly bool FreePlacement;
        public SavedPanelOffset(float x,float y)
        {
            if(!Finite(x)||!Finite(y))throw new ArgumentOutOfRangeException(nameof(x));
            X=Math.Max(-1.1f,Math.Min(1.1f,x));Y=Math.Max(-.5f,Math.Min(.5f,y));Z=0;Scale=1;FreePlacement=false;
        }
        public SavedPanelOffset(float x,float y,float z,float scale)
        {
            if(!Finite(x)||!Finite(y)||!Finite(z)||!Finite(scale)||scale<=0)throw new ArgumentOutOfRangeException(nameof(x));
            X=x;Y=y;Z=z;Scale=Math.Max(.15f,Math.Min(3,scale));FreePlacement=true;
        }
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
    }
    /// <summary>Bounded presentation-only journal. No world positions, tokens, PINs or source URLs.</summary>
    public sealed class WorkspacePreferences
    {
        public const int MaxApplications=16,MaxPanelsPerApplication=128,MaxRecentHosts=8,MaxBytes=512*1024;
        const string SlotA="rerunxr.settings.v1.a",SlotB="rerunxr.settings.v1.b";
        sealed class App
        {
            internal string Id="";internal float? Scale,Speed,LayoutYaw;
            internal readonly List<(string Id,SavedPanelOffset Offset)> Panels=new List<(string,SavedPanelOffset)>();
        }
        readonly IWorkspacePreferenceStore store;
        readonly List<App> apps=new List<App>();readonly List<string> hosts=new List<string>();
        ulong revision;bool nextA=true;bool legacyDisabled;readonly HashSet<string> legacyBlocked=new HashSet<string>();
        public string? Diagnostic {get;private set;}
        public int ApplicationCount=>apps.Count;
        public int PanelCount=>apps.Sum(a=>a.Panels.Count);
        public string[] RecentHosts=>hosts.ToArray();
        public WorkspacePreferences(IWorkspacePreferenceStore store)
        {
            this.store=store??throw new ArgumentNullException(nameof(store));
            var a=Load(Read(SlotA));var b=Load(Read(SlotB));
            var chosen=a!=null&&(b==null||a.Value.Revision>=b.Value.Revision)?a:b;
            if(chosen.HasValue){revision=chosen.Value.Revision;apps.AddRange(chosen.Value.Apps);hosts.AddRange(chosen.Value.Hosts);legacyDisabled=chosen.Value.LegacyDisabled;legacyBlocked.UnionWith(chosen.Value.LegacyBlocked);nextA=a==null||chosen.Value.Revision!=a.Value.Revision;}
        }
        string? Read(string key){try{return store.Read(key);}catch(Exception error)when(error is System.IO.IOException||error is UnauthorizedAccessException||error is InvalidOperationException){Diagnostic="Saved settings could not be read; defaults were used.";return null;}}
        public bool CanMigrateLegacy(string application)=>!legacyDisabled&&!legacyBlocked.Contains(Identity(application));
        public static string Identity(string value)
        {
            if(string.IsNullOrEmpty(value)||value.Length>8192||Encoding.UTF8.GetByteCount(value)>32768)throw new ArgumentException("Invalid preference identity",nameof(value));
            return Hash(value);
        }
        static string Hash(string value)
        {
            using var sha=SHA256.Create();var bytes=sha.ComputeHash(Encoding.UTF8.GetBytes(value));
            var text=new StringBuilder(64);foreach(var b in bytes)text.Append(b.ToString("x2",CultureInfo.InvariantCulture));return text.ToString();
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool ScaleValid(float value)=>Finite(value)&&value>0&&value<=1000;
        static bool SpeedValid(float value)=>PlaybackRates.IsSupported(value);
        static bool HashValid(string value)=>value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        static void Fields(JObject value,params string[] names)
        {
            if(value.Properties().Any(p=>!names.Contains(p.Name)))throw new JsonException("Unknown preference field");
        }
        static JObject Object(JToken? token)=>token as JObject??throw new JsonException("Expected preference object");
        static string Text(JToken? token)=>token?.Type==JTokenType.String?token.Value<string>()!:throw new JsonException("Expected preference string");
        static float Number(JToken? token)
        {
            if(token?.Type!=JTokenType.Float&&token?.Type!=JTokenType.Integer)throw new JsonException("Expected preference number");
            var value=token.Value<double>();if(double.IsNaN(value)||double.IsInfinity(value)||value>float.MaxValue||value< -float.MaxValue)throw new JsonException("Nonfinite preference");return(float)value;
        }
        (ulong Revision,List<App> Apps,List<string> Hosts,bool LegacyDisabled,string[] LegacyBlocked)? Load(string? encoded)
        {
            if(encoded==null)return null;
            try
            {
                if(encoded.Length>MaxBytes||Encoding.UTF8.GetByteCount(encoded)>MaxBytes)throw new JsonException("Preference journal exceeds bound");
                var options=new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error};
                JObject Parse(string json){using var text=new System.IO.StringReader(json);using var reader=new JsonTextReader(text){MaxDepth=10,DateParseHandling=DateParseHandling.None};var value=JObject.Load(reader,options);if(reader.Read())throw new JsonException("Trailing preference content");return value;}
                var envelope=Parse(encoded);Fields(envelope,"payload","sha256");var payload=Text(envelope["payload"]);
                if(Text(envelope["sha256"])!=Hash(payload))throw new JsonException("Preference checksum mismatch");
                var data=Parse(payload);Fields(data,"schema","revision","applications","recent_hosts","legacy_disabled","legacy_blocked");
                if(data["schema"]?.Type!=JTokenType.Integer||data["schema"]!.Value<int>()!=1||data["revision"]?.Type!=JTokenType.Integer)throw new JsonException("Unsupported preference schema");
                var rev=data["revision"]!.Value<ulong>();var appNodes=data["applications"]as JArray??throw new JsonException("Missing applications");var hostNodes=data["recent_hosts"]as JArray??throw new JsonException("Missing hosts");
                if(appNodes.Count>MaxApplications||hostNodes.Count>MaxRecentHosts)throw new JsonException("Preference count exceeds bound");
                var result=new List<App>();var seenApps=new HashSet<string>();
                foreach(var node in appNodes)
                {
                    var obj=Object(node);Fields(obj,"id","map_scale","playback_speed","panels","layout_yaw");var app=new App{Id=Text(obj["id"])};
                    if(!HashValid(app.Id)||!seenApps.Add(app.Id))throw new JsonException("Invalid preference application");
                    if(obj["map_scale"]?.Type!=JTokenType.Null){app.Scale=Number(obj["map_scale"]);if(!ScaleValid(app.Scale.Value))throw new JsonException("Invalid saved scale");}
                    if(obj["playback_speed"]?.Type!=JTokenType.Null){app.Speed=Number(obj["playback_speed"]);if(!SpeedValid(app.Speed.Value))throw new JsonException("Invalid saved speed");}
                    if(obj["layout_yaw"]!=null&&obj["layout_yaw"]!.Type!=JTokenType.Null)app.LayoutYaw=Number(obj["layout_yaw"]);
                    var panels=obj["panels"]as JArray??throw new JsonException("Missing panels");if(panels.Count>MaxPanelsPerApplication)throw new JsonException("Panel count exceeds bound");var seen=new HashSet<string>();
                    foreach(var item in panels){var panel=Object(item);Fields(panel,"id","x","y","z","scale");var id=Text(panel["id"]);float x=Number(panel["x"]),y=Number(panel["y"]);bool free=panel["z"]!=null||panel["scale"]!=null;
                        if(!HashValid(id)||!seen.Add(id))throw new JsonException("Invalid panel identity");
                        if(free){float z=Number(panel["z"]),ps=Number(panel["scale"]);if(ps<.15f||ps>3)throw new JsonException("Invalid panel placement");app.Panels.Add((id,new SavedPanelOffset(x,y,z,ps)));}
                        else{if(Math.Abs(x)>1.1f||Math.Abs(y)>.5f)throw new JsonException("Invalid panel offset");app.Panels.Add((id,new SavedPanelOffset(x,y)));}}
                    result.Add(app);
                }
                var origins=new List<string>();foreach(var node in hostNodes){var source=Text(node);var canonical=NormalizeHost(source);if(source!=canonical||origins.Contains(canonical))throw new JsonException("Invalid recent host");origins.Add(canonical);}
                if(data["legacy_disabled"]?.Type!=JTokenType.Boolean)throw new JsonException("Missing migration state");var blocked=data["legacy_blocked"]as JArray??throw new JsonException("Missing migration tombstones");if(blocked.Count>256)throw new JsonException("Migration tombstone bound");var blockedIds=blocked.Select(Text).ToArray();if(blockedIds.Any(id=>!HashValid(id))||blockedIds.Distinct().Count()!=blockedIds.Length)throw new JsonException("Invalid migration tombstones");
                return(rev,result,origins,data["legacy_disabled"]!.Value<bool>(),blockedIds);
            }
            catch(Exception error)when(error is JsonException||error is ArgumentException||error is OverflowException||error is FormatException||error is InvalidCastException)
            {Diagnostic="Saved settings were damaged; a valid backup or defaults were used.";return null;}
        }
        App? Find(string application,bool create)
        {
            var id=Identity(application);int index=apps.FindIndex(a=>a.Id==id);if(index>=0){var found=apps[index];apps.RemoveAt(index);apps.Insert(0,found);return found;}
            if(!create)return null;var next=new App{Id=id};apps.Insert(0,next);if(apps.Count>MaxApplications)apps.RemoveAt(apps.Count-1);return next;
        }
        static JObject PanelJson(string id,SavedPanelOffset offset)
        {
            var value=new JObject{{"id",id},{"x",offset.X},{"y",offset.Y}};
            if(offset.FreePlacement){value["z"]=offset.Z;value["scale"]=offset.Scale;}
            return value;
        }
        void Save(bool destructive=false)
        {
            if(revision==ulong.MaxValue){revision=0;destructive=true;}revision++;
            var payload=new JObject{{"schema",1},{"revision",revision},{"applications",new JArray(apps.Select(a=>new JObject{{"id",a.Id},{"map_scale",a.Scale.HasValue?(JToken)a.Scale.Value:JValue.CreateNull()},{"layout_yaw",a.LayoutYaw.HasValue?(JToken)a.LayoutYaw.Value:JValue.CreateNull()},{"playback_speed",a.Speed.HasValue?(JToken)a.Speed.Value:JValue.CreateNull()},{"panels",new JArray(a.Panels.Select(p=>PanelJson(p.Id,p.Offset)))}}))},{"recent_hosts",new JArray(hosts)},{"legacy_disabled",legacyDisabled},{"legacy_blocked",new JArray(legacyBlocked.OrderBy(id=>id,StringComparer.Ordinal))}}.ToString(Formatting.None);
            var encoded=new JObject{{"payload",payload},{"sha256",Hash(payload)}}.ToString(Formatting.None);if(Encoding.UTF8.GetByteCount(encoded)>MaxBytes)throw new InvalidOperationException("Preference journal exceeds bound");
            try{store.Write(nextA?SlotA:SlotB,encoded);if(destructive)store.Write(nextA?SlotB:SlotA,encoded);store.Flush();nextA=!nextA;}
            catch(Exception error)when(error is System.IO.IOException||error is UnauthorizedAccessException||error is InvalidOperationException){Diagnostic="Settings apply now but could not be saved on this device.";}
        }
        public bool TryLayoutYaw(string application,out float value){var app=Find(application,false);value=app?.LayoutYaw??0;return app?.LayoutYaw!=null;}
        public void SaveLayoutYaw(string application,float value){if(!Finite(value))throw new ArgumentOutOfRangeException(nameof(value));Find(application,true)!.LayoutYaw=value;Save();}
        public bool TryMapScale(string application,out float value){var app=Find(application,false);value=app?.Scale??0;return app?.Scale!=null;}
        public void SaveMapScale(string application,float value){if(!ScaleValid(value))throw new ArgumentOutOfRangeException(nameof(value));Find(application,true)!.Scale=value;Save();}
        public bool TryPlaybackSpeed(string application,out float value){var app=Find(application,false);value=app?.Speed??0;return app?.Speed!=null;}
        public void SavePlaybackSpeed(string application,float value){if(!SpeedValid(value))throw new ArgumentOutOfRangeException(nameof(value));Find(application,true)!.Speed=value;Save();}
        public bool TryPanelOffset(string application,string panel,out SavedPanelOffset value)
        {
            var app=Find(application,false);var id=Identity(panel);int index=app?.Panels.FindIndex(p=>p.Id==id)?? -1;
            if(index<0){value=default;return false;}var entry=app!.Panels[index];app.Panels.RemoveAt(index);app.Panels.Insert(0,entry);value=entry.Offset;return true;
        }
        public void SavePanelOffset(string application,string panel,SavedPanelOffset value)
        {
            // Default(SavedPanelOffset) is the valid zero displacement; constructor validates all others.
            if(!Finite(value.X)||!Finite(value.Y)||!Finite(value.Z)||value.FreePlacement&&(!Finite(value.Scale)||value.Scale<.15f||value.Scale>3))throw new ArgumentException("Invalid panel offset");
            var app=Find(application,true)!;var id=Identity(panel);app.Panels.RemoveAll(p=>p.Id==id);app.Panels.Insert(0,(id,value));if(app.Panels.Count>MaxPanelsPerApplication)app.Panels.RemoveAt(app.Panels.Count-1);Save();
        }
        public void ResetApplication(string application){var id=Identity(application);apps.RemoveAll(a=>a.Id==id);if(!legacyDisabled){legacyBlocked.Add(id);if(legacyBlocked.Count>256){legacyDisabled=true;legacyBlocked.Clear();}}Save(true);}
        public void ResetPresentation(){apps.Clear();legacyDisabled=true;legacyBlocked.Clear();Save(true);}
        public static string NormalizeHost(string endpoint)
        {
            if(string.IsNullOrWhiteSpace(endpoint)||endpoint.Length>2048||!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.AbsolutePath!="/"||uri.Host.Length==0)throw new ArgumentException("Recent hosts store HTTPS origins only",nameof(endpoint));
            return new UriBuilder("https",uri.IdnHost,uri.Port,"/").Uri.AbsoluteUri;
        }
        public void RememberHost(string endpoint){var canonical=NormalizeHost(endpoint);hosts.Remove(canonical);hosts.Insert(0,canonical);if(hosts.Count>MaxRecentHosts)hosts.RemoveAt(hosts.Count-1);Save();}
        public void ForgetHost(string endpoint){hosts.Remove(NormalizeHost(endpoint));Save(true);}
        public void ForgetHosts(){hosts.Clear();Save(true);}
    }
}
