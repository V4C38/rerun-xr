using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Functional tensor slice panel. Recycles four dimension controls; MRI styles are coordinated by the workspace.</summary>
    public sealed class TensorPanelRenderer:MonoBehaviour
    {
        public static readonly Vector2 PanelSize=new Vector2(1040,960);
        public static readonly Rect PanelRect=new Rect(-520,-480,1040,960);
        public static readonly Rect GammaDecreaseRect=new Rect(178,78,156,60),GammaIncreaseRect=new Rect(342,78,156,60);
        public static readonly Rect MriPaletteRect=new Rect(-340,-422,335,60),MriResetRect=new Rect(15,-422,335,60);
        int resetButtonIndex;TMP_Text resetLabel;
        public event Action ResetSlicesRequested;
        public static readonly Rect SliceRect=new Rect(-340,-350,690,80);RoundedPanelGraphic sliceThumb,sliceFill;Rect activeSliceRect;JObject pendingSlice;
        public static Rect SliderTrackRect(int row)=>new Rect(246,10-row*68,184,60);
        public IReadOnlyList<Rect> ControlBounds=>MriLayout?new[]{SliceRect,MriPaletteRect,MriResetRect}:buttons.Take(resetButtonIndex).ToArray();
        public SceneEntity Entity{get;private set;}public TensorParameters Parameters{get;private set;}
        public TensorResidency.Resource Resource{get;private set;}
        public uint ViewId=>Entity.view_id;public bool Captured{get;private set;}
        public bool Interactive=>PanelWindowController.AllowsContent(transform)&&Resource!=null&&Pixels.enabled&&isActiveAndEnabled&&GetComponent<Canvas>().enabled&&GetComponent<CanvasGroup>().alpha>.8f;
        public bool HasLayers=>Parameters!=null&&Sliders().Length>0;
        public long LayerCount=>HasLayers?Parameters.Dimensions[Sliders()[0]]["size"].Value<long>():0;
        public long LayerIndex=>HasLayers?Parameters.Selection["indices"][Sliders()[0].ToString()].Value<long>():0;
        public void SelectLayer(float fraction){if(!HasLayers||Entity==null)return;var controls=Parameters.Controls();controls["selection"]["indices"][Sliders()[0].ToString()]=(long)System.Math.Round(Mathf.Clamp01(fraction)*(LayerCount-1));ControlsRequested?.Invoke(Entity.Key,controls);}
        public event Action<PresentationKey,JObject> ControlsRequested;public event Action<PresentationKey> SelectionRequested;
        public Material Material{get;private set;}public RawImage Pixels{get;private set;}
        public RerunPanelChrome Chrome{get;private set;}
        readonly List<Graphic> controlGraphics=new List<Graphic>();
        bool MriLayout=>Parameters!=null&&(string)Entity.Parameters["source_component"]=="Volume3D:values";
        readonly List<TMP_Text> labels=new List<TMP_Text>();readonly List<Rect> buttons=new List<Rect>();readonly List<Action<JObject>> actions=new List<Action<JObject>>();
        RerunTheme theme;TMP_FontAsset font;bool selectedSource;int firstSlider;JObject displayed;TMP_Text dimensions,status;int dragDimension=-1;double nextDrag;
        public void Initialize(RerunTheme colors,TMP_FontAsset textFont,Material template)
        {
            theme=colors;font=textFont;var canvas=GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;
            GetComponent<RectTransform>().sizeDelta=PanelSize;
            Chrome=gameObject.AddComponent<RerunPanelChrome>();Chrome.Initialize(theme,PanelIcon.Image,UiLocalization.Text("Tensor"),PanelSize);
            var pixelObject=new GameObject("Scalar tensor slice",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));pixelObject.transform.SetParent(transform,false);Pixels=pixelObject.GetComponent<RawImage>();Pixels.raycastTarget=false;Pixels.texture=Texture2D.whiteTexture;
            var shader=template!=null?template.shader:Shader.Find("RerunXR/TensorPanel");if(shader==null)throw new InvalidOperationException("TensorPanel shader missing from package");Material=new Material(shader);Pixels.material=Material;Pixels.enabled=false;
            dimensions=Text(UiLocalization.Text("Axes"),new Rect(-340,-170,500,30));status=Text(UiLocalization.Text("Scalar metadata"),new Rect(-340,-248,500,60));
            Button(new Rect(178,350,156,60),UiLocalization.Text("Width"),c=>CycleAxis(c,"width","height"));Button(new Rect(342,350,156,60),UiLocalization.Text("Height"),c=>CycleAxis(c,"height","width"));
            Button(new Rect(178,282,156,60),UiLocalization.Text("Flip X"),c=>Flip(c,"width"));Button(new Rect(342,282,156,60),UiLocalization.Text("Flip Y"),c=>Flip(c,"height"));
            Button(new Rect(178,214,320,60),UiLocalization.Text("Palette"),c=>{int i=Array.IndexOf(TensorParameters.Palettes,(string)c["colormap"]);c["colormap"]=TensorParameters.Palettes[(i+1)%TensorParameters.Palettes.Length];});
            Button(new Rect(178,146,320,60),UiLocalization.Text("Filter"),c=>{var options=new[]{"Nearest","Linear","Bicubic"};c["filter"]=options[(Array.IndexOf(options,(string)c["filter"])+1)%3];});
            Button(GammaDecreaseRect,"γ −",c=>c["gamma"]=Mathf.Max(.01f,c["gamma"].Value<float>()/1.25f));Button(GammaIncreaseRect,"γ +",c=>c["gamma"]=Mathf.Min(100,c["gamma"].Value<float>()*1.25f));
            for(int row=0;row<4;row++){int captured=row;Button(new Rect(178,10-row*68,60,60),"−",c=>StepIndex(c,captured,-1));Button(new Rect(438,10-row*68,60,60),"+",c=>StepIndex(c,captured,1));Text(UiLocalization.Text("Dimension slider"),SliderTrackRect(row));}
            Button(new Rect(178,-262,156,60),UiLocalization.Text("Dims ◀"),c=>{firstSlider=Math.Max(0,firstSlider-4);});Button(new Rect(342,-262,156,60),UiLocalization.Text("Dims ▶"),c=>{firstSlider=Math.Min(Math.Max(0,Sliders().Length-4),firstSlider+4);});
            ControlHover.Bind(RerunPanelChrome.Surface(transform,"Slice slider",SliceRect,theme.title,theme.radiusChip),theme);sliceFill=RerunPanelChrome.Surface(transform,"Slice progress",new Rect(-330,-315,0,10),theme.selection,4);sliceThumb=RerunPanelChrome.Surface(transform,"Slice thumb",new Rect(-337,-338,14,56),theme.text,7);
            string[] ranges={UiLocalization.Text("Min −"),UiLocalization.Text("Min +"),UiLocalization.Text("Max −"),UiLocalization.Text("Max +"),UiLocalization.Text("Auto range")};
            for(int i=0;i<ranges.Length;i++){int slot=i;Button(new Rect(-340+i*138,-422,130,60),ranges[i],c=>{if(slot==4){c["value_range"]=JValue.CreateNull();return;}var range=c["value_range"] as JArray??new JArray(Parameters.Low,Parameters.High);double span=range[1].Value<double>()-range[0].Value<double>();int endpoint=slot<2?0:1;range[endpoint]=range[endpoint].Value<double>()+span*(slot%2==0?-.1:.1);c["value_range"]=range;});}
            resetButtonIndex=buttons.Count;Button(MriResetRect,UiLocalization.Text("Reset slices"),c=>ResetSlicesRequested?.Invoke());resetLabel=labels[labels.Count-1];controlGraphics[resetButtonIndex].gameObject.SetActive(false);resetLabel.gameObject.SetActive(false);
        }
        TMP_Text Text(string name,Rect rect)
        {
            var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));go.transform.SetParent(transform,false);var label=go.GetComponent<TextMeshProUGUI>();label.font=font;label.fontSize=16;label.color=theme.text;label.raycastTarget=false;label.richText=false;label.textWrappingMode=TextWrappingModes.NoWrap;label.overflowMode=TextOverflowModes.Ellipsis;label.rectTransform.anchoredPosition=rect.center;label.rectTransform.sizeDelta=rect.size;label.text=name;labels.Add(label);return label;
        }
        void Button(Rect rect,string title,Action<JObject> action){var surface=UiButton.Surface(transform,title,rect,theme);controlGraphics.Add(surface);ControlHover.Bind(surface,theme);var label=Text(title,rect);label.fontSize=18;label.alignment=TextAlignmentOptions.Center;buttons.Add(rect);actions.Add(action);}
        int[] Sliders()=>Parameters==null?Array.Empty<int>():((JArray)Parameters.Selection["sliders"]).Values<int>().ToArray();
        void StepIndex(JObject controls,int row,int delta){var sliders=Sliders();int slot=firstSlider+row;if(slot>=sliders.Length)return;int dimension=sliders[slot];var indices=(JObject)controls["selection"]["indices"];long size=Parameters.Dimensions[dimension]["size"].Value<long>();long old=indices[dimension.ToString()].Value<long>();indices[dimension.ToString()]=delta<0?Math.Max(0,old-1):Math.Min(size-1,old+1);}
        void Flip(JObject controls,string axis){var value=controls["selection"][axis];if(value!=null&&value.Type!=JTokenType.Null)value["invert"]=!value["invert"].Value<bool>();}
        static int AxisIndex(JToken selection,string name)=>selection[name] is JObject axis?axis["dimension"].Value<int>():-1;
        void CycleAxis(JObject controls,string name,string peer)
        {
            var selection=(JObject)controls["selection"];int rank=Parameters.Dimensions.Count;int current=AxisIndex(selection,name);int other=AxisIndex(selection,peer);
            if(rank==1){selection[name]=new JObject{["dimension"]=0,["invert"]=false};selection[peer]=JValue.CreateNull();}
            else{int next=(current+1)%rank;if(next==other)next=(next+1)%rank;selection[name]=new JObject{["dimension"]=next,["invert"]=false};}
            var indices=(JObject)selection["indices"];var sliders=new JArray();for(int d=0;d<rank;d++){bool shown=AxisIndex(selection,"width")==d||AxisIndex(selection,"height")==d;if(shown)indices.Remove(d.ToString());else{if(indices[d.ToString()]==null)indices[d.ToString()]=Parameters.Dimensions[d]["size"].Value<long>()/2;sliders.Add(d);}}selection["sliders"]=sliders;firstSlider=0;
        }
        public void SetSelected(PresentationKey? key){selectedSource=key.HasValue&&Entity!=null&&key.Value.EntityIndex==Entity.entity_idx;Chrome?.SetState(false,selectedSource);}
        public void ClearData(){Pixels.enabled=false;Resource=null;CancelGesture();}
        public void SetPresentation(SceneEntity entity,TensorParameters parameters,TensorResidency.Resource resource)
        {
            Entity=entity;Parameters=parameters;Resource=resource;displayed=parameters.Controls();parameters.Validate(resource.Tile);
            Material.SetBuffer("_Scalars",resource.Buffer);Material.SetInteger("_Width",parameters.Width);Material.SetInteger("_Height",parameters.Height);Material.SetInteger("_Colormap",parameters.Colormap);Material.SetInteger("_Filter",parameters.Filter);Material.SetVector("_Range",new Vector4(parameters.Low,parameters.High,0,0));Material.SetFloat("_Gamma",parameters.Gamma);
            float scale=MriLayout?Mathf.Min(960f/parameters.Width,680f/parameters.Height):Mathf.Min(500f/parameters.Width,360f/parameters.Height);Pixels.rectTransform.anchoredPosition=MriLayout?new Vector2(0,55):new Vector2(-90,50);Pixels.rectTransform.sizeDelta=new Vector2(parameters.Width*scale,parameters.Height*scale);Pixels.enabled=true;Chrome.Title.text=(string)entity.Parameters["entity_path"];Chrome.Metadata.text=$"{(string)entity.Parameters["source_dtype"]} · {parameters.Width}×{parameters.Height} · {entity.rate.delivered_hz:0.#}/{entity.rate.source_hz:0.#} Hz";
            Redraw();ApplyMriLayout();
        }
        void ApplyMriLayout(){if(!MriLayout)return;dimensions.gameObject.SetActive(false);status.gameObject.SetActive(false);for(int i=0;i<controlGraphics.Count;i++)controlGraphics[i].gameObject.SetActive(i==4||i==resetButtonIndex);foreach(var label in labels)label.gameObject.SetActive(false);var paletteLabel=labels[6];paletteLabel.gameObject.SetActive(true);resetLabel.gameObject.SetActive(true);var area=MriPaletteRect;var fill=controlGraphics[4].rectTransform;fill.anchoredPosition=area.center;fill.sizeDelta=area.size;paletteLabel.rectTransform.anchoredPosition=area.center;paletteLabel.rectTransform.sizeDelta=area.size;}
        string AxisLabel(string axis){var selected=Parameters.Selection[axis];if(selected==null||selected.Type==JTokenType.Null)return UiLocalization.Text(axis=="width"?"Width":"Height")+": —";int d=selected["dimension"].Value<int>();return UiLocalization.Text(axis=="width"?"Width":"Height")+": "+((string)Parameters.Dimensions[d]["name"]??"dim "+d)+(selected["invert"].Value<bool>()?" ←":" →");}
        void Redraw()
        {
            dimensions.text=AxisLabel("width")+" · "+AxisLabel("height");status.text=UiLocalization.Format("Range {0:G5}…{1:G5} · γ {2:G3} · {3} · {4}",Parameters.Low,Parameters.High,Parameters.Gamma,TensorParameters.Palettes[Parameters.Colormap-1],UiLocalization.Text((string)Parameters.Raw["filter"]));
            // Label slots are fixed, including all four recycled slider rows.
            labels[2].text=AxisLabel("width");labels[3].text=AxisLabel("height");labels[6].text=TensorParameters.Palettes[Parameters.Colormap-1];labels[7].text=UiLocalization.Text((string)Parameters.Raw["filter"]);
            var sliders=Sliders();if(sliceThumb!=null){bool available=sliders.Length>0;sliceThumb.gameObject.SetActive(available);sliceFill.gameObject.SetActive(available);if(available){int d=sliders[0];long n=Parameters.Dimensions[d]["size"].Value<long>();float f=n<=1?0:Parameters.Selection["indices"][d.ToString()].Value<long>()/(float)(n-1);sliceThumb.rectTransform.anchoredPosition=new Vector2(-330+670*f,-310);sliceFill.rectTransform.anchoredPosition=new Vector2(-330+335*f,-310);sliceFill.rectTransform.sizeDelta=new Vector2(670*f,10);}}firstSlider=Math.Min(firstSlider,Math.Max(0,sliders.Length-1));
            for(int row=0;row<4;row++){int slot=firstSlider+row;var label=labels[12+row*3];label.text=slot<sliders.Length?"d"+sliders[slot]+"  "+Parameters.Selection["indices"][sliders[slot].ToString()]+"/"+(Parameters.Dimensions[sliders[slot]]["size"].Value<long>()-1):"—";}
        }
        public bool RaycastDistance(Ray ray,out float distance){distance=0;return Interactive&&new Plane(transform.forward,transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));}
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance){distance=Mathf.Abs(Vector3.Dot(tip-transform.position,transform.forward));ray=new Ray(tip-transform.forward*.1f,transform.forward);return Interactive&&distance<=.012f&&PanelRect.Contains((Vector2)transform.InverseTransformPoint(tip));}
        internal int SliderAt(Vector2 point)
        {
            if(Parameters==null)return -1;
            var sliders=Sliders();
            if(SliceRect.Contains(point)&&sliders.Length>0)return 0;
            if(!MriLayout)
                for(int row=0;row<4;row++)
                    if(SliderTrackRect(row).Contains(point)&&firstSlider+row<sliders.Length)return 1+row;
            return -1;
        }
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            bool hit=RaycastDistance(ray,out var distance);Chrome.SetState(hit,selectedSource);var point=(Vector2)transform.InverseTransformPoint(ray.GetPoint(distance));if(!held){GetComponent<MotionSystem>()?.HoldContentPose(false);if(dragDimension>=0&&Parameters!=null&&distance>=0){var final=(JObject)displayed.DeepClone();long size=Parameters.Dimensions[dragDimension]["size"].Value<long>();final["selection"]["indices"][dragDimension.ToString()]=(long)Math.Round(Mathf.Clamp01((point.x-activeSliceRect.x)/activeSliceRect.width)*(double)(size-1));pendingSlice=final;}if(pendingSlice!=null){ControlsRequested?.Invoke(Entity.Key,pendingSlice);pendingSlice=null;}Captured=false;dragDimension=-1;return;}if(!hit||Parameters==null)return;
            if(pressed){GetComponent<MotionSystem>()?.HoldContentPose(true);Captured=true;SelectionRequested?.Invoke(Entity.Key);for(int i=0;i<buttons.Count;i++)if((!MriLayout&&i!=resetButtonIndex&&buttons[i].Contains(point)||MriLayout&&(i==4&&MriPaletteRect.Contains(point)||i==resetButtonIndex&&MriResetRect.Contains(point)))){var controls=(JObject)displayed.DeepClone();actions[i](controls);if(!JToken.DeepEquals(controls,displayed))ControlsRequested?.Invoke(Entity.Key,controls);else Redraw();return;}
                var sliders=Sliders();if(SliceRect.Contains(point)&&sliders.Length>0){dragDimension=sliders[0];activeSliceRect=new Rect(SliceRect.x+10,SliceRect.y,SliceRect.width-20,SliceRect.height);nextDrag=0;}if(!MriLayout)for(int row=0;row<4;row++)if(SliderTrackRect(row).Contains(point)&&firstSlider+row<sliders.Length){dragDimension=sliders[firstSlider+row];activeSliceRect=SliderTrackRect(row);nextDrag=0;break;}}
            if(dragDimension>=0){var controls=(JObject)displayed.DeepClone();long size=Parameters.Dimensions[dragDimension]["size"].Value<long>();double index=Math.Round(Mathf.Clamp01((point.x-activeSliceRect.x)/activeSliceRect.width)*(double)(size-1));controls["selection"]["indices"][dragDimension.ToString()]=(long)index;pendingSlice=controls;if(Time.unscaledTimeAsDouble>=nextDrag){nextDrag=Time.unscaledTimeAsDouble+.1;ControlsRequested?.Invoke(Entity.Key,controls);}}
        }
        public void Release(){GetComponent<MotionSystem>()?.HoldContentPose(false);if(pendingSlice!=null&&Entity!=null){ControlsRequested?.Invoke(Entity.Key,pendingSlice);pendingSlice=null;}Captured=false;dragDimension=-1;Chrome?.SetState(false,selectedSource);}
        internal void CancelGesture(){GetComponent<MotionSystem>()?.HoldContentPose(false);pendingSlice=null;Captured=false;dragDimension=-1;Chrome?.SetState(false,selectedSource);}
        void OnDisable()=>CancelGesture();
        void OnDestroy(){if(Material!=null){if(Application.isPlaying)Destroy(Material);else DestroyImmediate(Material);}}
    }
}
