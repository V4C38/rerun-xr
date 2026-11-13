using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    public enum PanelIcon { Spatial, Image, Plot, Entities, Tabs, Play, Pause, Visible, Hidden, Filter, Close, Chevron, Reset, ZoomIn, ZoomOut }
    public static class RerunPanelIcons
    {
        static readonly Dictionary<PanelIcon,Sprite> icons=new Dictionary<PanelIcon,Sprite>();
        static readonly string[] names={"view_3d","view_2d","view_timeseries","view_text","container_tabs","play","pause","visible","invisible","filter","chrome_close","chevron","reset","zoom_in","zoom_out"};
        public static Sprite Get(PanelIcon icon)
        {
            if(icons.TryGetValue(icon,out var cached)&&cached!=null)return cached;
            var texture=Resources.Load<Texture2D>("RerunXR/Icons/"+names[(int)icon]);
            if(texture==null)return null;
            var sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
            sprite.name="Pinned Rerun "+names[(int)icon];icons[icon]=sprite;return sprite;
        }
    }
    /// <summary>Code-native rounded geometry; no per-panel bitmap allocation.</summary>
    public sealed class RoundedPanelGraphic : MaskableGraphic
    {
        public float Radius=6;
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();var rect=rectTransform.rect;var radius=Mathf.Min(Radius,Mathf.Min(rect.width,rect.height)*.5f);
            if(rect.width<=0||rect.height<=0)return;
            mesh.AddVert(rect.center,color,new Vector2(.5f,.5f));
            for(int corner=0;corner<4;corner++) {
                var center=new Vector2(corner==0||corner==3?rect.xMax-radius:rect.xMin+radius,corner<2?rect.yMax-radius:rect.yMin+radius);
                for(int step=0;step<=8;step++) {var angle=(corner*90+step*90f/8)*Mathf.Deg2Rad;var p=center+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius;mesh.AddVert(p,color,new Vector2(Mathf.InverseLerp(rect.xMin,rect.xMax,p.x),Mathf.InverseLerp(rect.yMin,rect.yMax,p.y)));}
            }
            for(int i=0;i<36;i++)mesh.AddTriangle(0,i+1,(i+1)%36+1);
        }
    }
    /// <summary>Camera action glyph drawn as UI geometry at any panel scale.</summary>
    public sealed class CameraActionGraphic : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();var rect=rectTransform.rect;var scale=Mathf.Min(rect.width,rect.height)/30f;
            void Quad(float x,float y,float width,float height)
            {
                int start=mesh.currentVertCount;
                foreach(var point in new[]{new Vector2(x,y),new Vector2(x+width,y),new Vector2(x+width,y+height),new Vector2(x,y+height)})mesh.AddVert(rect.center+point*scale,color,Vector2.zero);
                mesh.AddTriangle(start,start+1,start+2);mesh.AddTriangle(start,start+2,start+3);
            }
            Quad(-13,-10,26,2);Quad(-13,7,26,2);Quad(-13,-8,2,15);Quad(11,-8,2,15);Quad(-6,9,12,3);
            for(int i=0;i<32;i++)
            {
                float a=i*Mathf.PI/16,b=(i+1)*Mathf.PI/16;int start=mesh.currentVertCount;
                foreach(var point in new[]{new Vector2(Mathf.Cos(a),Mathf.Sin(a))*6,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*6,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*4,new Vector2(Mathf.Cos(a),Mathf.Sin(a))*4})mesh.AddVert(rect.center+point*scale,color,Vector2.zero);
                mesh.AddTriangle(start,start+1,start+2);mesh.AddTriangle(start,start+2,start+3);
            }
        }
    }
    /// <summary>Shared title row, icon, hairline, rounded surface and black content well.</summary>
    public sealed class RerunPanelChrome : MonoBehaviour
    {
        internal static readonly List<RerunPanelChrome> Active=new List<RerunPanelChrome>();
        void OnEnable(){if(!Active.Contains(this))Active.Add(this);}
        void OnDisable(){Active.Remove(this);}
        internal RoundedPanelGraphic DepthSurface=>panelSurface;
        internal RoundedPanelGraphic DepthTitle=>titleSurface;
        internal RoundedPanelGraphic DepthWell=>dataWell;
        RerunTheme theme;RectTransform headerRoot;
        RoundedPanelGraphic rim,titleSurface,panelSurface,dataWell;
        Image titleIcon; Rect fullTitleRect; public bool TitleVisible{get;private set;}=true;
        public Text Title {get;private set;}
        public Text Metadata {get;private set;}
        public Vector2 PanelSize {get;private set;}
        public Rect ContentRect {get;private set;}
        public Rect TitleRect {get;private set;}
        // Grabbing remains available when a recorded blueprint hides visual chrome.
        public Rect GrabRect=>fullTitleRect;
        public int ChromeNodeCount=>7;
        public bool Hovered {get;private set;}
        public bool Selected {get;private set;}
        public void Initialize(RerunTheme colors,PanelIcon icon,string title,Vector2 size)
        {
            if(!Active.Contains(this))Active.Add(this);
            theme=colors;PanelSize=size;GetComponent<RectTransform>().sizeDelta=size;
            var rect=new Rect(-size.x/2,-size.y/2,size.x,size.y);
            rim=Surface(transform,"Panel hairline",rect,theme.stroke,theme.radiusPanel);
            panelSurface=Surface(transform,"Panel surface",Inset(rect,theme.hairline),theme.panel,theme.radiusPanel-theme.hairline);
            TitleRect=new Rect(rect.x+1,rect.yMax-theme.titleBarHeight-1,rect.width-2,theme.titleBarHeight);
            fullTitleRect=TitleRect;
            titleSurface=Surface(transform,"Title row",TitleRect,theme.title,theme.radiusPanel-1);
            titleIcon=Icon(transform,icon,new Rect(rect.x+theme.viewPadding,TitleRect.center.y-7,14,14),theme.text);
            Title=Label(transform,title,new Rect(rect.x+theme.viewPadding+22,TitleRect.y,rect.width-190,TitleRect.height),theme,20);
            Metadata=Label(transform,"",new Rect(rect.xMax-150,TitleRect.y,138,TitleRect.height),theme,theme.smallSize,true);Metadata.alignment=TextAnchor.MiddleRight;Metadata.color=theme.textSubdued;
            if(headerRoot==null){var header=new GameObject("Full-height title",typeof(RectTransform));header.transform.SetParent(transform,false);headerRoot=header.GetComponent<RectTransform>();foreach(var graphic in new Graphic[]{titleSurface,titleIcon,Title,Metadata})graphic.transform.SetParent(headerRoot,false);}
            headerRoot.sizeDelta=size;
            ContentRect=new Rect(rect.x+theme.viewPadding,rect.y+theme.viewPadding,rect.width-2*theme.viewPadding,rect.height-theme.titleBarHeight-2*theme.viewPadding);
            dataWell=Surface(transform,"Data well",ContentRect,theme.dataWell,theme.radiusWell);

            PanelWindowController.Attach(this,theme);
        }
        public void ApplyHeaderReveal(float vertical){if(headerRoot==null)return;float inverse=1/Mathf.Max(.00001f,vertical);headerRoot.localScale=new Vector3(1,inverse,1);headerRoot.anchoredPosition=new Vector2(0,PanelSize.y*.5f*(1-inverse));headerRoot.SetAsLastSibling();}
        public void Resize(Vector2 size)
        {
            PanelSize=size;if(headerRoot!=null)headerRoot.sizeDelta=size;GetComponent<RectTransform>().sizeDelta=size;var rect=Bounds(size);
            void Place(Graphic graphic,Rect area){graphic.rectTransform.anchoredPosition=area.center;graphic.rectTransform.sizeDelta=area.size;}
            Place(rim,rect);Place(panelSurface,Inset(rect,theme.hairline));
            fullTitleRect=new Rect(rect.x+1,rect.yMax-theme.titleBarHeight-1,rect.width-2,theme.titleBarHeight);TitleRect=TitleVisible?fullTitleRect:Rect.zero;
            Place(titleSurface,fullTitleRect);Place(titleIcon,new Rect(rect.x+theme.viewPadding,fullTitleRect.center.y-7,14,14));
            Place(Title,new Rect(rect.x+theme.viewPadding+22,fullTitleRect.y,rect.width-190,fullTitleRect.height));Place(Metadata,new Rect(rect.xMax-150,fullTitleRect.y,138,fullTitleRect.height));
            ContentRect=new Rect(rect.x+theme.viewPadding,rect.y+theme.viewPadding,rect.width-2*theme.viewPadding,rect.height-theme.titleBarHeight-2*theme.viewPadding);Place(dataWell,ContentRect);
        }
        public void LiftTitle(float amount){fullTitleRect.y+=amount;if(TitleVisible)TitleRect=fullTitleRect;foreach(var graphic in new Graphic[]{titleSurface,titleIcon,Title,Metadata})if(graphic!=null)graphic.rectTransform.anchoredPosition+=Vector2.up*amount;}
        public void SetTitleVisible(bool visible){if(TitleVisible==visible)return;TitleVisible=visible;TitleRect=visible?fullTitleRect:Rect.zero;titleSurface?.gameObject.SetActive(visible);titleIcon?.gameObject.SetActive(visible);Title?.gameObject.SetActive(visible);Metadata?.gameObject.SetActive(visible);}
        public void SetState(bool hover,bool selected)
        {
            Hovered=hover;Selected=selected;
            if(rim!=null)rim.color=selected?theme.selection:hover?theme.focus:theme.stroke;
            if(titleSurface!=null)titleSurface.color=hover?theme.hover:theme.title;
        }
        public static Vector2 SizeForContent(Vector2 minimum,float highestContentEdge)=>new Vector2(minimum.x,Mathf.Max(minimum.y,2*(highestContentEdge+RerunTheme.DefaultTitleBarHeight+RerunTheme.DefaultViewPadding)));
        public static Rect Bounds(Vector2 size)=>new Rect(-size.x/2,-size.y/2,size.x,size.y);
        public static Rect Inset(Rect rect,float amount)=>new Rect(rect.x+amount,rect.y+amount,rect.width-2*amount,rect.height-2*amount);
        public static RoundedPanelGraphic Surface(Transform parent,string name,Rect rect,Color color,float radius=0)
        {
            var go=new GameObject(UiLocalization.Original(name),typeof(RectTransform),typeof(CanvasRenderer),typeof(RoundedPanelGraphic));go.transform.SetParent(parent,false);
            var graphic=go.GetComponent<RoundedPanelGraphic>();graphic.Radius=radius;graphic.material=UiSurfaceMaterial.Shared;graphic.color=color;graphic.raycastTarget=false;graphic.rectTransform.anchoredPosition=rect.center;graphic.rectTransform.sizeDelta=rect.size;return graphic;
        }
        public static Text Label(Transform parent,string value,Rect rect,RerunTheme theme,float size,bool mono=false)
        {
            var go=new GameObject("Rerun label",typeof(RectTransform),typeof(Text));go.transform.SetParent(parent,false);
            var text=go.GetComponent<Text>();text.font=UiLocalization.FontFor(mono?theme.MonoFont:theme.EnglishBodyFont,value);text.fontSize=theme.Size(size);text.text=value;text.color=theme.text;text.raycastTarget=false;text.supportRichText=false;text.alignment=TextAnchor.MiddleLeft;
            if(value=="<"||value==">"||(value==UiLocalization.Text("Previous")||value==UiLocalization.Text("Prev"))||value==UiLocalization.Text("Next")||value==UiLocalization.Text("Page up")||value==UiLocalization.Text("Page down"))
            {
                var arrow=new GameObject("Navigation icon",typeof(RectTransform),typeof(CanvasRenderer),typeof(NavigationArrowGraphic));arrow.transform.SetParent(go.transform,false);
                var graphic=arrow.GetComponent<NavigationArrowGraphic>();graphic.Direction=value=="<"||(value==UiLocalization.Text("Previous")||value==UiLocalization.Text("Prev"))?Vector2.left:value==UiLocalization.Text("Page up")?Vector2.up:value==UiLocalization.Text("Page down")?Vector2.down:Vector2.right;graphic.color=theme.text;graphic.raycastTarget=false;graphic.rectTransform.sizeDelta=new Vector2(20,20);graphic.rectTransform.anchoredPosition=value=="<"||value==">"?Vector2.zero:new Vector2(-rect.width*.5f-2,0);
                if(value=="<"||value==">")text.text="";else{rect.x+=28;rect.width-=28;}
            }
            text.horizontalOverflow=HorizontalWrapMode.Wrap;text.verticalOverflow=VerticalWrapMode.Truncate;text.rectTransform.anchoredPosition=rect.center;text.rectTransform.sizeDelta=rect.size;UiLocalization.BindFont(text,mono?theme.MonoFont:theme.EnglishBodyFont);return text;
        }
        public static Image Icon(Transform parent,PanelIcon icon,Rect rect,Color color)
        {
            var go=new GameObject("Rerun "+icon+" icon",typeof(RectTransform),typeof(Image));go.transform.SetParent(parent,false);
            var image=go.GetComponent<Image>();image.sprite=RerunPanelIcons.Get(icon);image.color=color;image.raycastTarget=false;image.preserveAspect=true;image.rectTransform.anchoredPosition=rect.center;image.rectTransform.sizeDelta=rect.size;return image;
        }
    }
}
