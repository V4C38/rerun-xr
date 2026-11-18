using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// Eight recycled source rows share the original Audio view, including independently authored members.
    public sealed class AudioPanelRenderer:MonoBehaviour
    {
        public static readonly Vector2 PanelSize=RerunPanelChrome.SizeForContent(new Vector2(720,540),234);
        public static readonly Rect PanelRect=RerunPanelChrome.Bounds(PanelSize);
        public static Rect ToolbarRect(int index)=>new Rect(-344+index*114,174,106,60);
        const float WaveLeft=-138,WaveWidth=480,RowHeight=40,FirstY=140;
        public uint ViewId{get;private set;}public bool Captured{get;private set;}
        public bool Interactive=>isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public int TraceVertexCount=>graphic?.VertexCount??0;public int VisibleSourceCount=>sources.Length+diagnostics.Length;public int LabelPoolCount=>labels.Length;
        public RerunPanelChrome Chrome{get;private set;}
        public event Action<PresentationKey,long> SeekRequested;public event Action<PresentationKey,long,long> WindowRequested;public event Action<PresentationKey,float,bool> GainChanged;public event Action<PresentationKey> FocusRequested;
        string[] diagnostics=Array.Empty<string>();RecordedAudio[] sources=Array.Empty<RecordedAudio>();string[] paths=Array.Empty<string>();readonly TMP_Text[] labels=new TMP_Text[8];TMP_Text details;RerunTheme theme;TMP_FontAsset font;AudioWaveGraphic graphic;int selected;long cursor;Vector2 dragStart;long initialFirst,initialEnd;bool dragging;
        readonly Dictionary<uint,(float Volume,bool Mute)> gains=new Dictionary<uint,(float,bool)>();
        public void Initialize(uint view,RerunTheme colors,TMP_FontAsset textFont,string title)
        {
            ViewId=view;theme=colors;font=textFont;GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;GetComponent<RectTransform>().sizeDelta=PanelSize;
            Chrome=gameObject.AddComponent<RerunPanelChrome>();Chrome.Initialize(theme,PanelIcon.Plot,title,PanelSize);
            var well=new GameObject("Clipped audio waveforms",typeof(RectTransform),typeof(RectMask2D));well.transform.SetParent(transform,false);well.GetComponent<RectTransform>().sizeDelta=new Vector2(688,334);well.GetComponent<RectTransform>().anchoredPosition=Vector2.zero;
            var wave=new GameObject("Original source extrema",typeof(RectTransform),typeof(CanvasRenderer),typeof(AudioWaveGraphic));wave.transform.SetParent(well.transform,false);graphic=wave.GetComponent<AudioWaveGraphic>();graphic.Owner=this;graphic.rectTransform.sizeDelta=new Vector2(688,334);graphic.raycastTarget=false;
            for(int i=0;i<8;i++){labels[i]=Text("Recycled audio source",new Rect(-344,FirstY-i*RowHeight-14,198,28),theme.text);}
            details=Text(UiLocalization.Text("Original audio provenance"),new Rect(-344,-248,688,28),theme.textSubdued);
            string[] buttons={UiLocalization.Text("Fit"),"−","+",UiLocalization.Text("Mute"),UiLocalization.Text("Volume −"),UiLocalization.Text("Volume +")};for(int i=0;i<buttons.Length;i++){var rect=ToolbarRect(i);ControlHover.Bind(UiButton.Create(transform,buttons[i],rect,buttons[i],theme,out _,false,RerunTheme.DefaultBodyTextSize),theme);}
        }
        TMP_Text Text(string name,Rect rect,Color color){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);var text=go.GetComponent<TextMeshProUGUI>();text.font=font;text.fontSize=theme.Size(theme.smallSize);text.color=color;text.richText=false;text.raycastTarget=false;text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;text.rectTransform.anchoredPosition=rect.center;text.rectTransform.sizeDelta=rect.size;return text;}
        public void Apply(RecordedAudio[] value,string[] sourcePaths,string title)
        {
            if(value==null||value.Length>8||value.Length!=sourcePaths.Length||value.Any(v=>v.Key.ViewId!=ViewId))throw new InvalidOperationException("Audio panel admission exceeded");
            uint? previous=sources.Length>0?sources[Math.Min(selected,sources.Length-1)].Key.EntityIndex:(uint?)null;
            sources=value;paths=sourcePaths;selected=Math.Max(0,Array.FindIndex(sources,s=>s.Key.EntityIndex==previous));Chrome.Title.text=title;
            var active=new HashSet<uint>(value.Select(v=>v.Key.EntityIndex));foreach(var key in gains.Keys.Where(k=>!active.Contains(k)).ToArray())gains.Remove(key);
            for(int i=0;i<8;i++){labels[i].enabled=i<value.Length;if(i<value.Length)labels[i].text=sourcePaths[i];}
            Chrome.Metadata.text=value.Length+UiLocalization.Text(" source")+(UiLocalization.IsChinese||value.Length==1?"":"s")+UiLocalization.Text(" · original-frame min/max (±1) · audio at1×");Redraw();
        }
        public void SetDiagnostics(string[] messages){if(messages==null||messages.Length+sources.Length>8)throw new InvalidOperationException("Audio source diagnostics admission exceeded");diagnostics=messages;for(int i=0;i<8;i++){labels[i].enabled=i<sources.Length+messages.Length;if(i<sources.Length)labels[i].text=paths[i];else if(i<sources.Length+messages.Length){labels[i].text=messages[i-sources.Length];labels[i].color=theme.warning;}}Chrome.Metadata.text=sources.Length+UiLocalization.Text(" ready · ")+messages.Length+UiLocalization.Text(" preparing/unavailable · original-frame min/max (±1) · audio at1×");}
        public void SetCursor(long value){cursor=value;graphic?.SetVerticesDirty();}
        void Redraw(){if(sources.Length>0){var s=sources[selected];var gain=gains.TryGetValue(s.Key.EntityIndex,out var v)?v:(1f,false);details.text=paths[selected]+" · "+s.SourceRate+"Hz / "+s.SourceChannels+"ch · "+(s.SourceFrames/(double)s.SourceRate).ToString("0.000")+"s · "+s.SourceRowId+(s.NonfiniteSamples>0||s.SkippedPackets>0?" · sanitized "+s.NonfiniteSamples+" / skipped "+s.SkippedPackets:"")+" · "+(gain.Item2?"muted":Mathf.RoundToInt(gain.Item1*100)+"%");}else details.text=UiLocalization.Text("No active audio sources");for(int i=0;i<sources.Length;i++)labels[i].color=i==selected?theme.selection:theme.text;graphic?.SetVerticesDirty();}
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        public bool NearSurface(Vector3 tip)=>TryNearSurface(tip,out _,out _);
        internal int WaveformRowAt(Vector2 point)
        {
            int row=Mathf.FloorToInt((FirstY+20-point.y)/RowHeight);
            return row>=0&&row<sources.Length&&point.x>=WaveLeft?row:-1;
        }
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out var distance);Chrome?.SetState(hit,false);if(!held){if(dragging&&sources.Length>0&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)){var s=sources[selected];float delta=((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance))-dragStart).x/WaveWidth;var release=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));if((release-dragStart).sqrMagnitude<4){long frame=initialFirst+(long)(Mathf.Clamp01((release.x-WaveLeft)/WaveWidth)*(initialEnd-initialFirst));long time=s.StartNs+(frame*1000000000+s.SourceRate-1)/s.SourceRate;SeekRequested?.Invoke(s.Key,Math.Min(s.EndNs,time));}else{long shift=(long)(-delta*(initialEnd-initialFirst));RequestWindow(s,initialFirst+shift,initialEnd+shift);}}Release();return;}
            if(!Captured&&!hit)return;if(!new Plane(transform.forward,transform.position).Raycast(ray,out distance))return;var point=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));
            if(!pressed||!hit||sources.Length==0)return;Captured=true;dragging=false;
            if(point.y>=174&&point.y<234){int button=(int)((point.x+344)/114);if(button<0||button>=6||!ToolbarRect(button).Contains(point))return;var s=sources[selected];if(button==0)RequestWindow(s,0,s.SourceFrames);else if(button==1||button==2){long width=Math.Max(1,s.WindowEnd-s.WindowFirst);width=button==1?Math.Min(s.SourceFrames,width*2):Math.Max(1,width/2);long center=s.WindowFirst+(s.WindowEnd-s.WindowFirst)/2;RequestWindow(s,center-width/2,center-width/2+width);}else if(button>=3&&button<=5){var gain=gains.TryGetValue(s.Key.EntityIndex,out var g)?g:(1f,false);if(button==3)gain=(gain.Item1,!gain.Item2);else gain=(Mathf.Clamp01(gain.Item1+(button==4?-.1f:.1f)),gain.Item2);gains[s.Key.EntityIndex]=gain;GainChanged?.Invoke(s.Key,gain.Item1,gain.Item2);Redraw();}return;}
            int row=Mathf.FloorToInt((FirstY+20-point.y)/RowHeight);if(row<0||row>=sources.Length)return;selected=row;var source=sources[row];FocusRequested?.Invoke(source.Key);if(point.x>=WaveLeft){dragging=true;dragStart=point;initialFirst=source.WindowFirst;initialEnd=source.WindowEnd;}Redraw();
        }
        void RequestWindow(RecordedAudio source,long first,long end){long width=Math.Min(source.SourceFrames,Math.Max(1,end-first));first=Math.Max(0,Math.Min(source.SourceFrames-width,first));WindowRequested?.Invoke(source.Key,first,first+width);}
        public void Release(){Captured=false;dragging=false;Chrome?.SetState(false,false);}void OnDisable()=>Release();
        public sealed class AudioWaveGraphic:MaskableGraphic
        {
            public AudioPanelRenderer Owner;public int VertexCount{get;private set;}
            static void Quad(VertexHelper mesh,float left,float bottom,float right,float top,Color color){int n=mesh.currentVertCount;mesh.AddVert(new Vector3(left,bottom),color,Vector2.zero);mesh.AddVert(new Vector3(left,top),color,Vector2.zero);mesh.AddVert(new Vector3(right,top),color,Vector2.zero);mesh.AddVert(new Vector3(right,bottom),color,Vector2.zero);mesh.AddTriangle(n,n+1,n+2);mesh.AddTriangle(n,n+2,n+3);}
            protected override void OnPopulateMesh(VertexHelper mesh)
            {
                mesh.Clear();if(Owner==null)return;
                for(int row=0;row<Owner.sources.Length;row++){
                    var source=Owner.sources[row];float y=FirstY-row*RowHeight;
                    foreach(var b in source.Waveform){float x=WaveLeft+(float)((b.First-source.WindowFirst)/(double)(source.WindowEnd-source.WindowFirst)*WaveWidth);float end=WaveLeft+(float)((b.End-source.WindowFirst)/(double)(source.WindowEnd-source.WindowFirst)*WaveWidth);float min=Mathf.Clamp(b.Min,-1,1)*15,maxY=Mathf.Clamp(b.Max,-1,1)*15;if(maxY-min<.6f){min-=.3f;maxY+=.3f;}Quad(mesh,x,y+min,Mathf.Max(x+.6f,end),y+maxY,Owner.theme.graphRange);}
                    long at=Owner.cursor<=source.StartNs?0:Owner.cursor>=source.EndNs?source.SourceFrames:(Owner.cursor-source.StartNs)*source.SourceRate/1000000000;
                    if(at>=source.WindowFirst&&at<=source.WindowEnd){float x=WaveLeft+(float)((at-source.WindowFirst)/(double)(source.WindowEnd-source.WindowFirst)*WaveWidth);Quad(mesh,x-.5f,y-17,x+.5f,y+17,Owner.theme.text);}
                }
                VertexCount=mesh.currentVertCount;if(VertexCount>20512)throw new InvalidOperationException("Audio waveform vertex bound exceeded");
            }
        }
    }
}
