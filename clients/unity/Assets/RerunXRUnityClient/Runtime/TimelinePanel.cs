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
    public sealed class TimelinePanel : MonoBehaviour
    {
        public enum Control { None, Previous, Next, Rail, Timeline, Hide, Play, Speed, Reduced, Views, Follow, Connect, Network, ZoomIn, ZoomOut, PanLeft, PanRight, FullRange, FitActivity }
        public static readonly Vector2 PanelSize = new Vector2(1200, 210);
        public static readonly Rect PanelRect = new Rect(-600, -105, 1200, 210);
        public static readonly Rect PreviousRect = new Rect(-580,-48,60,60);
        public static readonly Rect NextRect = new Rect(-512,-48,60,60);
        public static readonly Rect RailRect = new Rect(-444,-48,1024,60);
        public static readonly Rect TimelineRect = new Rect(-580,20,220,60);
        public static readonly Rect PlayRect = new Rect(-352,20,112,60);
        public static readonly Rect SpeedRect = new Rect(-232,20,100,60);
        public static readonly Rect FollowRect = new Rect(-124,20,112,60);
        public static readonly Rect ReducedRect = new Rect(10000,10000,0,0);
        public static readonly Rect NetworkRect = new Rect(10000,10000,0,0);
        public static readonly Rect ConnectRect = new Rect(10000,10000,0,0);
        public static readonly Rect ViewsRect = new Rect(444,20,60,60);
        public static readonly Rect HideRect = new Rect(512,20,68,60);
        public static readonly Rect StatusRect = new Rect(-580,-94,650,32);
        public static readonly Rect TimeRect = new Rect(80,-94,500,32);
        static readonly Control[] NavigationActions = { Control.ZoomIn, Control.ZoomOut, Control.PanLeft, Control.PanRight, Control.FitActivity, Control.FullRange };
        public static Rect NavigationRect(Control action)
        {
            int index=System.Array.IndexOf(NavigationActions,action);
            if(index<0)throw new System.ArgumentOutOfRangeException(nameof(action));
            return new Rect(-4+index*68,20,60,60);
        }
        public static IEnumerable<KeyValuePair<Control,Rect>> ControlBounds
        {
            get
            {
                yield return new KeyValuePair<Control,Rect>(Control.Previous,PreviousRect);yield return new KeyValuePair<Control,Rect>(Control.Next,NextRect);
                yield return new KeyValuePair<Control,Rect>(Control.Rail,RailRect);yield return new KeyValuePair<Control,Rect>(Control.Timeline,TimelineRect);
                yield return new KeyValuePair<Control,Rect>(Control.Play,PlayRect);yield return new KeyValuePair<Control,Rect>(Control.Speed,SpeedRect);
                yield return new KeyValuePair<Control,Rect>(Control.Follow,FollowRect);yield return new KeyValuePair<Control,Rect>(Control.Reduced,ReducedRect);
                yield return new KeyValuePair<Control,Rect>(Control.Network,NetworkRect);yield return new KeyValuePair<Control,Rect>(Control.Connect,ConnectRect);
                yield return new KeyValuePair<Control,Rect>(Control.Views,ViewsRect);yield return new KeyValuePair<Control,Rect>(Control.Hide,HideRect);
                foreach(var action in NavigationActions)yield return new KeyValuePair<Control,Rect>(action,NavigationRect(action));
            }
        }
        public bool Captured { get; private set; }
        public bool Rendering => GetComponent<Canvas>().enabled;
        public bool Interactive => GetComponent<Canvas>().enabled&&PanelWindowController.AllowsContent(transform)&&owner != null && (owner.Ready||owner.NetworkRecovery) && opacity.alpha > .8f;
        public bool CompactWrist;RoundedPanelGraphic compactBackground;
        public Rect EffectiveRect=>CompactWrist?new Rect(-500,-120,1000,240):PanelRect;
        readonly Dictionary<RectTransform,Rect> originalRects=new Dictionary<RectTransform,Rect>();
        static readonly Rect[] CompactSource={PreviousRect,NextRect,PlayRect,SpeedRect,RailRect,TimeRect};
        static readonly Rect[] CompactTarget={new Rect(-480,10,180,100),new Rect(-290,10,180,100),new Rect(-100,10,280,100),new Rect(190,10,290,100),new Rect(-480,-65,960,60),new Rect(-480,-112,960,36)};
        Vector2 SourcePoint(Vector2 point){if(!CompactWrist)return point;for(int i=0;i<CompactTarget.Length;i++)if(CompactTarget[i].Contains(point))return CompactSource[i].min+Vector2.Scale((point-CompactTarget[i].min)/CompactTarget[i].size,CompactSource[i].size);return new Vector2(10000,10000);}
        void CompactLayout()
        {
            GetComponent<RectTransform>().sizeDelta=EffectiveRect.size;
            if(compactBackground==null){compactBackground=RerunPanelChrome.Surface(transform,"Wrist transport surface",EffectiveRect,theme.panel,theme.radiusPanel);compactBackground.transform.SetAsFirstSibling();}
            foreach(Transform child in transform){if(child==compactBackground.transform)continue;var rt=child as RectTransform;if(rt==null)continue;bool dynamic=child.name=="Delivered position"||child.name=="Authoritative cursor"||child.name=="Requested cursor"||child.name=="Presented cursor"||child.name=="Pointer";bool wasActive=child.gameObject.activeSelf;if(!originalRects.TryGetValue(rt,out var original)||dynamic){original=new Rect(rt.anchoredPosition-rt.sizeDelta/2,rt.sizeDelta);originalRects[rt]=original;}
                int slot=-1;for(int i=0;i<CompactSource.Length;i++)if(CompactSource[i].Contains(original.center)&&original.width<=CompactSource[i].width&&original.height<=CompactSource[i].height){slot=i;break;}
                bool show=slot>=0&&(!dynamic||child.name=="Delivered position"||wasActive);child.gameObject.SetActive(show);if(!show)continue;var source=CompactSource[slot];var target=CompactTarget[slot];rt.anchoredPosition=target.min+Vector2.Scale((original.center-source.min)/source.size,target.size);rt.sizeDelta=Vector2.Scale(original.size/source.size,target.size);
            }
        }
        WorkspacePresenter owner;
        RerunTheme theme;
        CanvasGroup opacity;
        Text timeline, time, status;
        Graphic previous, next, selector, hide, fill, thumb, requestedThumb, presentedThumb, cursor, play, speed, reduced;
        readonly Dictionary<Control,Graphic> navigationFills=new Dictionary<Control,Graphic>();
        readonly Dictionary<Control,Rect> navigationRects=new Dictionary<Control,Rect>();
        float lastRailFraction;
        Image playIcon;
        RerunPanelChrome chrome;
        TimelineDensityGraphic densityGraph;
        Graphic viewsButton,connectButton,networkButton; Text networkText;
        string highlightTimeline;
        TimelineRange? densityHighlight;
        public TimelineDensityGraphic DensityGraph => densityGraph;
        Text playText, speedText, reducedText, followText, hideText;
        Graphic follow;
        Control active, hover;
        Font font;
        readonly List<Graphic> activityBands = new List<Graphic>();

        public void Initialize(WorkspacePresenter presenter, CanvasGroup group)
        {
            owner = presenter; theme = presenter.theme; opacity = group;
            font = theme.BodyFont;
            GetComponent<RectTransform>().sizeDelta = PanelSize;
            chrome=gameObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Play,"REPLAY",PanelSize);
            previous = Surface("Previous", PreviousRect, theme.title); Label("Previous text", "<", PreviousRect, 24, TextAnchor.MiddleCenter);
            next = Surface("Next", NextRect, theme.title); Label("Next text", ">", NextRect, 24, TextAnchor.MiddleCenter);
            selector = Surface("Timeline", TimelineRect, theme.title); timeline = Label("Timeline text", "Timeline", TimelineRect, 18);
            networkButton=Surface("Network bitrate",NetworkRect,theme.title);networkText=Label("Network bitrate text","Net:120 Mbps",NetworkRect,18,TextAnchor.MiddleCenter);
            connectButton=Surface("Connect host",ConnectRect,theme.title);Label("Connect host text","Connect",ConnectRect,18,TextAnchor.MiddleCenter);
            viewsButton = Surface("Show all views", ViewsRect, theme.title); RerunPanelChrome.Icon(transform,PanelIcon.Visible,new Rect(ViewsRect.center.x-14,ViewsRect.center.y-14,28,28),theme.text);
            hide = Surface("Hide", HideRect, theme.title); hideText=Label("Hide text", "Hide", HideRect, 16, TextAnchor.MiddleCenter);
            reduced=Surface("Reduced motion",ReducedRect,theme.title);reducedText=Label("Reduced motion text","Reduced motion: off",ReducedRect,18,TextAnchor.MiddleCenter);
            var captions=new[]{"+","−","‹","›","Fit","All"};
            for(int i=0;i<NavigationActions.Length;i++){var rect=NavigationRect(NavigationActions[i]);navigationRects.Add(NavigationActions[i],rect);navigationFills[NavigationActions[i]]=Surface("Timeline "+NavigationActions[i],rect,theme.title);Label("Timeline "+NavigationActions[i]+" text",captions[i],rect,18,TextAnchor.MiddleCenter);}
            time = Label("Time", "", TimeRect, 18, TextAnchor.MiddleRight);
            timeline.font=theme.MonoFont;time.font=theme.MonoFont;
            play = Surface("Play pause", PlayRect, theme.title); playIcon=RerunPanelChrome.Icon(transform,PanelIcon.Play,new Rect(PlayRect.x+12,PlayRect.center.y-12,24,24),theme.textStrong); playText = Label("Play text", "Play", new Rect(PlayRect.x+42,PlayRect.y,PlayRect.width-46,PlayRect.height), 18, TextAnchor.MiddleCenter);
            speed = Surface("Replay speed", SpeedRect, theme.title); speedText = Label("Speed text", "1x", SpeedRect, 18, TextAnchor.MiddleCenter);
            follow=Surface("Follow live",FollowRect,theme.title);followText=Label("Follow live text","Live",FollowRect,18,TextAnchor.MiddleCenter);
            status = Label("Status", "", StatusRect, 18);
            Surface("Rail", new Rect(RailRect.x, RailRect.center.y-3, RailRect.width, 6), theme.stroke);
            fill = Surface("Delivered position", new Rect(RailRect.x, RailRect.center.y-3, 0, 6), theme.selection);
            var densityObject=new GameObject("Source timeline density",typeof(RectTransform),typeof(CanvasRenderer),typeof(TimelineDensityGraphic));densityObject.transform.SetParent(transform,false);
            var densityRect=densityObject.GetComponent<RectTransform>();densityRect.anchorMin=Vector2.zero;densityRect.anchorMax=Vector2.one;densityRect.offsetMin=Vector2.zero;densityRect.offsetMax=Vector2.zero;
            densityGraph=densityObject.GetComponent<TimelineDensityGraphic>();
            thumb = Surface("Authoritative cursor", new Rect(RailRect.x - 1, RailRect.center.y-20, 2, 40), theme.cursor);
            requestedThumb=Surface("Requested cursor",new Rect(0,RailRect.center.y-22,3,44),theme.warning);requestedThumb.gameObject.SetActive(false);
            presentedThumb=Surface("Presented cursor",new Rect(0,RailRect.center.y-18,3,36),theme.selection);presentedThumb.gameObject.SetActive(false);
            cursor = Surface("Pointer", new Rect(-3, -3, 6, 6), theme.selection); cursor.gameObject.SetActive(false);
        }
        public void Refresh()
        {
            if (owner == null) return;
            var definition = owner.Session?.ActiveTimeline;
            timeline.text = definition == null ? "Timeline" : definition.IsNavigation?definition.navigation.label:definition.name + " >";
            time.text = definition == null ? "" : definition.IsNavigation?"No recorded temporal samples":definition.time_type == "temporal"
                ? "+" + (((decimal)owner.Session.Timeline.Current.t-definition.range[0])/1_000_000_000m).ToString("0.000", CultureInfo.InvariantCulture) + " s"
                : "tick " + owner.Session.Timeline.Current.t.ToString("N0", CultureInfo.InvariantCulture);
            status.text=owner.Session==null?"":owner.Session.Scene.Representations.Select(e=>e.entity_idx).Distinct().Count()+" entities";
            if(owner.LoadStatusText.Length>0)status.text+=" · "+owner.LoadStatusText;
            networkText.text=owner.NetworkButtonText;networkButton.color=Tint(Control.Network);
            status.color=owner.LoadReduced?theme.warning:theme.text;
            var playbackRequested=owner.TimelinePlayingIntent;
            playText.text = definition?.IsNavigation==true?"Static":playbackRequested ? "Pause" : "Play";
            hideText.text=owner.motion.requested?"Hide":"Show";
            playIcon.sprite=theme.Icon(playbackRequested?PanelIcon.Pause:PanelIcon.Play);
            reducedText.text=owner.ReducedMotion?"Reduced motion: on":"Reduced motion: off";
            reduced.color=owner.ReducedMotion?theme.selection:Tint(Control.Reduced);
            chrome.SetState(hover!=Control.None,Captured);
            speedText.text = definition?.IsNavigation==true?"UI only":(owner.Session?.Timeline.Current.speed ?? 1).ToString("0.#", CultureInfo.InvariantCulture) + "x >";
            var live=LiveSourceCatalog.Negotiated(owner.Session?.Hello);follow.gameObject.SetActive(live);followText.gameObject.SetActive(live);
            followText.text=owner.Session?.Timeline.Current.mode=="follow_live"?"Live ✓":"Live";follow.color=owner.Session?.Timeline.Current.mode=="follow_live"?theme.selection:Tint(Control.Follow);
            foreach(var item in navigationFills)item.Value.color=Tint(item.Key);
            play.color = Tint(Control.Play); speed.color = Tint(Control.Speed);
            var fraction = definition == null ? 0 : (float)owner.NavigationBounds.Fraction(owner.Session.Timeline.Current.t);
            SetRect(fill.rectTransform, new Rect(RailRect.x, RailRect.center.y-3, RailRect.width * fraction, 6));
            SetRect(thumb.rectTransform, new Rect(RailRect.x + RailRect.width * fraction - 1, RailRect.center.y-20, 2, 40));
            var requested=owner.RequestedCursor;
            requestedThumb.gameObject.SetActive(requested.HasValue&&owner.RequestedTimeline==definition?.name);
            if(requested.HasValue)SetRect(requestedThumb.rectTransform,new Rect(RailRect.x+RailRect.width*(float)owner.NavigationBounds.Fraction(requested.Value)-1.5f,RailRect.center.y-22,3,44));
            var presented=owner.TimelinePresentedCursor;
            presentedThumb.gameObject.SetActive(presented.HasValue&&owner.TimelinePresentedName==definition?.name);
            if(presented.HasValue)SetRect(presentedThumb.rectTransform,new Rect(RailRect.x+RailRect.width*(float)owner.NavigationBounds.Fraction(presented.Value)-1.5f,RailRect.center.y-18,3,36));
            if(requested.HasValue)status.text="Seeking… "+status.text;
            if(definition!=null&&definition.time_type=="temporal")
            {
                try{var date=System.DateTimeOffset.FromUnixTimeMilliseconds(owner.Session.Timeline.Current.t/1000000);time.text=date.ToLocalTime().ToString("HH:mm:ss",CultureInfo.InvariantCulture)+" · "+time.text;}
                catch(System.ArgumentOutOfRangeException){}
            }
            RefreshDensity(definition);
            RefreshActivity(definition);
            if(connectButton!=null)connectButton.color=Tint(Control.Connect);
            if(viewsButton!=null)viewsButton.color=Tint(Control.Views);
            previous.color = Tint(Control.Previous); next.color = Tint(Control.Next); selector.color = Tint(Control.Timeline); hide.color = Tint(Control.Hide);
            if(CompactWrist)CompactLayout();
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
            chrome.Metadata.text=data.TotalCount.ToString("N0",CultureInfo.InvariantCulture)+" source rows"+(owner.HasAudioNavigation?" · derived audio extent":"");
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
        void Update() { Refresh(); }
        Color Tint(Control control) => active == control ? theme.selection : hover == control ? theme.hover : theme.title;
        Control Hit(Vector2 p)
        {
            if(owner!=null&&!owner.Ready)return owner.NetworkRecovery?(NetworkRect.Contains(p)?Control.Network:ConnectRect.Contains(p)?Control.Connect:Control.None):Control.None;
            if(owner?.Session?.ActiveTimeline?.IsNavigation==true&&(PlayRect.Contains(p)||SpeedRect.Contains(p)||PreviousRect.Contains(p)||NextRect.Contains(p)||TimelineRect.Contains(p)||RailRect.Contains(p)))return Control.None;
            if(owner?.Session?.ActiveTimeline?.IsNavigation!=true)foreach(var entry in navigationRects)if(entry.Value.Contains(p))return entry.Key;
            if(ConnectRect.Contains(p))return Control.Connect;
            if (ViewsRect.Contains(p)) return Control.Views;
            if (ReducedRect.Contains(p)) return Control.Reduced;
            if (FollowRect.Contains(p)&&LiveSourceCatalog.Negotiated(owner?.Session?.Hello)) return Control.Follow;
            if (PlayRect.Contains(p)) return Control.Play;
            if (SpeedRect.Contains(p)) return Control.Speed;
            if (PreviousRect.Contains(p)) return Control.Previous;
            if(NetworkRect.Contains(p))return Control.Network;
            if (NextRect.Contains(p)) return Control.Next;
            if (RailRect.Contains(p)) return Control.Rail;
            if (TimelineRect.Contains(p)) return Control.Timeline;
            if (HideRect.Contains(p)) return Control.Hide;
            return Control.None;
        }
        public bool RaycastDistance(Ray ray,out float distance)
        {
            distance=0;
            return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&EffectiveRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool NearSurface(Vector3 worldPoint) => Interactive &&
            Mathf.Abs(Vector3.Dot(worldPoint - transform.position, transform.forward)) <= .012f &&
            EffectiveRect.Contains((Vector2)transform.InverseTransformPoint(worldPoint));
        public void Pointer(Ray ray, bool pressed, bool held)
        {
            if (!Interactive) { Release(); return; }
            var plane = new Plane(transform.forward, transform.position);
            var intersects = plane.Raycast(ray, out var distance) && distance >= 0 && distance <= 5;
            var local = intersects ? (Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)) : Vector2.zero;
            var inside = intersects && EffectiveRect.Contains(local);local=SourcePoint(local);
            hover = inside ? Hit(local) : Control.None;
            cursor.gameObject.SetActive(inside);
            if (inside) cursor.rectTransform.anchoredPosition = local;
            if (!held) { if(Captured&&active==Control.Rail)owner.FinishTimelineGesture(); Captured = false; active = Control.None; return; }
            if (pressed && inside)
            {
                active = Hit(local); Captured = active != Control.None;
                ReplayTrace.Record(ReplayStage.PointerHit,owner.Session?.SourceGeneration??0,owner.Session?.QueryGeneration??0,value:(long)active);
                if(navigationRects.ContainsKey(active))owner.NavigateTimeline(active);
                switch (active)
                {
                    case Control.Network: owner.CycleNetworkBudget();break;
                    case Control.Connect: owner.ShowConnectionWizard();break;
                    case Control.Views: owner.RestoreViews(); break;
                    case Control.Reduced: owner.SetReducedMotion(!owner.ReducedMotion); break;
                    case Control.Follow: owner.ToggleFollowLive(); break;
                    case Control.Play: owner.TogglePlayback(); break;
                    case Control.Speed: owner.ChangePlaybackSpeed(); break;
                    case Control.Previous: owner.Scrub(-1); break;
                    case Control.Next: owner.Scrub(1); break;
                    case Control.Timeline: owner.NextTimeline(); break;
                    case Control.Hide: owner.Toggle(); break;
                }
            }
            if (Captured && active == Control.Rail && intersects) {
                lastRailFraction=Mathf.Clamp01((local.x-RailRect.x)/RailRect.width);
                owner.SeekFraction(lastRailFraction,pressed);
            }
        }
        public void Release()
        {
            if(Captured&&active==Control.Rail)owner?.FinishTimelineGesture();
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
            if(name!="Rail"&&name!="Delivered position"&&name!="Authoritative cursor"&&name!="Requested cursor"&&name!="Presented cursor"&&name!="Pointer")result.gameObject.AddComponent<RaisedButtonFeedback>().Theme=theme;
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
