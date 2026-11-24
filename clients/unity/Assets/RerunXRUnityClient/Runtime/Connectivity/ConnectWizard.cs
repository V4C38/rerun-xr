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
    /// <summary>One connection attempt at a time, from a QR address or PIN locator.</summary>
    public sealed partial class ConnectWizard:MonoBehaviour
    {
        sealed class Control{internal string Name;internal Rect Rect;internal Graphic Background;internal Action Action;internal bool Enabled=true;}
        readonly List<Uri> recent=new List<Uri>();
        readonly Stack<string> navigation=new Stack<string>();
        bool navigatingBack,symbolKeyboard;
        Func<bool> presentationAvailable;
        public void ConfigurePresentation(Func<bool> available){presentationAvailable=available;}
        bool CanReturnToRecording=>!busy&&presentationAvailable?.Invoke()==true;
        void ReturnToRecording(){if(CanReturnToRecording){CancelOperation();CloseMenu();}}
        Func<bool> reducedMotion,dominantRight;Action<bool> setReducedMotion,setDominantRight;Action resetCurrent,resetAll;Func<string> settingsContext;int recentPage;
        public void ConfigureSettings(Func<bool> reduced,Action<bool> setReduced,Func<bool> dominant,Action<bool> setDominant,Action current,Action all,Func<string> context){reducedMotion=reduced;setReducedMotion=setReduced;dominantRight=dominant;setDominantRight=setDominant;resetCurrent=current;resetAll=all;settingsContext=context;}
        void ReloadRecent(){recent.Clear();foreach(var origin in UnityWorkspacePreferences.Current.RecentHosts)recent.Add(new Uri(origin));}
        public bool TryControlRect(string name,out Rect rect){var control=controls.FirstOrDefault(item=>item.Name==name);rect=control==null?default:RootRect(control.Rect);return control!=null;}
        public RectTransform ContentFrame=>content;
        Rect RootRect(Rect rect){var a=(Vector2)transform.InverseTransformPoint(content.TransformPoint(rect.min));var b=(Vector2)transform.InverseTransformPoint(content.TransformPoint(rect.max));return Rect.MinMaxRect(a.x,a.y,b.x,b.y);}
        public void ShowSettings(){Reopen();Show("settings");}
        readonly List<Control> controls=new List<Control>();readonly List<GameObject> pageObjects=new List<GameObject>();
        RerunTheme theme;RectTransform content;GameObject chromeRoot;Vector2 panelSize;Text message,entry;CameraQrScanner scanner;RawImage preview;LanDiscovery discovery;
        Func<ConnectionTarget,CancellationToken,Task> connect;CancellationTokenSource operation;int generation;bool busy;string page="home",host="",pin="",input="host";float nextDiscovery;int discoveredPage;string discoverySignature="";
#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject multicastLock;
#endif
        public const int PointerKind=20;
        public int RecentHostCount=>recent.Count;
        public string Page=>page;public string Message=>message==null?"":message.text;public bool Captured{get;private set;}public bool Visible=>isActiveAndEnabled;public bool OpenRequested=>Visible&&!menuClosing;public bool NarrativeSuppressed{get;private set;}public bool PresentationOpen=>OpenRequested&&!NarrativeSuppressed;
        public void SetNarrativeSuppressed(bool value){NarrativeSuppressed=value;var canvas=GetComponent<Canvas>();if(canvas!=null)canvas.enabled=!value;chromeRoot?.GetComponent<PanelWindowController>()?.SetSourceVisible(!value);}
        public bool Interactive=>!NarrativeSuppressed&&(!Application.isPlaying||PresentationTime.Now-pageFadeStarted>=.12f&&outgoingPages.Count==0)&&!menuClosing&&isActiveAndEnabled&&pendingPlacement==null&&(chromeRoot?.GetComponent<PanelWindowController>()?.ContentInteractive??true);
        public Exception LastFailure { get; private set; }
        public IReadOnlyList<DiscoveredHost> Discovered=>discovery?.Snapshot()??Array.Empty<DiscoveredHost>();
        public void Initialize(RerunTheme style,Func<ConnectionTarget,CancellationToken,Task> connectHost)
        {
            theme=style;ReloadRecent();connect=connectHost??throw new ArgumentNullException(nameof(connectHost));
            var canvas=gameObject.AddComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;gameObject.AddComponent<CanvasScaler>();
            var rect=GetComponent<RectTransform>();if(rect==null)rect=gameObject.AddComponent<RectTransform>();rect.sizeDelta=new Vector2(640,570);transform.localScale=Vector3.one*DefaultScale;
            var body=new GameObject("Menu content",typeof(RectTransform));body.transform.SetParent(transform,false);content=body.GetComponent<RectTransform>();
            message=RerunPanelChrome.Label(transform,"",new Rect(-300,182,600,65),theme,Mathf.Max(16,theme.bodySize));message.supportRichText=false;message.alignment=TextAnchor.UpperLeft;message.fontSize=RerunTheme.DefaultBodyTextSize;
            scanner=gameObject.AddComponent<CameraQrScanner>();scanner.Found+=FoundCode;scanner.StateChanged+=()=>{if(page=="scan")SetMessage(scanner.Message);};
            UiLocalization.Changed+=RefreshLanguage;discovery=new LanDiscovery();AcquireMulticast();discovery.Start();Show("home");
        }
        public const float DefaultDistance=1.1f, DefaultScale=.00054f;
        Transform pendingPlacement;
        bool TrackedHeadReady(){
#if UNITY_ANDROID && !UNITY_EDITOR
            var device=UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);return device.isValid&&device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked,out var tracked)&&tracked;
