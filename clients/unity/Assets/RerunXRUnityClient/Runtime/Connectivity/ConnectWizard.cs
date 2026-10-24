using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Connectivity
{
    /// <summary>Bounded connection UI. Every route ends at certificate-bound hello validation.</summary>
    public sealed partial class ConnectWizard:MonoBehaviour
    {
        sealed class Control{internal string Name;internal Rect Rect;internal Graphic Background;internal Action Action;}
        readonly List<Uri> recent=new List<Uri>();
        Func<bool> presentationAvailable;
        public void ConfigurePresentation(Func<bool> available){presentationAvailable=available;}
        bool CanReturnToRecording=>!busy&&presentationAvailable?.Invoke()==true;
        void ReturnToRecording(){if(CanReturnToRecording){CancelOperation();gameObject.SetActive(false);}}
        Func<bool> reducedMotion,dominantRight;Action<bool> setReducedMotion,setDominantRight;Action resetCurrent,resetAll;Func<string> settingsContext;int recentPage;
        public void ConfigureSettings(Func<bool> reduced,Action<bool> setReduced,Func<bool> dominant,Action<bool> setDominant,Action current,Action all,Func<string> context){reducedMotion=reduced;setReducedMotion=setReduced;dominantRight=dominant;setDominantRight=setDominant;resetCurrent=current;resetAll=all;settingsContext=context;}
        void ReloadRecent(){recent.Clear();foreach(var origin in UnityWorkspacePreferences.Current.RecentHosts)recent.Add(new Uri(origin));}
        public bool TryControlRect(string name,out Rect rect){var control=controls.FirstOrDefault(item=>item.Name==name);rect=control==null?default:control.Rect;return control!=null;}
        public void ShowSettings(){Reopen();Show("settings");}
        readonly List<Control> controls=new List<Control>();readonly List<GameObject> pageObjects=new List<GameObject>();
        RerunTheme theme;RectTransform content;GameObject chromeRoot;Vector2 panelSize;Text message,entry;CameraQrScanner scanner;RawImage preview;LanDiscovery discovery;
        Func<ConnectionCredentials,CancellationToken,Task> connect;CancellationTokenSource operation;int generation,attempts;bool busy;string page="home",host="",pin="",input="host";float nextDiscovery;int discoveredPage;string discoverySignature="";
#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject multicastLock;
#endif
        public const int PointerKind=20;
        public int RecentHostCount=>recent.Count;
        public string Page=>page;public string Message=>message==null?"":message.text;public bool Captured{get;private set;}public bool Interactive=>isActiveAndEnabled;
        public Exception LastFailure { get; private set; }
        public IReadOnlyList<DiscoveredHost> Discovered=>discovery?.Snapshot()??Array.Empty<DiscoveredHost>();
        public void Initialize(RerunTheme style,Func<ConnectionCredentials,CancellationToken,Task> connectVerified)
        {
            theme=style;ReloadRecent();connect=connectVerified??throw new ArgumentNullException(nameof(connectVerified));
            var canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;gameObject.AddComponent<CanvasScaler>();
            var rect=GetComponent<RectTransform>();if(rect==null)rect=gameObject.AddComponent<RectTransform>();rect.sizeDelta=new Vector2(640,570);transform.localScale=Vector3.one*.001f;
            content=rect;
            message=RerunPanelChrome.Label(content,"",new Rect(-300,182,600,65),theme,theme.Size(theme.smallSize));message.supportRichText=false;message.alignment=TextAnchor.UpperLeft;
            scanner=gameObject.AddComponent<CameraQrScanner>();scanner.Found+=FoundCode;scanner.StateChanged+=()=>{if(page=="scan")SetMessage(scanner.Message);};
            discovery=new LanDiscovery();AcquireMulticast();discovery.Start();Show("home");
        }
        public void Place(Transform camera)
        {
            var direction=camera.forward;direction.y=Mathf.Clamp(direction.y,-.35f,.35f);direction.Normalize();transform.position=camera.position+direction*.95f;transform.rotation=Quaternion.LookRotation(direction,Vector3.up);
        }
        void AcquireMulticast()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try{using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");using var context=activity.Call<AndroidJavaObject>("getApplicationContext");using var wifi=context.Call<AndroidJavaObject>("getSystemService","wifi");multicastLock=wifi.Call<AndroidJavaObject>("createMulticastLock","RerunXRDiscovery");multicastLock.Call("setReferenceCounted",false);multicastLock.Call("acquire");}catch(Exception){SetMessage("LAN discovery needs multicast access. Enter the host IP/PIN or scan its QR code.");}
#endif
        }
        void SetMessage(string text){if(message!=null)message.text=text.Length>512?text.Substring(0,512):text;}
        void ClearPage(){foreach(var item in pageObjects){if(item==null)continue;item.SetActive(false);if(Application.isPlaying)Destroy(item);else DestroyImmediate(item);}pageObjects.Clear();controls.Clear();entry=null;preview=null;Captured=false;}
        Text Label(string value,Rect rect,bool mono=false){var label=RerunPanelChrome.Label(content,value,rect,theme,theme.Size(theme.smallSize),mono);label.supportRichText=false;pageObjects.Add(label.gameObject);return label;}
        void Button(string name,string title,Rect rect,Action action)
        {
            var surface=RerunPanelChrome.Surface(content,name,rect,theme.dataWell,4);pageObjects.Add(surface.gameObject);var label=Label(title,new Rect(rect.x+5,rect.y+2,rect.width-10,rect.height-4));label.alignment=TextAnchor.MiddleCenter;
            controls.Add(new Control{Name=name,Rect=rect,Background=surface,Action=action});
        }
        void SetPageLayout(string target)
        {
            var size=target=="home"?new Vector2(640,300):new Vector2(640,570);
            if(chromeRoot==null||panelSize!=size)
            {
                if(chromeRoot!=null){chromeRoot.SetActive(false);if(Application.isPlaying)Destroy(chromeRoot);else DestroyImmediate(chromeRoot);}
                chromeRoot=new GameObject("Navigation surface",typeof(RectTransform));chromeRoot.transform.SetParent(content,false);chromeRoot.transform.SetAsFirstSibling();
                chromeRoot.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Entities,target=="home"?"Rerun XR":"Open a recording",size);
                panelSize=size;content.sizeDelta=size;
            }
            var chrome=chromeRoot.GetComponent<RerunPanelChrome>();chrome.Title.text=target=="home"?"Rerun XR":target=="connect"?"Connect to Rerun":"Open a recording";
            message.rectTransform.anchoredPosition=target=="home"?new Vector2(0,85):target=="compare"?new Vector2(0,55):new Vector2(0,214.5f);
            message.rectTransform.sizeDelta=target=="home"?new Vector2(600,36):target=="compare"?new Vector2(600,350):new Vector2(600,65);
        }
        void NavigateHome(){if(page=="recordings"&&recordingBrowser?.Invoke()?.Pending==true)cancelRecording?.Invoke();CancelOperation();}
        void AddMainMenuControl(Action action=null){Button("main-menu","Main menu",new Rect(168,249,132,24),action??NavigateHome);}
        public void ShowConnectionOptions(){Reopen();Show("connect");}
        void Show(string target)
        {
            ClearPage();page=target;SetPageLayout(target);
            if(target!="scan"&&scanner.State!=CameraScanState.Stopped)scanner.Cancel();
            if(target=="home")
            {
                SetMessage("Choose how to open a recording.");
                Button("connect-rerun","Connect to Rerun",new Rect(-300,14,600,48),()=>Show("connect"));
                Button("local-library","Local replays",new Rect(-300,-48,600,48),()=>Show("local-library"));
                Button("preferences","Settings",new Rect(-300,-112,180,30),()=>Show("settings"));
                if(recordingBrowser?.Invoke()?.HasCatalog==true)Button("recordings","Host recordings",new Rect(-108,-112,204,30),ShowRecordings);
                if(CanReturnToRecording)Button("return-recording","Back to replay",new Rect(108,-112,192,30),ReturnToRecording);
            }
            else if(target=="connect")
            {
                SetMessage("Use the host IP/PIN or scan its QR code.");
                Button("manual","Enter host IP + PIN",new Rect(-300,124,290,42),()=>{input="host";Show("manual");});Button("scan","Scan QR code",new Rect(10,124,290,42),()=>{Show("scan");scanner.Begin();});
                Button("paste","Paste connect code",new Rect(-300,72,290,42),PasteCode);Button("relay","Find host by PIN",new Rect(10,72,290,42),()=>{input="pin";Show("relay");});
                DrawHosts();Button("back","Back",new Rect(-300,-208,CanReturnToRecording?290:600,30),()=>Show("home"));
                if(CanReturnToRecording)Button("return-recording","Back to replay",new Rect(10,-208,290,30),ReturnToRecording);
            }
            else if(target=="local-library")DrawLocalLibrary();
            else if(target=="recording-catalogue")DrawCatalogue();
            else if(target=="recording-details")DrawCatalogueDetails();
            else if(target=="recordings")DrawRecordings();
            else if(target=="resource-cache")DrawResourceCache();
            else if(target=="settings")
            {
                var preferences=UnityWorkspacePreferences.Current;
                SetMessage((settingsContext?.Invoke()??"No recording open")+"\nWorkspace settings and host origins are saved. Optional resource caching also stores immutable recording data locally. Pairing credentials are never saved. Retains 16 apps, 128 panel moves per app and 8 origins."+(preferences.Diagnostic==null?"":"\n"+preferences.Diagnostic));
                Button("reduced-motion","Reduced motion: "+((reducedMotion?.Invoke()??false)?"On":"Off"),new Rect(-300,134,290,32),()=>{setReducedMotion?.Invoke(!(reducedMotion?.Invoke()??false));Show("settings");});
                Button("dominant-hand","Dominant hand: "+((dominantRight?.Invoke()??true)?"Right":"Left"),new Rect(10,134,290,32),()=>{setDominantRight?.Invoke(!(dominantRight?.Invoke()??true));Show("settings");});
                Button("reset-current","Reset this app's settings",new Rect(-300,88,290,34),()=>{resetCurrent?.Invoke();Show("settings");});
                Button("reset-all","Reset all app settings",new Rect(10,88,290,34),()=>{resetAll?.Invoke();Show("settings");});
                Label("Recent host origins · pairing required",new Rect(-300,43,600,30));ReloadRecent();int start=Math.Min(recentPage*4,Math.Max(0,recent.Count-1));
                for(int i=0;i<4&&start+i<recent.Count;i++){var origin=recent[start+i];Label(origin.Authority,new Rect(-300,-i*40,460,30),true);Button("forget-"+i,"Forget",new Rect(170,-i*40,130,30),()=>{preferences.ForgetHost(origin.AbsoluteUri);ReloadRecent();Show("settings");});}
                if(recent.Count==0)Label("No saved hosts. Tokens, PINs and certificates remain session-only.",new Rect(-300,-40,600,56));
                Button("resource-cache","Resource cache",new Rect(-300,-160,600,30),()=>Show("resource-cache"));
                if(recent.Count>4)Button("recent-page","Next recent hosts",new Rect(-300,-200,290,30),()=>{recentPage=(recentPage+1)%((recent.Count+3)/4);Show("settings");});
                Button("forget-all","Forget all recent hosts",new Rect(10,-200,290,30),()=>{preferences.ForgetHosts();ReloadRecent();recentPage=0;Show("settings");});
                Button("back","Back",new Rect(-300,-248,CanReturnToRecording?290:600,38),()=>Show("home"));
                if(CanReturnToRecording)Button("return-recording","Return to recording",new Rect(10,-248,290,38),ReturnToRecording);
            }
            else if(target=="manual"||target=="relay")
            {
                SetMessage(target=="relay"?"The relay only finds the host address. Compare the pairing codes before approving on the host.":"Enter the host IP or name, optional :port, and its six-digit PIN.");
                if(target=="manual")Button("host-field","Host: "+host,new Rect(-300,130,600,36),()=>{input="host";Show("manual");});
                Button("pin-field","PIN: "+pin,new Rect(-300,84,600,36),()=>{input="pin";Show(target);});
                entry=Label(input=="host"?host:pin,new Rect(-300,38,600,36),true);Keyboard();
                Button("pair","Pair",new Rect(10,-248,290,38),()=>StartPair(target=="relay"));Button("back","Back",new Rect(-300,-248,290,38),()=>Show("connect"));
            }
            else if(target=="scan")
            {
                SetMessage("Allow camera access, then hold the QR code from the trusted host status page inside the view.");
                var obj=new GameObject("Camera preview",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));obj.transform.SetParent(content,false);preview=obj.GetComponent<RawImage>();var r=obj.GetComponent<RectTransform>();r.anchorMin=r.anchorMax=new Vector2(.5f,.5f);r.pivot=new Vector2(.5f,.5f);r.anchoredPosition=new Vector2(0,-10);r.sizeDelta=new Vector2(480,320);preview.color=Color.white;pageObjects.Add(obj);
                Button("back","Back to connection",new Rect(-300,-248,600,38),()=>Show("connect"));
            }
            else if(target=="compare")
            {
                Button("cancel","Cancel pairing",new Rect(-300,-248,600,38),CancelOperation);
            }
            if(target!="home")AddMainMenuControl();
        }
        void DrawHosts()
        {
            Label("LAN and recent hosts · pairing required",new Rect(-300,-17,600,26));var lan=Discovered;var hosts=lan.Select(item=>(Name:item.Name,Origin:item.Origin)).Concat(recent.Where(uri=>!lan.Any(item=>item.Origin==uri)).Select(uri=>(Name:"Recent host",Origin:uri))).ToArray();var start=Math.Min(discoveredPage*4,Math.Max(0,hosts.Length-1));
            for(var i=0;i<4&&start+i<hosts.Length;i++){var candidate=hosts[start+i];Button("host-"+i,candidate.Name+" · "+candidate.Origin.Host,new Rect(-300,-55-i*38,600,32),()=>{host=candidate.Origin.Authority;pin="";input="pin";Show("manual");});}
            if(hosts.Length==0)Label(discovery.UnavailableReason??"Looking for hosts… You can also enter an IP or scan a QR code.",new Rect(-300,-78,600,74));
            if(hosts.Length>4){Button("previous-hosts","Previous hosts",new Rect(-300,-248,290,38),()=>{discoveredPage=Math.Max(0,discoveredPage-1);Show("connect");});Button("next-hosts","Next hosts",new Rect(10,-248,290,38),()=>{discoveredPage=(discoveredPage+1)%((hosts.Length+3)/4);Show("connect");});}
        }
        void Keyboard()
        {
            var rows=input=="pin"?new[]{"1234567890"}:new[]{"1234567890","qwertyuiop","asdfghjkl:","zxcvbnm.-["};
            for(var row=0;row<rows.Length;row++)for(var column=0;column<rows[row].Length;column++)
            {
                var value=rows[row][column];Button("key-"+value,value.ToString(),new Rect(-300+column*60,-12-row*44,55,38),()=>Edit(value));
            }
            if(input=="host")Button("key-]","]",new Rect(250,38,50,36),()=>Edit(']'));
            Button("erase","Erase",new Rect(-300,-198,190,36),()=>{if(input=="host"&&host.Length>0)host=host.Substring(0,host.Length-1);if(input=="pin"&&pin.Length>0)pin=pin.Substring(0,pin.Length-1);RefreshEntry();});
            Button("clear","Clear",new Rect(-100,-198,190,36),()=>{if(input=="host")host="";else pin="";RefreshEntry();});
            Button("paste-field","Paste",new Rect(100,-198,200,36),()=>{var text=GUIUtility.systemCopyBuffer??"";if(input=="host"&&text.Length<=512&&!text.Any(char.IsControl))host=text.Trim();else if(input=="pin"&&text.Length==6&&text.All(c=>c>='0'&&c<='9'))pin=text;RefreshEntry();});
        }
        void Edit(char value){if(busy)return;if(input=="host"&&host.Length<253)host+=value;else if(input=="pin"&&pin.Length<6&&value>='0'&&value<='9')pin+=value;RefreshEntry();}
        void RefreshEntry(){if(entry!=null)entry.text=input=="host"?host:pin;}
        void PasteCode()
        {
            try{FoundCode(ConnectionCredentials.Parse(GUIUtility.systemCopyBuffer??""));}catch(ArgumentException){SetMessage("No valid connect code is on the clipboard. Use camera scanning or enter the host IP and PIN.");}
        }
        async void StartPair(bool relay)
        {
            if(busy)return;if(++attempts>3){attempts=3;SetMessage("Three connection attempts failed. Check the host address, current PIN and Wi-Fi, then reopen Connect to try again.");return;}
            var version=BeginOperation();
            try
            {
                var cancel=operation.Token;Uri address;
                if(relay){SetMessage("Looking up the PIN…");using var resolver=new PinRelayResolver();address=await resolver.ResolveAsync(pin,cancel);}else address=ManualEndpoint.Parse(host);
                if(version!=generation)return;Show("compare");SetMessage("Connecting securely to the host…");
                using var pairing=new PairClient(address);
                var credentials=await pairing.PairAsync(pin,Application.isEditor?"Unity Editor":"RerunXR headset",prompt=>{if(version==generation)SetMessage("Compare on the trusted host status page:\n"+prompt.Comparison+"\nApprove only if both codes match. Certificate SHA-256:\n"+prompt.CertificateSha256);},cancel);
                if(version!=generation)return;SetMessage("Host approved. Opening the recording…");await connect(credentials,cancel);Remember(credentials);
                if(version==generation){busy=false;FinishConnection();}
            }
            catch(OperationCanceledException){}catch(Exception error){LastFailure=error;if(version==generation){busy=false;if(!PresentRecoveryFailure()){Show("manual");SetMessage(error.Message);}}}
        }
        public void ConnectCode(ConnectionCredentials credentials){CancelOperation();FoundCode(credentials);}
        async void FoundCode(ConnectionCredentials credentials)
        {
            if(busy)return;var version=BeginOperation();Show("compare");SetMessage("Checking the QR code's host certificate and source identity…");
            try{await connect(credentials,operation.Token);Remember(credentials);if(version==generation){busy=false;FinishConnection();}}
            catch(OperationCanceledException){}catch(Exception error){LastFailure=error;if(version==generation){busy=false;if(!PresentRecoveryFailure()){Show("home");SetMessage(error.Message);}}}
        }
        void Remember(ConnectionCredentials credentials){var origin=new UriBuilder("https",credentials.Endpoint.IdnHost,credentials.Endpoint.Port,"/").Uri;UnityWorkspacePreferences.Current.RememberHost(origin.AbsoluteUri);ReloadRecent();}
        int BeginOperation(TimeSpan? timeout=null){LastFailure=null;operation?.Cancel();operation?.Dispose();operation=new CancellationTokenSource(timeout??TimeSpan.FromSeconds(75));busy=true;return++generation;}
        void CancelOperation(){generation++;operation?.Cancel();busy=false;Show("home");}
        public void ReportFailure(string reason){Reopen();SetMessage(reason);}
        public void Reopen(){ReloadRecent();CancelOperation();attempts=0;gameObject.SetActive(true);}
        void Update()
        {
            RefreshRecordingPage();
            if(page=="scan"&&preview!=null&&scanner.Preview!=null)preview.texture=scanner.Preview;
            if(page=="connect"&&Time.unscaledTime>=nextDiscovery){nextDiscovery=Time.unscaledTime+2;var signature=string.Join("|",Discovered.Select(item=>item.Id+item.Origin));if(signature!=discoverySignature){discoverySignature=signature;Show("connect");}}
        }
        public bool TryDistance(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(!Interactive)return false;var local=transform.InverseTransformPoint(ray.origin);var direction=transform.InverseTransformVector(ray.direction);if(Mathf.Abs(direction.z)<1e-6f)return false;var t=-local.z/direction.z;if(t<0)return false;var point=local+direction*t;if(!content.rect.Contains(new Vector2(point.x,point.y)))return false;distance=Vector3.Distance(ray.origin,transform.TransformPoint(point));return true;
        }
        public bool NearSurface(Vector3 point){var local=transform.InverseTransformPoint(point);return Interactive&&Mathf.Abs(local.z)<60&&content.rect.Contains(new Vector2(local.x,local.y));}
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            if(!TryDistance(ray,out _)){if(!held)Captured=false;return false;}var local=transform.InverseTransformPoint(ray.origin);var direction=transform.InverseTransformVector(ray.direction);var hit=local+direction*(-local.z/direction.z);var target=controls.FirstOrDefault(control=>control.Rect.Contains(new Vector2(hit.x,hit.y)));
            foreach(var control in controls)control.Background.color=control==target?theme.hover:theme.dataWell;
            if(pressed&&target!=null){target.Action();Captured=Interactive;}if(!held)Captured=false;return true;
        }
        public void Release()=>Captured=false;
        void OnDisable(){Captured=false;generation++;operation?.Cancel();busy=false;scanner?.Cancel();}
        void OnDestroy(){operation?.Cancel();operation?.Dispose();discovery?.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR
            try{multicastLock?.Call("release");}catch(Exception){}multicastLock?.Dispose();
#endif
        }
    }
}
