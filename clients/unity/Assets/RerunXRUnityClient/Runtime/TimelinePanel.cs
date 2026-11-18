using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>World-space controls. The thumb follows time facts; pointer input only sends requests.</summary>
    public sealed partial class TimelinePanel : MonoBehaviour
    {
        public enum Control { None, Previous, Next, Rail, Timeline, Hide, Play, Speed, Reduced, Views, Follow, Connect, Network, ZoomIn, ZoomOut, PanLeft, PanRight, FullRange, FitActivity, Loop, SubjectPin, MainMenu }
        public static readonly Vector2 PanelSize = new Vector2(960, 290);
        public static readonly Rect PanelRect = new Rect(-480, -145, 960, 290);
        public static readonly Rect PreviousRect = new Rect(0,0,0,0);
        public static readonly Rect NextRect = new Rect(0,0,0,0);
        public static readonly Rect RailRect = new Rect(-460,-48,920,60);
        public static readonly Rect TimelineRect = new Rect(0,0,0,0);
        public static readonly Rect PlayRect = new Rect(-460,20,160,60);
        public static readonly Rect LoopRect = new Rect(-292,20,60,60);
        public static readonly Rect SpeedRect = new Rect(-224,20,120,60);
        public static readonly Rect FollowRect = new Rect(-96,20,100,60);
        public static readonly Rect ReducedRect = new Rect(10000,10000,0,0);
        public static readonly Rect NetworkRect = new Rect(10000,10000,0,0);
        public static readonly Rect ConnectRect = new Rect(10000,10000,0,0);
        public static readonly Rect MainMenuRect = new Rect(288,20,172,60);
        public static readonly Rect HideRect = new Rect(0,0,0,0);
        public static readonly Rect StatusRect = new Rect(-460,-94,450,32);
        public static readonly Rect TimeRect = new Rect(0,-94,460,32);
        public static IEnumerable<KeyValuePair<Control,Rect>> ControlBounds
        {
            get
            {
                yield return new KeyValuePair<Control,Rect>(Control.Loop,LoopRect);
                yield return new KeyValuePair<Control,Rect>(Control.Rail,RailRect);
                yield return new KeyValuePair<Control,Rect>(Control.Play,PlayRect);yield return new KeyValuePair<Control,Rect>(Control.Speed,SpeedRect);
                yield return new KeyValuePair<Control,Rect>(Control.Follow,FollowRect);
                yield return new KeyValuePair<Control,Rect>(Control.SubjectPin,SubjectPinRect);
                yield return new KeyValuePair<Control,Rect>(Control.MainMenu,MainMenuRect);
            }
        }
        public bool Captured { get; private set; }
        public bool Rendering => GetComponent<Canvas>().enabled;
        public bool Interactive => GetComponent<Canvas>().enabled&&(!Application.isPlaying||GetComponent<PanelReveal>()==null||GetComponent<PanelReveal>().Interactive)&&PanelWindowController.AllowsContent(transform)&&owner != null && (!CompactWrist||owner.GetComponent<WristTimeline>()?.EligibleForPresentation==true) && (owner.Ready||owner.NetworkRecovery) && opacity.alpha > .8f;
        public bool CompactWrist;RoundedPanelGraphic compactBackground;
        public Rect EffectiveRect=>CompactWrist?new Rect(-500,-160,1000,320):PanelRect;
        WorkspacePresenter owner;
        RerunTheme theme;
        CanvasGroup opacity;
        Text timeline, time, status;
        Graphic previous, next, fill, thumb, requestedThumb, presentedThumb, cursor, play, speed, reduced;
        float lastRailFraction;
        Image playIcon;
        RerunPanelChrome chrome;
        TimelineDensityGraphic densityGraph;
        Graphic connectButton,networkButton; Text networkText;
        string highlightTimeline;
        TimelineRange? densityHighlight;
        public TimelineDensityGraphic DensityGraph => densityGraph;
        Text playText, speedText, reducedText, followText;
        Graphic follow,loop;
        Graphic mainMenuButton;
        Text mainMenuCaption;
        bool MainMenuAvailable=>owner.Ready&&owner.Onboarding?.Restricted!=true&&
            owner.ConnectionWizard?.OpeningRecording!=true&&owner.ConnectionWizard?.PresentationOpen!=true;
        Control active, hover;
        Font font;
        readonly List<Graphic> activityBands = new List<Graphic>();

        public void Initialize(WorkspacePresenter presenter, CanvasGroup group)
        {
            owner = presenter; theme = presenter.theme; opacity = group;
            font = theme.BodyFont;
            if(CompactWrist){InitializeWrist();return;}
            GetComponent<RectTransform>().sizeDelta = PanelSize;
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Play,UiLocalization.Text("REPLAY"),PanelSize);
            timeline = chrome.Title;
            networkButton=Surface("Network bitrate",NetworkRect,theme.title);networkText=Label("Network bitrate text","Net:120 Mbps",NetworkRect,18,TextAnchor.MiddleCenter);
            connectButton=Surface("Connect host",ConnectRect,theme.title);Label("Connect host text",UiLocalization.Text("Connect"),ConnectRect,18,TextAnchor.MiddleCenter);
            reduced=Surface("Reduced motion",ReducedRect,theme.title);reducedText=Label("Reduced motion text",UiLocalization.Text("Reduced motion: off"),ReducedRect,18,TextAnchor.MiddleCenter);
            time = Label("Time", "", TimeRect, 18, TextAnchor.MiddleRight);
            time.font=theme.MonoFont;
            play = Surface("Play pause", PlayRect, theme.title); playIcon=RerunPanelChrome.Icon(transform,PanelIcon.Play,new Rect(PlayRect.x+12,PlayRect.center.y-12,24,24),theme.textStrong); playText = Label("Play text", UiLocalization.Text("Play"), new Rect(PlayRect.x+42,PlayRect.y,PlayRect.width-46,PlayRect.height), 18, TextAnchor.MiddleCenter);
            loop=Surface("Loop recording",LoopRect,theme.title);InfinityGraphic.Add(transform,RerunPanelChrome.Inset(LoopRect,16),theme.text);
            speed = Surface("Replay speed", SpeedRect, theme.title); speedText = Label("Speed text", "1x", SpeedRect, 18, TextAnchor.MiddleCenter);
            follow=Surface("Follow live",FollowRect,theme.title);followText=Label("Follow live text",UiLocalization.Text("Live"),FollowRect,18,TextAnchor.MiddleCenter);
            InitializeSubjectPin(SubjectPinRect,24,1.4f,48);
            mainMenuButton=UiButton.Create(transform,"Main menu",MainMenuRect,UiLocalization.Text("Main menu"),theme,out mainMenuCaption);
            RefreshMainMenu();
            status = Label("Status", "", StatusRect, 18);
            InitializeRail(RailRect);
            var densityObject=new GameObject("Source timeline density",typeof(RectTransform),typeof(CanvasRenderer),typeof(TimelineDensityGraphic));densityObject.transform.SetParent(transform,false);
            var densityRect=densityObject.GetComponent<RectTransform>();densityRect.anchorMin=Vector2.zero;densityRect.anchorMax=Vector2.one;densityRect.offsetMin=Vector2.zero;densityRect.offsetMax=Vector2.zero;
            densityGraph=densityObject.GetComponent<TimelineDensityGraphic>();
            cursor = Surface("Pointer", new Rect(-3, -3, 6, 6), theme.selection); cursor.gameObject.SetActive(false);
        }
        double nextLayerRequest;
        readonly Dictionary<GameObject,bool> layerHidden=new Dictionary<GameObject,bool>();
        public bool LayerNavigation=>Layers!=null;
        TensorPanelRenderer Layers=>owner?.VolumeLayers;
        public void Refresh()
        {
            if (owner == null) return;
            if(Layers==null&&layerHidden.Count>0){foreach(var item in layerHidden)if(item.Key!=null)item.Key.SetActive(item.Value);layerHidden.Clear();}
            if(CompactWrist){RefreshWrist();return;}
            RefreshMainMenu();
            if(Layers is TensorPanelRenderer layer){RefreshLayers(layer);return;}
            densityGraph.gameObject.SetActive(true);
            var definition = owner.Session?.ActiveTimeline;
            timeline.text = definition == null ? UiLocalization.Text("Timeline") : UiLocalization.Text("Timeline · ")+(definition.IsNavigation?definition.navigation.label:definition.name);
            time.text = definition == null ? "" : definition.IsNavigation?UiLocalization.Text("No recorded temporal samples"):definition.time_type == "temporal"
                ? "+" + (((decimal)owner.Session.Timeline.Current.t-definition.range[0])/1_000_000_000m).ToString("0.000", CultureInfo.InvariantCulture) + " s"
                : "tick " + owner.Session.Timeline.Current.t.ToString("N0", CultureInfo.InvariantCulture);
            status.text=owner.Session==null?"":owner.Session.Scene.Representations.Select(e=>e.entity_idx).Distinct().Count()+UiLocalization.Text(" entities");
            if(owner.LoadStatusText.Length>0)status.text+=" · "+owner.LoadStatusText;
            networkText.text=owner.NetworkButtonText;networkButton.color=Tint(Control.Network);
            status.color=owner.LoadReduced?theme.warning:theme.text;
            var playbackRequested=owner.TimelinePlayingIntent;
            playText.text = definition?.IsNavigation==true?UiLocalization.Text("Static"):playbackRequested ? UiLocalization.Text("Pause") : UiLocalization.Text("Play");
            playIcon.sprite=theme.Icon(playbackRequested?PanelIcon.Pause:PanelIcon.Play);
            reducedText.text=owner.ReducedMotion?UiLocalization.Text("Reduced motion: on"):UiLocalization.Text("Reduced motion: off");
            reduced.color=owner.ReducedMotion?theme.selection:Tint(Control.Reduced);
            chrome.SetState(hover!=Control.None,Captured);
            speedText.text = definition?.IsNavigation==true?UiLocalization.Text("UI only"):(owner.Session?.Timeline.Current.speed ?? 1).ToString("0.#", CultureInfo.InvariantCulture) + "x >";
            var live=LiveSourceCatalog.Negotiated(owner.Session?.Hello);follow.gameObject.SetActive(live);followText.gameObject.SetActive(live);
            followText.text=owner.Session?.Timeline.Current.mode=="follow_live"?UiLocalization.Text("Live ✓"):UiLocalization.Text("Live");follow.color=owner.Session?.Timeline.Current.mode=="follow_live"?theme.selection:Tint(Control.Follow);
            RefreshSubjectPin(owner.SubjectPinControlAvailable);
            loop.color=owner.TimelineLoopEnabled?theme.selection:Tint(Control.Loop);
            play.color = Tint(Control.Play); speed.color = Tint(Control.Speed);
            RefreshRail();var requested=owner.RequestedCursor;
            if(requested.HasValue)status.text=UiLocalization.Text("Seeking… ")+status.text;
            if(definition!=null&&definition.time_type=="temporal")
            {
                try{var date=System.DateTimeOffset.FromUnixTimeMilliseconds(owner.Session.Timeline.Current.t/1000000);time.text=date.ToLocalTime().ToString("HH:mm:ss",CultureInfo.InvariantCulture)+" · "+time.text;}
                catch(System.ArgumentOutOfRangeException){}
            }
            RefreshDensity(definition);
            RefreshActivity(definition);
            if(connectButton!=null)connectButton.color=Tint(Control.Connect);

        }
        /// <summary>Visual range highlighting; this does not create a server playback loop.</summary>
        public void SetDensityHighlight(long start,long end) {densityHighlight=new TimelineRange(start,end);highlightTimeline=owner.Session?.ActiveTimeline?.name;}
        public void ClearDensityHighlight() {densityHighlight=null;highlightTimeline=null;}
        void RefreshDensity(TimelineDefinition definition)
        {
            var available=definition!=null&&owner.Session.Densities.TryGetValue(definition.name,out var _);
            densityGraph.gameObject.SetActive(available);fill.gameObject.SetActive(!available);
            if(!available){chrome.Metadata.text="";return;}
            var data=owner.Session.Densities[definition.name];
            var selected=densityHighlight.HasValue&&highlightTimeline==definition.name?densityHighlight.Value:owner.NavigationBounds;
            densityGraph.Configure(data,selected,new Rect(RailRect.x,RailRect.center.y-18,RailRect.width,36),theme,owner.NavigationBounds);
            chrome.Metadata.text=data.TotalCount.ToString("N0",CultureInfo.InvariantCulture)+UiLocalization.Text(" source rows")+(owner.HasAudioNavigation?UiLocalization.Text(" · derived audio extent"):"");
        }
        void RefreshActivity(TimelineDefinition definition)
        {
            var used=0;
            if(definition!=null && (string)owner.Session.Recording?["image_activity_timeline"]==definition.name && owner.Session.Recording?["image_activity"] is JArray streams)
            {
                foreach(var stream in streams)
                {
                    if(stream["ranges"] is not JArray ranges)continue;
                    foreach(var range in ranges)
                    {
                        if(used==128)break;
                        if(range is not JArray pair || pair.Count!=2 || pair[0].Type!=JTokenType.Integer || pair[1].Type!=JTokenType.Integer)continue;
                        var lo=System.Math.Max(owner.NavigationBounds.Start,pair[0].Value<long>());
                        var hi=System.Math.Min(owner.NavigationBounds.End,pair[1].Value<long>());
                        if(lo>hi)continue;
                        var start=(float)owner.NavigationBounds.Fraction(lo);var end=(float)owner.NavigationBounds.Fraction(hi);
                        var width=Mathf.Max(2,(end-start)*RailRect.width);
                        var left=Mathf.Min(RailRect.x+start*RailRect.width,RailRect.xMax-width);
                        if(activityBands.Count<=used)activityBands.Add(Surface("Recorded camera activity",new Rect(0,0,2,3),theme.warning));
                        var band=activityBands[used++];band.gameObject.SetActive(true);
                        SetRect(band.rectTransform,new Rect(left,RailRect.y+4,width,3));
                    }
                    if(used==128)break;
                }
            }
            for(var i=used;i<activityBands.Count;i++)activityBands[i].gameObject.SetActive(false);
        }
        void RefreshLayers(TensorPanelRenderer layer)
        {
            timeline.text=UiLocalization.Text("MRI layers");
            time.text=UiLocalization.Text("Layer ")+(layer.LayerIndex+1)+" / "+layer.LayerCount;
            status.text=UiLocalization.Text("Drag to explore the volume");
            foreach(var graphic in GetComponentsInChildren<Graphic>(true))
            {
                if(graphic==mainMenuButton||graphic==mainMenuCaption||graphic.transform.parent!=transform)continue;
                float row=graphic.rectTransform.anchoredPosition.y;
                if(row<20||row>80)continue;
                var obj=graphic.gameObject;
                if(!layerHidden.ContainsKey(obj))layerHidden.Add(obj,obj.activeSelf);
                obj.SetActive(false);
            }
            densityGraph.gameObject.SetActive(false);
            requestedThumb.gameObject.SetActive(false);
            presentedThumb.gameObject.SetActive(false);
            float fraction=layer.LayerCount<=1?0:layer.LayerIndex/(float)(layer.LayerCount-1);
            SetRect(fill.rectTransform,new Rect(railBounds.x,railBounds.center.y-3,railBounds.width*fraction,6));
            SetRect(thumb.rectTransform,new Rect(railBounds.x+railBounds.width*fraction-1,railBounds.center.y-20,2,40));
        }
        void RefreshMainMenu()
        {
            bool available=MainMenuAvailable;
            mainMenuButton.gameObject.SetActive(available);
            mainMenuCaption.gameObject.SetActive(available);
            mainMenuButton.color=Tint(Control.MainMenu);
        }
        void Update() { Refresh(); }
        Color Tint(Control control) => active == control ? theme.selection : hover == control ? theme.hover : theme.title;
        Control Hit(Vector2 p)
        {
            if(owner!=null&&!owner.Ready)return owner.NetworkRecovery?(NetworkRect.Contains(p)?Control.Network:ConnectRect.Contains(p)?Control.Connect:Control.None):Control.None;
            if(owner?.Session?.ActiveTimeline?.IsNavigation==true&&(PlayRect.Contains(p)||SpeedRect.Contains(p)||PreviousRect.Contains(p)||NextRect.Contains(p)||RailRect.Contains(p)))return Control.None;
            if(MainMenuAvailable&&MainMenuRect.Contains(p))return Control.MainMenu;
            if(ConnectRect.Contains(p))return Control.Connect;
            if (ReducedRect.Contains(p)) return Control.Reduced;
            if (FollowRect.Contains(p)&&LiveSourceCatalog.Negotiated(owner?.Session?.Hello)) return Control.Follow;
            if(SubjectPinButtonVisible&&owner.SubjectPinControlAvailable&&SubjectPinRect.Contains(p))return Control.SubjectPin;
            if(LoopRect.Contains(p))return Control.Loop;
            if (PlayRect.Contains(p)) return Control.Play;
            if (SpeedRect.Contains(p)) return Control.Speed;
            if (PreviousRect.Contains(p)) return Control.Previous;
            if(NetworkRect.Contains(p))return Control.Network;
            if (NextRect.Contains(p)) return Control.Next;
            if (RailRect.Contains(p)) return Control.Rail;
            return Control.None;
        }
        internal Control ControlAt(Ray ray)
        {
            if(!RaycastDistance(ray,out var distance))return Control.None;
            var local=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            if(Layers!=null)return HitLayers(local);
            return CompactWrist?HitWrist(local):Hit(local);
        }
        Control HitLayers(Vector2 local)
        {
            if(!CompactWrist&&MainMenuAvailable&&MainMenuRect.Contains(local))return Control.MainMenu;
            return railBounds.Contains(local)?Control.Rail:Control.None;
        }
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=0;
            return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&EffectiveRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool NearSurface(Vector3 worldPoint) => Interactive &&
            Mathf.Abs(Vector3.Dot(worldPoint - transform.position, transform.forward)) <= .012f &&
            EffectiveRect.Contains((Vector2)transform.InverseTransformPoint(worldPoint));
        public Control Pointer(Ray ray, bool pressed, bool held)
        {
            if(Layers is TensorPanelRenderer layer)return PointerLayers(ray,pressed,held,layer);
            if(CompactWrist)return PointerWrist(ray,pressed,held);
            if (!Interactive) { Release(); return Control.None; }
            var plane = new Plane(transform.forward, transform.position);
            var intersects = plane.Raycast(ray, out var distance) && distance >= 0 && distance <= 5;
            var local = intersects ? (Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)) : Vector2.zero;
            var inside = intersects && EffectiveRect.Contains(local);
            hover = inside ? Hit(local) : Control.None;
            cursor.gameObject.SetActive(inside);
            if (inside) cursor.rectTransform.anchoredPosition = local;
            if(PointerRail(ray,pressed,held,inside&&Hit(local)==Control.Rail))return pressed&&Captured?Control.Rail:Control.None;
            if (!held) { Captured = false; active = Control.None; return Control.None; }
            if (pressed && inside)
            {
                active = Hit(local); Captured = active != Control.None;
                ReplayTrace.Record(ReplayStage.PointerHit,owner.Session?.SourceGeneration??0,owner.Session?.QueryGeneration??0,value:(long)active);
                switch (active)
                {
                    case Control.Network: owner.CycleNetworkBudget();break;
                    case Control.Connect: owner.ShowConnectionWizard();break;
                    case Control.MainMenu: owner.ShowMainMenuFromRecording();return Control.MainMenu;
                    case Control.Reduced: owner.SetReducedMotion(!owner.ReducedMotion); break;
                    case Control.Follow: owner.ToggleFollowLive(); break;
                    case Control.SubjectPin: owner.ToggleSubjectPin(); break;
                    case Control.Loop: owner.ToggleTimelineLoop(); break;
                    case Control.Play: owner.CancelOpeningAutoplay();owner.TogglePlayback(); break;
                    case Control.Speed: owner.ChangePlaybackSpeed(); break;
                    case Control.Previous: owner.Scrub(-1); break;
                    case Control.Next: owner.Scrub(1); break;
                    case Control.Timeline: owner.NextTimeline(); break;
                    case Control.Hide: owner.Toggle(); break;
                }
                return active;
            }
            return Control.None;
        }
        Control PointerLayers(Ray ray,bool pressed,bool held,TensorPanelRenderer layer)
        {
            if(!Interactive){Release();return Control.None;}
            bool accepted=false;
            hover=Control.None;
            if(new Plane(transform.forward,transform.position).Raycast(ray,out var hit)&&hit>=0&&hit<=5)
            {
                var local=(Vector2)transform.InverseTransformPoint(ray.GetPoint(hit));
                hover=HitLayers(local);
                if(pressed&&!Captured&&hover==Control.MainMenu){owner.ShowMainMenuFromRecording();return Control.MainMenu;}
                if(pressed&&hover==Control.Rail){active=Control.Rail;Captured=true;accepted=true;}
                if(Captured&&active==Control.Rail&&(!held||PresentationTime.Seconds>=nextLayerRequest))
                {
                    layer.SelectLayer((local.x-railBounds.x)/railBounds.width);
                    nextLayerRequest=PresentationTime.Seconds+.1;
                }
            }
            if(!held){Captured=false;active=Control.None;}
            return accepted?Control.Rail:Control.None;
        }
        public void Release()
        {
            if(Captured&&active==Control.Rail&&Layers==null)owner?.FinishTimelineGesture();
            CancelGesture();
        }

        internal void CancelGesture()
        {
            active = hover = Control.None; Captured = false;
            if (cursor != null) cursor.gameObject.SetActive(false);
        }
        public Ray RayAt(Vector2 localPoint)
        {
            var target = transform.TransformPoint(new Vector3(localPoint.x, localPoint.y, 0));
            return new Ray(target - transform.forward * .3f, transform.forward);
        }
        Graphic Surface(string name, Rect rect, Color color)
        {
            var result=RerunPanelChrome.Surface(transform,name,rect,color,theme.radiusChip);
            if(name!="Rail"&&name!="Delivered position"&&name!="Authoritative cursor"&&name!="Requested cursor"&&name!="Presented cursor"&&name!="Pointer"){result.gameObject.AddComponent<RaisedButtonFeedback>().Theme=theme;result.gameObject.AddComponent<RadialHoverFeedback>().Initialize(theme,color);}
            return result;
        }
        Text Label(string name, string value, Rect rect, int size, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text)); go.transform.SetParent(transform, false);
            var text = go.GetComponent<Text>(); text.font = font; text.fontSize = size; text.color = theme.text;
            text.text = value; text.alignment = alignment; text.supportRichText = false; text.raycastTarget = false;
            SetRect(text.rectTransform, rect); return text;
        }
        static void SetRect(RectTransform transform, Rect rect) { transform.anchoredPosition = rect.center; transform.sizeDelta = rect.size; }
        void OnDisable() { Release(); }
    }
}