#else
            return true;
#endif
        }
        bool menuClosing;
        void LateUpdate(){UpdateCarousel();UpdateOpening();UpdatePageFade();if(menuClosing&&GetComponent<MotionSystem>()?.Visibility==WorkspaceVisibility.Hidden){menuClosing=false;gameObject.SetActive(false);return;}LayoutDescription();MenuOverlay.Apply(transform);if(pendingPlacement!=null&&TrackedHeadReady()){var camera=pendingPlacement;pendingPlacement=null;Place(camera);}}
        public void Place(Transform camera)
        {
            if(camera==null)return;
            if(!TrackedHeadReady()){pendingPlacement=camera;GetComponent<Canvas>().enabled=false;chromeRoot?.GetComponent<PanelWindowController>()?.SetSourceVisible(false);return;}
            GetComponent<Canvas>().enabled=true;chromeRoot?.GetComponent<PanelWindowController>()?.SetSourceVisible(true);
            if(GetComponent<PanelGrabAnchor>()?.ManualPlacement==true)return;
            var direction=Vector3.ProjectOnPlane(camera.forward,Vector3.up);if(direction.sqrMagnitude<.001f)direction=Quaternion.Euler(0,camera.eulerAngles.y,0)*Vector3.forward;direction.Normalize();transform.position=camera.position+direction*DefaultDistance-Vector3.up*.12f;transform.rotation=Quaternion.LookRotation(direction,Vector3.up);
            GetComponent<PanelGrabAnchor>()?.RecenterStandalone(camera.GetComponent<Camera>());

        }
        void AcquireMulticast()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try{using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");using var context=activity.Call<AndroidJavaObject>("getApplicationContext");using var wifi=context.Call<AndroidJavaObject>("getSystemService","wifi");multicastLock=wifi.Call<AndroidJavaObject>("createMulticastLock","RerunXRDiscovery");multicastLock.Call("setReferenceCounted",false);multicastLock.Call("acquire");}catch(Exception){SetMessage(UiLocalization.Text("LAN discovery needs multicast access. Enter the host IP/PIN or scan its QR code."));}
#endif
        }
        void SetMessage(string text){if(message!=null){message.text=text.Length>512?text.Substring(0,512):text;message.gameObject.SetActive(LastFailure!=null||page=="connecting"||page=="scan"||page=="connection-error");LayoutDescription();}}
        int descriptionLayoutCount=-1;string descriptionLayoutText,descriptionLayoutPage;
        void LayoutDescription(){
            if(message==null||chromeRoot==null||page=="home"||openingLocal)return;
            if(descriptionLayoutCount==pageObjects.Count&&descriptionLayoutText==message.text&&descriptionLayoutPage==page)return;
            descriptionLayoutCount=pageObjects.Count;descriptionLayoutText=message.text;descriptionLayoutPage=page;
            message.rectTransform.anchoredPosition=new Vector2(0,page=="connection-error"?160:page=="connecting"?0:page=="settings"?-238:-panelSize.y/2+64);message.rectTransform.sizeDelta=new Vector2(panelSize.x-64,page=="connecting"||page=="connection-error"?240:64);message.fontSize=24;message.alignment=TextAnchor.UpperLeft;
        }
        void ClearPage(){descriptionLayoutCount=-1;FadeOldPage();foreach(var item in pageObjects){if(item==null)continue;if(outgoingPages.Any(old=>old.Root!=null&&item.transform.IsChildOf(old.Root.transform)))continue;item.SetActive(false);if(Application.isPlaying)Destroy(item);else DestroyImmediate(item);}pageObjects.Clear();controls.Clear();entry=null;preview=null;Captured=false;}
        Text Label(string value,Rect rect,bool mono=false){var label=RerunPanelChrome.Label(content,value,rect,theme,Mathf.Max(18,theme.bodySize),mono);label.supportRichText=false;pageObjects.Add(label.gameObject);return label;}
        static bool LegacyNavigation(string name)=>name=="back"||name=="main-menu"||name=="return-recording"||name=="catalogue-back"||name=="catalogue-details-back"||name=="recording-host"||name=="recording-close"||name=="recovery-options"||name=="browse-recordings";
        void Button(string name,string title,Rect rect,Action action)
        {
            if(LegacyNavigation(name))return;
            CreateButton(name,title,rect,action);
        }
        void CreateButton(string name,string title,Rect rect,Action action)
        {
            var surface=UiButton.Create(content,name,rect,title,theme,out var label,(rect.width>=160||name=="preferences")&&name.IndexOf("previous",StringComparison.Ordinal)<0&&name.IndexOf("next",StringComparison.Ordinal)<0);pageObjects.Add(surface.gameObject);pageObjects.Add(label.gameObject);
            if((rect.width>=160||name=="preferences")&&name.IndexOf("previous",StringComparison.Ordinal)<0&&name.IndexOf("next",StringComparison.Ordinal)<0){
                var glyph=new GameObject("Action icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(ActionIconGraphic));glyph.transform.SetParent(content,false);
                var icon=glyph.GetComponent<ActionIconGraphic>();icon.Shape=ActionIconGraphic.ForAction(name);icon.color=theme.text;icon.raycastTarget=false;icon.rectTransform.anchoredPosition=new Vector2(rect.x+UiButton.Padding+UiButton.IconSize/2,rect.center.y);icon.rectTransform.sizeDelta=Vector2.one*UiButton.IconSize;pageObjects.Add(glyph);
            }surface.rectTransform.localPosition+=Vector3.back*2;
            controls.Add(new Control{Name=name,Rect=rect,Background=surface,Action=()=>{UiSound.Play();action();}});
        }
        void SetPageLayout(string target)
        {
            message.alignment=TextAnchor.UpperLeft;message.fontSize=RerunTheme.DefaultBodyTextSize;
            var size=target=="manual"||target=="pin"?new Vector2(1000,920):new Vector2(1000,820);
            if(chromeRoot==null)
            {
                chromeRoot=new GameObject("Navigation surface",typeof(RectTransform));chromeRoot.transform.SetParent(transform,false);chromeRoot.transform.SetAsFirstSibling();
                var chrome=chromeRoot.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Entities,"Rerun XR",size);
                chrome.GetComponent<PanelWindowController>().CanMinimize=false;
                chrome.GetComponent<PanelWindowController>().BindStandalone(transform,Camera.main,"main-menu",CloseMenu);
                GetComponent<PanelGrabAnchor>()?.SetDefaultUniformScale(1.15f);
            }
            chromeRoot.GetComponent<RerunPanelChrome>().Resize(size);panelSize=size;GetComponent<RectTransform>().sizeDelta=size;content.sizeDelta=size;
            float bodyScale=target=="home"||openingLocal?1:target=="manual"||target=="pin"?1.1f:1.35f;content.localScale=Vector3.one*bodyScale;content.anchoredPosition=target=="home"||openingLocal?Vector2.zero:new Vector2(0,35);
            var title=target switch {"home"=>UiLocalization.Text("Main menu"),"connect"=>UiLocalization.Text("Connect to Rerun XR Desktop"),"local-library"=>UiLocalization.Text("Local replays"),"data-credits"=>UiLocalization.Text("Data credits"),"data-credit"=>UiLocalization.Text("Data credits"),"settings"=>UiLocalization.Text("Settings"),"interaction-mode"=>UiLocalization.Text("Interaction mode"),"pin-hosts"=>UiLocalization.Text("Choose computer"),"recent-hosts"=>UiLocalization.Text("Saved hosts"),"panels"=>UiLocalization.Text("Panels"),"resource-cache"=>UiLocalization.Text("Resource cache"),"recording-catalogue"=>UiLocalization.Text("Example catalogue"),"recording-details"=>UiLocalization.Text("Recording details"),"recordings"=>UiLocalization.Text("Host recordings"),"scan"=>UiLocalization.Text("Scan QR code"),"connecting"=>UiLocalization.Text("Connecting"),"manual"=>UiLocalization.Text("Manual connection"),"pin"=>UiLocalization.Text("Enter PIN"),"connection-error"=>UiLocalization.Text("Could not connect"),_=>"Rerun XR"};
            chromeRoot.GetComponent<RerunPanelChrome>().Title.text=title;chromeRoot.GetComponent<RerunPanelChrome>().Title.fontSize=22;
            if(target=="home")
            {
                message.rectTransform.anchoredPosition=new Vector2(0,50);message.rectTransform.sizeDelta=new Vector2(660,28);message.alignment=TextAnchor.MiddleCenter;
            }
            else
            {
                message.rectTransform.anchoredPosition=new Vector2(0,size.y/2-88);message.rectTransform.sizeDelta=new Vector2(660,72);
            }
        }
        public void CloseMenu(){CancelOpening();AbortOperation();Release();if(!Application.isPlaying){gameObject.SetActive(false);return;}menuClosing=true;if(GetComponent<MotionSystem>() is MotionSystem driver)driver.requested=false;else gameObject.SetActive(false);}
        void AbortOperation(){generation++;operation?.Cancel();busy=false;scanner?.Cancel();}
        void NavigateHome(){CancelOpening();if(page=="recordings"&&recordingBrowser?.Invoke()?.Pending==true)cancelRecording?.Invoke();AbortOperation();navigation.Clear();Show("home");}
        void GoBack()
        {
            if(openingLocal){CancelOpening();navigation.Clear();Show("home");return;}
            if(page=="recordings"&&recordingBrowser?.Invoke()?.Pending==true)cancelRecording?.Invoke();
            AbortOperation();var target=navigation.Count>0?navigation.Pop():"home";navigatingBack=true;
            try{Show(target);}finally{navigatingBack=false;}
        }
        void AddMainMenuControl(Action action=null)
        {
            chromeRoot.GetComponent<PanelWindowController>().SetBackAction(action??GoBack);
        }
        public void ShowConnectionOptions(){Reopen();Show("connect");}
        void HeroImage()
        {
            var texture=Resources.Load<Texture2D>("RerunXR/Brand/MenuHero");if(texture==null)return;
            var obj=new GameObject("Rerun robot arm banner",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));obj.transform.SetParent(content,false);
            var image=obj.GetComponent<RawImage>();image.texture=texture;image.raycastTarget=false;
            var rect=obj.GetComponent<RectTransform>();rect.anchoredPosition=new Vector2(0,148);rect.sizeDelta=new Vector2(660,156);
            float fraction=(156f/660)/(texture.height/(float)texture.width);image.uvRect=new Rect(0,(1-fraction)*.5f,1,fraction);
            MenuSpatialImage.Attach(image,()=>reducedMotion?.Invoke()??false);
            pageObjects.Add(obj);
        }
        void Show(string target)
        {
            if(target!=page&&!navigatingBack)navigation.Push(page);
            if(target=="recording-catalogue"||target=="recording-details")target="local-library";
            if(target=="pin-hosts"||target=="relay")target="pin";ClearPage();page=target;pageFadeStarted=PresentationTime.Now;SetPageLayout(target);
            if(target!="scan"&&scanner.State!=CameraScanState.Stopped)scanner.Cancel();
            if(target=="home"&&tourWelcome)DrawTourWelcome();
            else if(target=="home")
            {
                DrawHomeGallery();
            }
            else if(target=="connect")
            {
                SetMessage(UiLocalization.Text("Scan the computer’s QR code, or connect using its PIN."));
                Button("scan",UiLocalization.Text("Scan QR code"),new Rect(-330,108,660,100),()=>{Show("scan");scanner.Begin();});
                Button("pin-connect",UiLocalization.Text("Enter PIN"),new Rect(-330,-8,660,76),()=>{input="pin";Show("pin");});
                Button("manual",UiLocalization.Text("Enter address instead"),new Rect(-330,-100,660,64),()=>{input="host";Show("manual");});
                if(recordingBrowser?.Invoke()?.HasCatalog==true)Button("host-recordings",UiLocalization.Text("Host recordings"),new Rect(-330,-184,660,64),ShowRecordings);

            }
            else if(target=="pin-hosts"){SetMessage(UiLocalization.Text("Choose your computer, then enter its PIN."));Button("manual",UiLocalization.Text("Enter computer address"),new Rect(-330,144,660,64),()=>{input="host";Show("manual");});DrawHosts();}
            else if(target=="local-library")DrawLocalLibrary();
            else if(target=="data-credits")DrawDataCredits();
            else if(target=="data-credit")DrawDataCredit();
            else if(target=="recordings")DrawRecordings();
            else if(target=="resource-cache")DrawResourceCache();
            else if(target=="panels")DrawPanels();
            else if(target=="recent-hosts")DrawRecentHosts();
            else if(target=="settings"){DrawSettings();}
            else if(target=="interaction-mode"){DrawInteractionModes();}
            else if(target=="manual"||target=="pin")
            {
                input=target=="pin"?"pin":"host";
                SetMessage(UiLocalization.Text(target=="pin"?"Enter the six-digit PIN shown on the computer.":"Enter the computer address. No PIN is needed."));
                if(target=="manual")DrawInlineHosts();
                Button(target=="pin"?"pin-field":"host-field",UiLocalization.Text(target=="pin"?"PIN: ":"Address: ")+(target=="pin"?pin:host),new Rect(-400,190,800,64),()=>{});
                entry=Label(input=="host"?host:pin,new Rect(-400,44,input=="host"?620:800,60),true);Keyboard();
                Button("connect-host",UiLocalization.Text("Connect"),new Rect(-400,-410,800,64),()=>StartConnection(target=="pin"));
            }
            else if(target=="scan")
            {
                SetMessage(UiLocalization.Text("Allow camera access, then scan the computer’s QR code."));
                var well=RerunPanelChrome.Surface(content,"Camera frame",new Rect(-200,-190,400,400),theme.title,12);pageObjects.Add(well.gameObject);
                var guide=new GameObject("QR guide",typeof(RectTransform),typeof(CanvasRenderer),typeof(ActionIconGraphic));guide.transform.SetParent(content,false);guide.GetComponent<RectTransform>().sizeDelta=new Vector2(80,80);guide.GetComponent<ActionIconGraphic>().Shape=ActionIconGraphic.Glyph.Qr;guide.GetComponent<ActionIconGraphic>().color=theme.textSubdued;pageObjects.Add(guide);
                var obj=new GameObject("Camera preview",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));obj.transform.SetParent(content,false);preview=obj.GetComponent<RawImage>();var r=obj.GetComponent<RectTransform>();r.anchoredPosition=new Vector2(0,10);r.sizeDelta=new Vector2(400,400);preview.color=Color.white;preview.enabled=false;pageObjects.Add(obj);
            }
            else if(target=="connecting")
            {
                message.rectTransform.anchoredPosition=new Vector2(0,40);message.rectTransform.sizeDelta=new Vector2(660,280);message.alignment=TextAnchor.MiddleCenter;message.fontSize=22;SetMessage(UiLocalization.Text("Connecting to the computer…"));
                Button("cancel",UiLocalization.Text("Cancel connection"),new Rect(-330,-300,660,64),GoBack);
            }

            if(target=="connection-error")
            {
                Button("connection-retry",UiLocalization.Text("Retry"),new Rect(-330,-120,660,64),()=>{if(lastTarget!=null)FoundCode(lastTarget);else StartConnection(lastLookupPin);});
                Button("scan-retry",UiLocalization.Text("Scan again"),new Rect(-330,-208,660,64),()=>{LastFailure=null;Show("scan");scanner.Begin();});
                Button("pin-retry",UiLocalization.Text("Enter PIN"),new Rect(-330,-296,660,64),()=>{LastFailure=null;input="pin";Show("pin");});
            }
            Release();LayoutDescription();
            chromeRoot.GetComponent<PanelWindowController>().SetBackAction(target=="home"?null:GoBack);
        }
        void RefreshLanguage(){if(!isActiveAndEnabled)return;if(page=="recovery"){ShowRecovery(visibleRecoveryPhase,UiLocalization.Text(recoveryStatus));return;}var status=message.text;Show(page);if(page=="connecting")SetMessage(UiLocalization.Relocalize(status));}
        void DrawSettings()
        {
                Button("background",WorkspacePassthrough.BlackBackground?UiLocalization.Text("Background: Gradient"):UiLocalization.Text("Background: Passthrough"),new Rect(-330,-92,660,64),()=>{WorkspacePassthrough.BlackBackground=!WorkspacePassthrough.BlackBackground;Show("settings");});
            var preferences=UnityWorkspacePreferences.Current;
            SetMessage((settingsContext?.Invoke()??UiLocalization.Text("No recording open"))+(preferences.Diagnostic==null?"":"\n"+preferences.Diagnostic));
            Button("reset-all",UiLocalization.Text("Reset all layouts"),new Rect(-330,60,660,64),()=>{resetAll?.Invoke();Show("settings");});
            Button("resource-cache",UiLocalization.Text("Resource cache"),new Rect(-330,-16,660,64),()=>Show("resource-cache"));
            Button("interaction-mode",UiLocalization.Format("Interaction: {0}",InteractionModeSettings.Caption(InteractionModeSettings.Mode)),new Rect(-330,-168,660,64),()=>Show("interaction-mode"));
            Button("language",UiLocalization.Format(UiLocalization.Text("Language: {0}"),UiLocalization.PreferenceCaption),new Rect(-330,-300,660,64),()=>{UiLocalization.SetPreference((UiLanguagePreference)(((int)UiLocalization.Preference+1)%3));Show("settings");});
        }
        void DrawInteractionModes()
        {
            void Option(string name, InteractionMode mode, float y)
            {
                var caption = InteractionModeSettings.Caption(mode);
                if (InteractionModeSettings.Mode == mode)
                    caption = UiLocalization.Format("{0} (selected)", caption);
                Button(name, caption, new Rect(-330, y, 660, 64), () =>
                {
                    InteractionModeSettings.Mode = mode;
                    GoBack();
                });
            }

            Option("interaction-both", InteractionMode.Both, 60);
            Option("interaction-eye", InteractionMode.EyePinchOnly, -16);
            Option("interaction-hand", InteractionMode.HandControllerOnly, -92);
        }
        void DrawRecentHosts()
        {
            var preferences=UnityWorkspacePreferences.Current;SetMessage(UiLocalization.Text("Manage previously connected hosts."));
            Label(UiLocalization.Text("Recent hosts"),new Rect(-330,40,480,44));ReloadRecent();int pages=Math.Max(1,(recent.Count+1)/2);recentPage=Math.Min(recentPage,pages-1);
            for(int i=0;i<2&&recentPage*2+i<recent.Count;i++)
            {
                var origin=recent[recentPage*2+i];Label(origin.Authority,new Rect(-330,-40-i*76,480,64),true);
                Button("forget-"+i,UiLocalization.Text("Forget"),new Rect(166,-40-i*76,164,64),()=>{preferences.ForgetHost(origin.AbsoluteUri);ReloadRecent();Show("recent-hosts");});
            }
            if(recent.Count==0)Label(UiLocalization.Text("No saved hosts."),new Rect(-330,-40,660,64));
            if(recent.Count>2)Button("recent-page",UiLocalization.Text("More"),new Rect(166,40,164,44),()=>{recentPage=(recentPage+1)%pages;Show("recent-hosts");});
            Button("forget-all",UiLocalization.Text("Forget all hosts"),new Rect(8,-212,322,64),()=>{preferences.ForgetHosts();ReloadRecent();recentPage=0;Show("recent-hosts");});

        }
        void DrawPanels()
        {
            SetMessage(UiLocalization.Text("Restore or show a panel. Closing a panel keeps the recording open."));
            if(presentationAvailable?.Invoke()!=true){SetMessage(UiLocalization.Text("No recording is open."));var hint=Label(UiLocalization.Text("Open a local replay or connect to a host to manage panels."),new Rect(-300,-40,600,100));hint.alignment=TextAnchor.MiddleCenter;return;}
            var windows=PanelWindowController.Windows.Where(w=>w!=null&&!w.Standalone&&(w.Closed||w.Minimized||(w.Target?.GetComponent<Canvas>()?.enabled??false))).ToArray();
            int pages=Math.Max(1,(windows.Length+3)/4);panelPage=Math.Min(panelPage,pages-1);
            for(int i=0;i<4&&panelPage*4+i<windows.Length;i++)
            {
                var window=windows[panelPage*4+i];Button("panel-"+(panelPage*4+i),window.Title+(window.Closed?UiLocalization.Text(" · Closed"):window.Minimized?UiLocalization.Text(" · Minimized"):UiLocalization.Text(" · Open")),new Rect(-330,144-i*76,660,64),()=>{window.Open();CloseMenu();});
            }
            if(windows.Length==0)Label(UiLocalization.Text("Open a recording to see its panels."),new Rect(-330,100,660,64));
            if(pages>1){Button("panels-previous",UiLocalization.Text("Previous"),new Rect(-330,-300,220,64),()=>{panelPage=(panelPage+pages-1)%pages;Show("panels");});Label((panelPage+1)+" / "+pages,new Rect(-94,-300,188,64));Button("panels-next",UiLocalization.Text("Next"),new Rect(110,-300,220,64),()=>{panelPage=(panelPage+1)%pages;Show("panels");});}
        }
        int panelPage;
        void DrawHosts()
        {
            Label(UiLocalization.Text("LAN and recent hosts"),new Rect(-330,40,660,44));var lan=Discovered;
            var hosts=lan.Select(item=>(Name:item.Name,Origin:item.Origin)).Concat(recent.Where(uri=>!lan.Any(item=>item.Origin==uri)).Select(uri=>(Name:"Recent",Origin:uri))).ToArray();
            int pages=Math.Max(1,(hosts.Length+2)/3);discoveredPage=Math.Min(discoveredPage,pages-1);
            for(int i=0;i<3&&discoveredPage*3+i<hosts.Length;i++)
            {
                var candidate=hosts[discoveredPage*3+i];Button("host-"+i,candidate.Name+" · "+candidate.Origin.Authority,new Rect(-330,-40-i*76,660,64),()=>{FoundCode(ConnectionTarget.FromAddress(candidate.Origin.Authority));});
            }
            if(hosts.Length==0)Label(discovery.UnavailableReason??UiLocalization.Text("Looking for hosts…"),new Rect(-330,-60,660,84));
            if(hosts.Length>3){Button("previous-hosts",UiLocalization.Text("Previous"),new Rect(-330,-300,210,64),()=>{discoveredPage=(discoveredPage+pages-1)%pages;Show("pin-hosts");});Button("next-hosts",UiLocalization.Text("Next"),new Rect(-104,-300,210,64),()=>{discoveredPage=(discoveredPage+1)%pages;Show("pin-hosts");});}
            if(recordingBrowser?.Invoke()?.HasCatalog==true)Button("recordings",UiLocalization.Text("Host recordings"),new Rect(122,-300,208,64),ShowRecordings);
        }
        void DrawInlineHosts(){var hosts=Discovered.Take(2).ToArray();for(int i=0;i<hosts.Length;i++){var candidate=hosts[i];Button("host-"+i,candidate.Name,new Rect(-400+i*408,282,392,64),()=>{FoundCode(ConnectionTarget.FromAddress(candidate.Origin.Authority));});}if(hosts.Length==0)Label(UiLocalization.Text("Enter an address, or wait for a nearby computer."),new Rect(-400,282,800,52));}
        void Keyboard()
        {
            if(input=="pin")
            {
                for(int digit=0;digit<=9;digit++){var value=(char)('0'+digit);int row=digit==0?3:(digit-1)/3,column=digit==0?1:(digit-1)%3;Button("key-"+value,value.ToString(),new Rect(-168+column*116,-32-row*72,104,64),()=>Edit(value));}
            }
            else
            {
                var rows=symbolKeyboard?new[]{"1234567890",":.-[]/_~%","+?#=&@","()"}:new[]{"1234567890","qwertyuiop","asdfghjkl","zxcvbnm.-"};float cell=80;
                Button("keyboard-mode",symbolKeyboard?"ABC":UiLocalization.Text("Symbols"),new Rect(240,44,160,64),()=>{symbolKeyboard=!symbolKeyboard;Show("manual");});
                for(int row=0;row<rows.Length;row++)for(int column=0;column<rows[row].Length;column++)
                {var value=rows[row][column];Button("key-"+value,value.ToString(),new Rect(-400+(symbolKeyboard?(800-cell*rows[row].Length)*.5f:row==2?cell*.25f:row==3?cell*.75f:0)+column*cell,-32-row*72,cell-8,64),()=>Edit(value));}
            }
            Button("erase",UiLocalization.Text("Backspace"),new Rect(-400,-330,256,64),()=>{if(input=="host"&&host.Length>0)host=host.Substring(0,host.Length-1);if(input=="pin"&&pin.Length>0)pin=pin.Substring(0,pin.Length-1);RefreshEntry();});
            Button("clear",UiLocalization.Text("Clear"),new Rect(-128,-330,256,64),()=>{if(input=="host")host="";else pin="";RefreshEntry();});
            Button("paste-field",UiLocalization.Text("Paste"),new Rect(144,-330,256,64),()=>{var text=GUIUtility.systemCopyBuffer??"";if(input=="host"&&text.Length<=512&&!text.Any(char.IsControl))host=text.Trim();else if(input=="pin"&&text.Length==6&&text.All(c=>c>='0'&&c<='9'))pin=text;RefreshEntry();});
        }
        void Edit(char value){if(busy)return;if(input=="host"&&host.Length<253)host+=value;else if(input=="pin"&&pin.Length<6&&value>='0'&&value<='9')pin+=value;RefreshEntry();}
        void RefreshEntry(){if(entry!=null)entry.text=input=="host"?host:pin;}
        void PasteCode()
        {
            try{FoundCode(ConnectionTarget.Parse(GUIUtility.systemCopyBuffer??""));}catch(ArgumentException){SetMessage(UiLocalization.Text("No valid computer address is on the clipboard. Scan its QR code or enter its PIN."));}
        }
        ConnectionTarget lastTarget;bool lastLookupPin=true;
        async void StartConnection(bool lookupPin)
        {
            if(busy)return;
            if(lookupPin&&(pin.Length!=6||!pin.All(c=>c>='0'&&c<='9'))){LastFailure=new ArgumentException("Enter the six-digit PIN.");SetMessage(UiLocalization.Text("Enter the computer’s six-digit PIN."));return;}
            var version=BeginOperation(TimeSpan.FromSeconds(15));lastTarget=null;lastLookupPin=lookupPin;
            Show("connecting");SetMessage(UiLocalization.Text(lookupPin?"Finding the computer…":"Connecting to the computer…"));
            try
            {
                ConnectionTarget target;
                if(lookupPin){using var resolver=new PinRelayResolver();target=await resolver.ResolveAsync(pin,operation.Token);}else target=ConnectionTarget.FromAddress(host);
                if(version!=generation)return;
                lastTarget=target;operation.CancelAfter(TimeSpan.FromSeconds(10));SetMessage(UiLocalization.Text("Connecting to the computer…"));
                await connect(target,operation.Token);
                if(version!=generation)return;
                Remember(target);busy=false;FinishConnection();
            }
            catch(Exception error){ConnectionFailed(version,error);}
        }
        public void ConnectCode(ConnectionTarget target){CancelOperation();FoundCode(target);}
        async void FoundCode(ConnectionTarget target)
        {
            if(busy)return;var version=BeginOperation(TimeSpan.FromSeconds(10));lastTarget=target;Show("connecting");SetMessage(UiLocalization.Text("Connecting to the computer…"));
            try
            {
                await connect(target,operation.Token);
                if(version!=generation)return;
                Remember(target);busy=false;FinishConnection();
            }
            catch(Exception error){ConnectionFailed(version,error);}
        }
        void ConnectionFailed(int version,Exception error)
        {
            if(version!=generation)return;
            busy=false;LastFailure=error;Show("connection-error");
            SetMessage(UiLocalization.Text(error is OperationCanceledException?"Connection timed out. Check the computer and Wi-Fi, then retry.":"Could not connect: ")+ (error is OperationCanceledException?"":error.Message));
        }
        void Remember(ConnectionTarget target){UnityWorkspacePreferences.Current.RememberHost(target.HttpOrigin.AbsoluteUri);ReloadRecent();}
        int BeginOperation(TimeSpan? timeout=null){int version=++generation;LastFailure=null;operation?.Cancel();operation?.Dispose();operation=new CancellationTokenSource(timeout??TimeSpan.FromSeconds(10));busy=true;return version;}
        void CancelOperation(){AbortOperation();navigation.Clear();navigatingBack=true;try{Show("home");}finally{navigatingBack=false;}}
        public void ReportFailure(string reason){Reopen();SetMessage(reason);}
        public void Reopen(){bool opening=!Visible||menuClosing;CancelOpening();SetNarrativeSuppressed(false);menuClosing=false;ReloadRecent();CancelOperation();gameObject.SetActive(true);chromeRoot?.GetComponent<PanelWindowController>()?.Open();if(opening)GetComponent<MotionSystem>()?.RestartReveal();}
        void Update()
        {

            RefreshRecordingPage();
            if(page=="scan"&&preview!=null){preview.texture=scanner.Preview;preview.enabled=scanner.Preview!=null;if(preview.texture!=null){float ratio=(float)preview.texture.width/Mathf.Max(1,preview.texture.height);preview.rectTransform.sizeDelta=ratio>=1?new Vector2(400,400/ratio):new Vector2(400*ratio,400);}}
            if(page=="connect"&&PresentationTime.Now>=nextDiscovery){nextDiscovery=PresentationTime.Now+2;var signature=string.Join("|",Discovered.Select(item=>item.Id+item.Origin));if(signature!=discoverySignature){discoverySignature=signature;Show("connect");}}
        }
        public bool TryDistance(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(!Interactive)return false;var local=transform.InverseTransformPoint(ray.origin);var direction=transform.InverseTransformVector(ray.direction);if(Mathf.Abs(direction.z)<1e-6f)return false;var t=-local.z/direction.z;if(t<0)return false;var point=local+direction*t;if(!GetComponent<RectTransform>().rect.Contains(new Vector2(point.x,point.y)))return false;distance=Vector3.Distance(ray.origin,transform.TransformPoint(point));return true;
        }
        public bool RaycastDistance(Ray ray,out float distance)=>TryDistance(ray,out distance);
        public bool NearSurface(Vector3 point){var local=transform.InverseTransformPoint(point);return Interactive&&Mathf.Abs(Vector3.Dot(point-transform.position,transform.forward))<.012f&&GetComponent<RectTransform>().rect.Contains(new Vector2(local.x,local.y));}
        public bool Pointer(Ray ray,bool pressed,bool held)
        {
            if(!TryDistance(ray,out _)){if(!held)Release();return false;}var local=content.InverseTransformPoint(ray.origin);var direction=content.InverseTransformVector(ray.direction);var hit=local+direction*(-local.z/direction.z);var target=controls.FirstOrDefault(control=>control.Enabled&&control.Rect.Contains(new Vector2(hit.x,hit.y)));
            foreach(var control in controls)control.Background.color=control==target?(held?theme.selection:theme.hover):IdleColor(control);
            if(pressed&&target!=null){target.Action();Captured=Interactive&&held;}if(!held)Captured=false;return true;
        }
        public void UpdateHover(IReadOnlyList<ControlHover.Pointer> pointers)
        {
            foreach (var control in controls)
            {
                if (control?.Background == null) continue;
                bool hovered = false;
                bool pressed = false;
                if (control.Enabled)
                {
                    foreach (var pointer in pointers)
                    {
                        if (!TryDistance(pointer.Ray, out var distance) || distance > pointer.Nearest + .002f)
                            continue;
                        var local = content.InverseTransformPoint(pointer.Ray.origin);
                        var direction = content.InverseTransformVector(pointer.Ray.direction);
                        if (Mathf.Abs(direction.z) < 1e-6f) continue;
                        var hit = local + direction * (-local.z / direction.z);
                        if (!control.Rect.Contains(new Vector2(hit.x, hit.y))) continue;
                        hovered = true;
                        pressed |= pointer.Held;
                    }
                }
                control.Background.color = pressed ? theme.selection : hovered ? theme.hover : IdleColor(control);
            }
        }
        Color IdleColor(Control control)=>control.Name=="host-field"&&input=="host"||control.Name=="pin-field"&&input=="pin"?theme.selection:theme.title;
        public void Release(){Captured=false;foreach(var control in controls)if(control?.Background!=null)control.Background.color=IdleColor(control);}
        void OnDisable(){CancelOpening();openingLocal=false;Captured=false;generation++;operation?.Cancel();busy=false;scanner?.Cancel();}
        void OnDestroy(){UiLocalization.Changed-=RefreshLanguage;operation?.Cancel();operation?.Dispose();discovery?.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR
            try{multicastLock?.Call("release");}catch(Exception){}multicastLock?.Dispose();
#endif
        }
    }
}
