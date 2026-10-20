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
        public enum Control { None, Previous, Next, Rail, Timeline, Hide, Play, Speed }
        public static readonly Rect PreviousRect = new Rect(-310, -71, 40, 32);
        public static readonly Rect NextRect = new Rect(-264, -71, 40, 32);
        public static readonly Rect RailRect = new Rect(-210, -66, 474, 22);
        public static readonly Rect TimelineRect = new Rect(-310, 16, 210, 28);
        public static readonly Rect PlayRect = new Rect(-310, -28, 82, 30);
        public static readonly Rect SpeedRect = new Rect(-220, -28, 76, 30);
        public static readonly Rect HideRect = new Rect(274, 44, 38, 26);
        public bool Captured { get; private set; }
        public bool Rendering => GetComponent<Canvas>().enabled;
        public bool Interactive => owner != null && owner.Ready && owner.motion.requested && opacity.alpha > .8f;
        WorkspacePresenter owner;
        RerunTheme theme;
        CanvasGroup opacity;
        Text timeline, time, status;
        Image previous, next, selector, hide, fill, thumb, cursor, play, speed;
        Text playText, speedText;
        Control active, hover;
        Font font;
        readonly List<Image> activityBands = new List<Image>();

        public void Initialize(WorkspacePresenter presenter, CanvasGroup group)
        {
            owner = presenter; theme = presenter.theme; opacity = group;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            GetComponent<RectTransform>().sizeDelta = new Vector2(660, 160);
            Surface("Panel", new Rect(-330, -80, 660, 160), theme.panel);
            Surface("Title", new Rect(-330, 42, 660, 38), theme.title);
            Label("Title text", "RERUN XR  /  REPLAY", new Rect(-310, 46, 560, 24), 13);
            previous = Surface("Previous", PreviousRect, theme.title); Label("Previous text", "<", PreviousRect, 18, TextAnchor.MiddleCenter);
            next = Surface("Next", NextRect, theme.title); Label("Next text", ">", NextRect, 18, TextAnchor.MiddleCenter);
            selector = Surface("Timeline", TimelineRect, theme.title); timeline = Label("Timeline text", "Timeline", TimelineRect, 13);
            hide = Surface("Hide", HideRect, theme.title); Label("Hide text", "x", HideRect, 16, TextAnchor.MiddleCenter);
            time = Label("Time", "", new Rect(-84, 16, 348, 28), 13, TextAnchor.MiddleRight);
            play = Surface("Play pause", PlayRect, theme.title); playText = Label("Play text", "Play", PlayRect, 13, TextAnchor.MiddleCenter);
            speed = Surface("Replay speed", SpeedRect, theme.title); speedText = Label("Speed text", "1x", SpeedRect, 13, TextAnchor.MiddleCenter);
            status = Label("Status", "", new Rect(-132, -28, 442, 30), 11);
            Surface("Rail", new Rect(RailRect.x, -58, RailRect.width, 6), theme.stroke);
            fill = Surface("Delivered position", new Rect(RailRect.x, -58, 0, 6), theme.selection);
            thumb = Surface("Authoritative cursor", new Rect(RailRect.x - 1, -65, 2, 20), theme.text);
            cursor = Surface("Pointer", new Rect(-3, -3, 6, 6), theme.selection); cursor.gameObject.SetActive(false);
        }
        public void Refresh()
        {
            if (owner == null) return;
            var definition = owner.Session?.ActiveTimeline;
            timeline.text = definition == null ? "Timeline" : definition.name + " >";
            time.text = definition == null ? "" : definition.time_type == "temporal"
                ? "+" + (((decimal)owner.Session.Timeline.Current.t-definition.range[0])/1_000_000_000m).ToString("0.000", CultureInfo.InvariantCulture) + " s"
                : "tick " + owner.Session.Timeline.Current.t.ToString("N0", CultureInfo.InvariantCulture);
            status.text = owner.Status;
            playText.text = owner.Session?.Timeline.Current.mode == "playing" ? "Pause" : "Play";
            speedText.text = (owner.Session?.Timeline.Current.speed ?? 1).ToString("0.#", CultureInfo.InvariantCulture) + "x >";
            play.color = Tint(Control.Play); speed.color = Tint(Control.Speed);
            var fraction = definition == null ? 0 : (float)definition.Bounds.Fraction(owner.Session.Timeline.Current.t);
            SetRect(fill.rectTransform, new Rect(RailRect.x, -58, RailRect.width * fraction, 6));
            SetRect(thumb.rectTransform, new Rect(RailRect.x + RailRect.width * fraction - 1, -65, 2, 20));
            RefreshActivity(definition);
            previous.color = Tint(Control.Previous); next.color = Tint(Control.Next); selector.color = Tint(Control.Timeline); hide.color = Tint(Control.Hide);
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
                        var lo=System.Math.Max(definition.Bounds.Start,pair[0].Value<long>());
                        var hi=System.Math.Min(definition.Bounds.End,pair[1].Value<long>());
                        if(lo>hi)continue;
                        var start=(float)definition.Bounds.Fraction(lo);var end=(float)definition.Bounds.Fraction(hi);
                        var width=Mathf.Max(2,(end-start)*RailRect.width);
                        var left=Mathf.Min(RailRect.x+start*RailRect.width,RailRect.xMax-width);
                        if(activityBands.Count<=used)activityBands.Add(Surface("Recorded camera activity",new Rect(0,0,2,3),theme.warning));
                        var band=activityBands[used++];band.gameObject.SetActive(true);
                        SetRect(band.rectTransform,new Rect(left,-70,width,3));
                    }
                    if(used==128)break;
                }
            }
            for(var i=used;i<activityBands.Count;i++)activityBands[i].gameObject.SetActive(false);
        }
        void Update() { Refresh(); }
        Color Tint(Control control) => active == control || hover == control ? theme.selection : theme.title;
        static Control Hit(Vector2 p)
        {
            if (PlayRect.Contains(p)) return Control.Play;
            if (SpeedRect.Contains(p)) return Control.Speed;
            if (PreviousRect.Contains(p)) return Control.Previous;
            if (NextRect.Contains(p)) return Control.Next;
            if (new Rect(RailRect.x - 6, -73, RailRect.width + 12, 36).Contains(p)) return Control.Rail;
            if (TimelineRect.Contains(p)) return Control.Timeline;
            if (HideRect.Contains(p)) return Control.Hide;
            return Control.None;
        }
        public bool NearSurface(Vector3 worldPoint) => Interactive &&
            Mathf.Abs(Vector3.Dot(worldPoint - transform.position, transform.forward)) <= .012f &&
            new Rect(-330, -80, 660, 160).Contains((Vector2)transform.InverseTransformPoint(worldPoint));
        public void Pointer(Ray ray, bool pressed, bool held)
        {
            if (!Interactive) { Release(); return; }
            var plane = new Plane(transform.forward, transform.position);
            var intersects = plane.Raycast(ray, out var distance) && distance >= 0 && distance <= 5;
            var local = intersects ? (Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)) : Vector2.zero;
            var inside = intersects && new Rect(-330, -80, 660, 160).Contains(local);
            hover = inside ? Hit(local) : Control.None;
            cursor.gameObject.SetActive(inside);
            if (inside) cursor.rectTransform.anchoredPosition = local;
            if (!held) { Captured = false; active = Control.None; return; }
            if (pressed && inside)
            {
                active = Hit(local); Captured = active != Control.None;
                switch (active)
                {
                    case Control.Play: owner.TogglePlayback(); break;
                    case Control.Speed: owner.ChangePlaybackSpeed(); break;
                    case Control.Previous: owner.Scrub(-1); break;
                    case Control.Next: owner.Scrub(1); break;
                    case Control.Timeline: owner.NextTimeline(); break;
                    case Control.Hide: owner.Toggle(); break;
                }
            }
            if (Captured && active == Control.Rail && intersects)
                owner.SeekFraction(Mathf.Clamp01((local.x - RailRect.x) / RailRect.width));
        }
        public void Release()
        {
            active = hover = Control.None; Captured = false;
            if (cursor != null) cursor.gameObject.SetActive(false);
        }
        public Ray RayAt(Vector2 localPoint)
        {
            var target = transform.TransformPoint(new Vector3(localPoint.x, localPoint.y, 0));
            return new Ray(target - transform.forward * .3f, transform.forward);
        }
        Image Surface(string name, Rect rect, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image)); go.transform.SetParent(transform, false);
            var image = go.GetComponent<Image>(); image.color = color; image.raycastTarget = false; SetRect(image.rectTransform, rect); return image;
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
