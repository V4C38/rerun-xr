using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Explicit same-host clock membership. Desktop limits stay visible.</summary>
    public sealed class PlaybackLinkPanel:MonoBehaviour
    {
        public event Action<string,bool,bool> JoinRequested;
        public event Action LeaveRequested;
        readonly string[] groups={"review","team","robot"};int group;bool desktop,desktopAuthority,available;
        const string Keys="qwertyuiopasdfghjkl-zxcvbnm_0123456789. ";
        readonly Rect[] keyRects=new Rect[Keys.Length];
        PanelWindowController linkWindow;
        Transform keyboard;Text keyboardEntry;bool editing;string typed="";
        static readonly Rect Edit=new Rect(196,142,140,60),Done=new Rect(136,-304,200,60),Delete=new Rect(-336,-304,200,60);
        RectTransform panel,chip;Canvas canvas,chipCanvas;CanvasGroup fade,chipFade;MotionSystem owner,animated,chipMotion;bool open;
        static readonly Rect Chip=new Rect(-100,-24,200,48),Close=new Rect(216,218,120,60);
        public bool Open {get=>open;set=>open=value;}
        public RectTransform Panel=>panel;
        public RectTransform ChipPanel=>chip;RerunTheme theme;Text groupLabel,modeLabel,status,limits;
        static readonly Rect Bounds=new Rect(-360,-340,720,680),Group=new Rect(-336,142,520,60),Mode=new Rect(-336,66,672,60),Join=new Rect(-336,-10,328,60),Leave=new Rect(8,-10,328,60);
        public static Rect PanelRect=>Bounds;
        public static Rect JoinRect=>Join;public static Rect LeaveRect=>Leave;
        public static IEnumerable<Rect> ControlBounds=>new[]{Close,Group,Edit,Mode,Join,Leave};
        public IEnumerable<Rect> KeyboardControlBounds=>System.Linq.Enumerable.Concat(keyRects,new[]{Delete,Done});
        public bool Visible=>canvas!=null&&(canvas.enabled||chipCanvas.enabled);
        public bool Captured=>false;
        public void Initialize(RerunTheme value,MotionSystem workspace)
        {
            theme=value;owner=workspace;
            var go=new GameObject("Playback link",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));go.transform.SetParent(transform,false);
            panel=go.GetComponent<RectTransform>();panel.sizeDelta=Bounds.size;canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;fade=go.GetComponent<CanvasGroup>();
            go.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Entities,UiLocalization.Text("Linked playback"),Bounds.size);linkWindow=go.GetComponent<PanelWindowController>();
            ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Collapse"),Close,theme,16),theme);
            status=RerunPanelChrome.Label(panel,UiLocalization.Text("Not linked"),new Rect(-336,218,540,60),theme,16);
            groupLabel=RerunPanelChrome.Label(panel,"",Group,theme,16);ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Edit"),Edit,theme,16),theme);modeLabel=ControlHover.Button(RerunPanelChrome.Label(panel,"",Mode,theme,16),theme);
            ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Join"),Join,theme,16),theme);ControlHover.Button(RerunPanelChrome.Label(panel,UiLocalization.Text("Leave"),Leave,theme,16),theme);
            limits=RerunPanelChrome.Label(panel,UiLocalization.Text("Desktop input: cursor only; non-1x/follow: sampled≤10Hz"),new Rect(-336,-100,672,70),theme,16);
            keyboard=new GameObject("Group keyboard",typeof(RectTransform)).transform;keyboard.SetParent(panel,false);
            RerunPanelChrome.Surface(keyboard,"Keyboard well",new Rect(-348,-328,696,616),theme.dataWell,6);
            keyboardEntry=RerunPanelChrome.Label(keyboard,"",new Rect(-336,220,672,60),theme,16);
            for(var i=0;i<Keys.Length;i++){keyRects[i]=new Rect(-336+(i%10)*68,140-(i/10)*68,60,60);var label=ControlHover.Button(RerunPanelChrome.Label(keyboard,Keys[i]==' '?UiLocalization.Text("Space"):Keys[i].ToString(),keyRects[i],theme,16),theme);label.alignment=TextAnchor.MiddleCenter;}
            ControlHover.Button(RerunPanelChrome.Label(keyboard,UiLocalization.Text("Delete"),Delete,theme,16),theme);ControlHover.Button(RerunPanelChrome.Label(keyboard,UiLocalization.Text("Done"),Done,theme,16),theme);keyboard.gameObject.SetActive(false);
            var closed=new GameObject("Playback link toggle",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));closed.transform.SetParent(transform,false);chip=closed.GetComponent<RectTransform>();chip.sizeDelta=Chip.size;chipCanvas=closed.GetComponent<Canvas>();chipCanvas.renderMode=RenderMode.WorldSpace;chipFade=closed.GetComponent<CanvasGroup>();
            ControlHover.Bind(RerunPanelChrome.Surface(chip,"Link toggle",Chip,theme.panel,theme.radiusPanel),theme);RerunPanelChrome.Label(chip,UiLocalization.Text("Link · tap to open"),new Rect(-90,-20,180,40),theme,16);
            Refresh();canvas.enabled=chipCanvas.enabled=false;
        }
        void Refresh(){if(groupLabel!=null)groupLabel.text=UiLocalization.Text("Group: ")+groups[group]+UiLocalization.Text("  · tap to cycle");if(modeLabel!=null)modeLabel.text=desktop?(desktopAuthority?UiLocalization.Text("Desktop → XR · cursor only"):UiLocalization.Text("XR → desktop · mapped recording")):UiLocalization.Text("XR peers · shared clock + mode + speed");}
        public void SetStatus(bool enabled,string text){available=enabled;if(status!=null)status.text=text;}
        public void SetGroup(string value){var found=Array.IndexOf(groups,value);if(found>=0)group=found;else groups[group]=value;Refresh();}
        public void Release(){}
        void CancelGroupEdit(){editing=false;keyboard.gameObject.SetActive(false);linkWindow.SetBackAction(null);}
        void EditGroup(){linkWindow.SetBackAction(CancelGroupEdit);editing=true;typed=groups[group];keyboardEntry.text=typed;keyboard.gameObject.SetActive(true);}
        void Key(Vector2 local){if(Done.Contains(local)){var value=typed.Trim();if(value.Length>0)groups[group]=value;CancelGroupEdit();Refresh();return;}if(Delete.Contains(local)){if(typed.Length>0)typed=typed.Substring(0,typed.Length-1);}else for(var i=0;i<Keys.Length;i++)if(keyRects[i].Contains(local)&&typed.Length<32){typed+=Keys[i];break;}keyboardEntry.text=typed;}

        void LateUpdate()
        {
            if(panel==null)return;
            PanelMotion.ResolveSlot(owner,new Vector3(.73f,.1f,0),out var position,out var rotation);
            PanelMotion.SetPersistenceKey(panel,"m6/playback-link");
            animated=PanelMotion.Apply(panel,owner,position,rotation,.00065f,available&&open,5);
            chipMotion=PanelMotion.Apply(chip,owner,position,rotation,.00065f,available&&!open,5);
            fade.alpha=animated.Opacity;PanelWindowController.PresentCanvas(canvas,animated);
            chipFade.alpha=chipMotion.Opacity;chipCanvas.enabled=chipMotion.Visibility!=WorkspaceVisibility.Hidden;
        }
        bool Hit(Ray ray,out float distance,out Vector2 local){distance=0;local=default;var target=open?panel:chip;var motion=open?animated:chipMotion;if(!Visible||motion==null||!motion.Interactive||!new Plane(target.forward,target.position).Raycast(ray,out distance)||distance<0||distance>5)return false;local=target.InverseTransformPoint(ray.GetPoint(distance));return (open?Bounds:Chip).Contains(local);}
        internal Transform PointerSurface=>open?panel:chip;
        public bool RaycastDistance(Ray ray,out float distance)=>Hit(ray,out distance,out _);
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){ray=default;distance=float.PositiveInfinity;var target=open?panel:chip;if(!Visible||!(open?Bounds:Chip).Contains((Vector2)target.InverseTransformPoint(tip)))return false;distance=Mathf.Abs(Vector3.Dot(tip-target.position,target.forward));if(distance>.012f)return false;ray=new Ray(tip-target.forward*.1f,target.forward);return true;}
        public void Pointer(Ray ray,bool pressed,bool held){if(!pressed||!Hit(ray,out _,out var local))return;if(!open){open=true;return;}if(Close.Contains(local)){open=false;return;}if(editing){Key(local);return;}if(Edit.Contains(local)){EditGroup();return;}if(Group.Contains(local)){group=(group+1)%groups.Length;Refresh();}else if(Mode.Contains(local)){if(!desktop)desktop=true;else if(!desktopAuthority)desktopAuthority=true;else{desktop=false;desktopAuthority=false;}Refresh();}else if(Join.Contains(local))JoinRequested?.Invoke(groups[group],desktop,desktopAuthority);else if(Leave.Contains(local))LeaveRequested?.Invoke();}
    }
}
