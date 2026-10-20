using System.Globalization;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>World-space controls. The thumb follows time facts; pointer input only sends requests.</summary>
    public sealed class TimelinePanel : MonoBehaviour
    {
        public enum Control { None, Previous, Next, Rail, Timeline, Hide }
        public static readonly Rect PreviousRect = new Rect(-310, -71, 40, 32);
        public static readonly Rect NextRect = new Rect(-264, -71, 40, 32);
        public static readonly Rect RailRect = new Rect(-210, -66, 474, 22);
        public static readonly Rect TimelineRect = new Rect(-310, 16, 210, 28);
        public static readonly Rect HideRect = new Rect(274, 44, 38, 26);
        public bool Captured { get; private set; }
        public bool Rendering => GetComponent<Canvas>().enabled;
        public bool Interactive => owner != null && owner.Ready && owner.motion.requested && opacity.alpha > .8f;
        WorkspacePresenter owner;
        RerunTheme theme;
        CanvasGroup opacity;
        Text timeline, time, status;
        Image previous, next, selector, hide, fill, thumb, cursor;
        Control active, hover;
        Font font;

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
            status = Label("Status", "", new Rect(-310, -32, 620, 44), 12);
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
            time.text = definition == null ? "" : owner.Session.Timeline.Current.t.ToString("N0", CultureInfo.InvariantCulture);
            status.text = owner.Status;
            var fraction = definition == null ? 0 : (float)definition.Bounds.Fraction(owner.Session.Timeline.Current.t);
            SetRect(fill.rectTransform, new Rect(RailRect.x, -58, RailRect.width * fraction, 6));
            SetRect(thumb.rectTransform, new Rect(RailRect.x + RailRect.width * fraction - 1, -65, 2, 20));
            previous.color = Tint(Control.Previous); next.color = Tint(Control.Next); selector.color = Tint(Control.Timeline); hide.color = Tint(Control.Hide);
        }
        void Update() { Refresh(); }
        Color Tint(Control control) => active == control || hover == control ? theme.selection : theme.title;
        static Control Hit(Vector2 p)
        {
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
