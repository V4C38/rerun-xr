using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        GameObject assistantPlot;
        string assistantPlotViewId;
        AssistantEvidencePlot assistantPlotGraphic;
        Canvas assistantPlotCanvas;
        CanvasGroup assistantPlotGroup;
        AssistantCameraReceipt assistantPlotReceipt;
        AssistantCameraReceipt assistantClearReceipt;
        string assistantClearId;
        public event Action AssistantHighlightGroupRemoved;
        readonly List<uint> assistantHighlightEntities = new List<uint>();
        readonly List<FeatureAnnotation> assistantHighlights = new List<FeatureAnnotation>();
        public bool ShowAssistantHighlightGroup(IReadOnlyList<uint> entities, IReadOnlyList<string> titles,
            IReadOnlyList<Color> colors, out string[] viewIds)
        {
            viewIds = null;
            if (!Ready || !AssistantContentVisible || view == null || entities == null || titles == null || colors == null ||
                entities.Count < 1 || entities.Count > 6 || titles.Count != entities.Count || colors.Count != entities.Count) return false;
            var seen = new HashSet<uint>();
            for (int i=0;i<entities.Count;i++)
                if (!seen.Add(entities[i]) || !TryAssistantPresentedSource(entities[i], out _,out _)) return false;
            ClearAssistantHighlightGroup();
            viewIds = new string[entities.Count];
            for (int i=0;i<entities.Count;i++)
            {
                uint entity = entities[i];
                TryAssistantPresentedSource(entity, out var bounds,out _);
                var node = new GameObject("Assistant source highlight"); node.transform.SetParent(transform, false);
                var annotation = node.AddComponent<FeatureAnnotation>();
                var lastPosition = bounds.center;
                annotation.Initialize(view, theme, (i+1).ToString(CultureInfo.InvariantCulture)+". "+BoundedCaption(titles[i], UiLocalization.Text("Recording object")),
                    null, () => { if (TryAssistantPresentedSource(entity,out var current,out _)) lastPosition=current.center; return lastPosition; },
                    Mathf.Clamp(bounds.extents.magnitude,.025f,.18f),
                    () => AssistantLabelOrigin(annotation, lastPosition, new Vector2(310,64)) - lastPosition);
                annotation.VisibilityConstraint=()=>AssistantContentVisible&&TryAssistantPresentedSource(entity,out var visibleBounds,out _)&&AssistantBoundsInView(visibleBounds);
                annotation.SetAccent(colors[i]); annotation.Show(); assistantHighlights.Add(annotation); assistantHighlightEntities.Add(entity);
                viewIds[i] = "assistant-highlight-"+node.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            }
            return true;
        }
        public bool AssistantHighlightGroupPresented(string[] viewIds)
        {
            if (!AssistantContentVisible || viewIds == null || viewIds.Length != assistantHighlights.Count || viewIds.Length == 0) return false;
            for (int i=0;i<viewIds.Length;i++)
            {
                var annotation = assistantHighlights[i];
                if (!TryAssistantPresentedSource(assistantHighlightEntities[i],out var bounds,out _) || !AssistantBoundsInView(bounds) || annotation == null || !annotation.gameObject.activeInHierarchy || !annotation.IsPresented ||
                    viewIds[i] != "assistant-highlight-"+annotation.gameObject.GetInstanceID().ToString(CultureInfo.InvariantCulture)) return false;
            }
            return true;
        }
        public void ClearAssistantHighlightGroup()
        {
            bool removed=assistantHighlights.Count!=0;
            foreach (var annotation in assistantHighlights)
                if (annotation != null) { annotation.Hide(); annotation.gameObject.SetActive(false); Destroy(annotation.gameObject); }
            assistantHighlights.Clear(); assistantHighlightEntities.Clear();
            if(removed)AssistantHighlightGroupRemoved?.Invoke();
        }
        public bool ClearAssistantHighlightGroup(IReadOnlyList<string> expectedViews)
        {
            if(expectedViews==null||expectedViews.Count!=assistantHighlights.Count)return false;
            for(int i=0;i<expectedViews.Count;i++)if(assistantHighlights[i]==null||expectedViews[i]!="assistant-highlight-"+assistantHighlights[i].gameObject.GetInstanceID().ToString(CultureInfo.InvariantCulture))return false;
            ClearAssistantHighlightGroup();return true;
        }
        public bool ClearAssistantHighlights(out string clearId)
        {
            clearId=null;if(view==null)return false;ClearAssistantHighlightGroup();ClearAssistantRegions();ClearAssistantWorldPaths();
            int requestedFrame=Time.frameCount;if(assistantClearReceipt==null)assistantClearReceipt=gameObject.AddComponent<AssistantCameraReceipt>();
            assistantClearReceipt.Initialize(view,()=>Time.frameCount>requestedFrame&&assistantHighlights.Count==0&&assistantRegions.Count==0&&assistantWorldPath==null);
            clearId=assistantClearId="assistant-clear-"+Guid.NewGuid().ToString("N");return true;
        }
        public bool AssistantHighlightsCleared(string clearId)=>clearId!=null&&clearId==assistantClearId&&assistantClearReceipt!=null&&assistantClearReceipt.Presented;

        /// <summary>Renders only trusted, source-bound observations supplied by the action adapter.</summary>
        public bool ShowAssistantDataPlot(string title, string xLabel, string yLabel,
            IReadOnlyList<Vector2> samples, IReadOnlyList<bool> breaks, out string viewId)
        {
            viewId = null;
            if (!Ready || samples == null || samples.Count < 1 || samples.Count > 10000 ||
                breaks == null || breaks.Count != samples.Count || view == null) return false;
            foreach (var p in samples)
                if (float.IsNaN(p.x) || float.IsInfinity(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.y)) return false;
            ClearAssistantDataPlots();
            var root = new GameObject("Assistant evidence plot", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup), typeof(GraphicRaycaster));
            root.transform.SetParent(transform, false);
            root.transform.localScale = Vector3.one * .000625f * theme.xrScale;
            assistantPlotCanvas=root.GetComponent<Canvas>();assistantPlotGroup=root.GetComponent<CanvasGroup>();
            assistantPlotCanvas.renderMode = RenderMode.WorldSpace;
            var camera = view.transform;
            root.transform.position = camera.position + camera.forward * 1.15f + camera.right * .35f;
            root.transform.rotation = camera.rotation;
            var chrome = root.AddComponent<RerunPanelChrome>();
            chrome.Initialize(theme, PanelIcon.Plot, BoundedCaption(title, UiLocalization.Text("Recording observations")), new Vector2(640, 420));
            chrome.Metadata.text = UiLocalization.Text("SOURCE DATA");
            var plotArea = new Rect(-250, -110, 510, 250);
            var graphic = new GameObject("Evidence series", typeof(RectTransform), typeof(CanvasRenderer), typeof(AssistantEvidencePlot)).GetComponent<AssistantEvidencePlot>();
            graphic.transform.SetParent(root.transform, false);
            graphic.rectTransform.anchoredPosition = plotArea.center;
            graphic.rectTransform.sizeDelta = plotArea.size;
            graphic.color = theme.selection;
            graphic.raycastTarget = false;
            graphic.SetSamples(samples, breaks);
            RerunPanelChrome.Label(root.transform, BoundedCaption(xLabel, UiLocalization.Text("Source X")), new Rect(-240,-175,480,30), theme, 17);
            RerunPanelChrome.Label(root.transform, BoundedCaption(yLabel, UiLocalization.Text("Source Y")), new Rect(-280,145,550,26), theme, 17);
            RerunPanelChrome.Label(root.transform, graphic.RangeLabel, new Rect(-280,-145,550,26), theme, 14, true);
            assistantPlot = root;
            viewId = assistantPlotViewId = "assistant-plot-" + root.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            assistantPlotGraphic=graphic;
            assistantPlotReceipt=root.AddComponent<AssistantCameraReceipt>();assistantPlotReceipt.Initialize(view,AssistantDataPlotEligible);
            UpdateAssistantPlotPresentation();
            Canvas.ForceUpdateCanvases();
            return root.activeInHierarchy && root.GetComponent<Canvas>().isActiveAndEnabled;
        }
        void UpdateAssistantPlotPresentation()
        {
            if(assistantPlot==null)return;bool visible=Ready&&AssistantContentVisible;
            assistantPlotCanvas.enabled=visible;assistantPlotGroup.alpha=visible?AssistantContentOpacity:0;
            assistantPlotGroup.interactable=assistantPlotGroup.blocksRaycasts=visible&&motion.Interactive;
            // A reveal needs a fresh completed camera frame; a pre-hide receipt cannot establish it.
            if(!visible)assistantPlotReceipt.Initialize(view,AssistantDataPlotEligible);
        }
        bool AssistantDataPlotEligible()
        {
            if(!Ready||!AssistantContentVisible||assistantPlot==null||!assistantPlot.activeInHierarchy||assistantPlotGraphic==null||!assistantPlotGraphic.isActiveAndEnabled||assistantPlotCanvas==null||!assistantPlotCanvas.isActiveAndEnabled||assistantPlotGroup==null||assistantPlotGroup.alpha<=.001f)return false;
            var mesh=assistantPlotGraphic.canvasRenderer.GetMesh();if(mesh==null||mesh.vertexCount==0)return false;
            var corners=new Vector3[4];assistantPlotGraphic.rectTransform.GetWorldCorners(corners);var bounds=new Bounds(corners[0],Vector3.zero);for(int i=1;i<corners.Length;i++)bounds.Encapsulate(corners[i]);return AssistantBoundsInView(bounds);
        }
        public bool AssistantDataPlotPresented(string viewId)=>viewId!=null&&viewId==assistantPlotViewId&&AssistantDataPlotEligible()&&assistantPlotReceipt!=null&&assistantPlotReceipt.Presented;
        public bool TryAssistantDataPlotBounds(string viewId,out Bounds bounds)
        {
            bounds=default;if(!Ready||!AssistantContentVisible||assistantPlot==null||!assistantPlot.activeInHierarchy||viewId!=assistantPlotViewId)return false;var corners=new Vector3[4];assistantPlot.GetComponent<RectTransform>().GetWorldCorners(corners);bounds=new Bounds(corners[0],Vector3.zero);for(int i=1;i<corners.Length;i++)bounds.Encapsulate(corners[i]);return true;
        }
        static string BoundedCaption(string text, string fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            return text.Length <= 180 ? text : text.Substring(0, 177) + "…";
        }
        public void ClearAssistantDataPlots()
        {
            if (assistantPlot == null) return;
            assistantPlot.SetActive(false); Destroy(assistantPlot); assistantPlot = null;
            assistantPlotViewId=null;assistantPlotGraphic=null;assistantPlotCanvas=null;assistantPlotGroup=null;assistantPlotReceipt=null;
        }
        public bool ClearAssistantDataPlots(string expectedViewId)
        {if(expectedViewId==null||expectedViewId!=assistantPlotViewId)return false;ClearAssistantDataPlots();return true;}
    }

    /// <summary>Bounded UI geometry with explicit discontinuities and source-axis ranges.</summary>
    public sealed class AssistantEvidencePlot : MaskableGraphic
    {
        Vector2[] samples = Array.Empty<Vector2>();
        bool[] breaks = Array.Empty<bool>();
        Vector2 minimum, maximum;
        public string RangeLabel { get; private set; }
        public void SetSamples(IReadOnlyList<Vector2> values, IReadOnlyList<bool> discontinuities)
        {
            samples = new Vector2[values.Count]; breaks = new bool[values.Count];
            minimum = maximum = values[0];
            for (int i=0;i<values.Count;i++) { samples[i]=values[i]; breaks[i]=discontinuities[i]; minimum=Vector2.Min(minimum,values[i]); maximum=Vector2.Max(maximum,values[i]); }
            RangeLabel = string.Format(CultureInfo.InvariantCulture,"X {0:G5} … {1:G5}    Y {2:G5} … {3:G5}",minimum.x,maximum.x,minimum.y,maximum.y);
            SetVerticesDirty();
        }
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear(); var rect=rectTransform.rect;
            Vector2 Map(Vector2 v) => new Vector2(rect.xMin+rect.width*(maximum.x==minimum.x?.5f:(float)(((double)v.x-minimum.x)/((double)maximum.x-minimum.x))), rect.yMin+rect.height*(maximum.y==minimum.y?.5f:(float)(((double)v.y-minimum.y)/((double)maximum.y-minimum.y))));
            void Segment(Vector2 a,Vector2 b,float width)
            {
                var offset=(b-a).sqrMagnitude<.00001f?Vector2.up*width:new Vector2(-(b-a).y,(b-a).x).normalized*width;
                int n=mesh.currentVertCount;
                mesh.AddVert(a-offset,color,Vector2.zero);mesh.AddVert(a+offset,color,Vector2.zero);mesh.AddVert(b+offset,color,Vector2.zero);mesh.AddVert(b-offset,color,Vector2.zero);
                mesh.AddTriangle(n,n+1,n+2);mesh.AddTriangle(n,n+2,n+3);
            }
            for(int i=0;i<samples.Length;i++)
            {
                var p=Map(samples[i]);
                if(i>0&&!breaks[i]) Segment(Map(samples[i-1]),p,1.2f);
                else Segment(p-Vector2.right*1.8f,p+Vector2.right*1.8f,1.8f);
            }
        }
    }
}
