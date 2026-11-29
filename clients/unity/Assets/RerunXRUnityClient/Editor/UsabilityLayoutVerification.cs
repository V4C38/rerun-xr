#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual UI geometry, source eye/focus selection, paging and readable browser placement.</summary>
    public static class UsabilityLayoutVerification
    {
        sealed class MemoryStore : IWorkspacePreferenceStore
        {
            readonly Dictionary<string,string> values=new Dictionary<string,string>();
            public string? Read(string key)=>values.TryGetValue(key,out var value)?value:null;
            public void Write(string key,string value)=>values[key]=value;
            public void Flush(){}
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("UI usability: "+message);}
        static int CheckLayout(string name,Rect bounds,IEnumerable<Rect> values)
        {
            var controls=values.ToArray();
            for(int i=0;i<controls.Length;i++)
            {
                var rect=controls[i];
                Need(rect.width>=60&&rect.height>=60,name+" undersized control "+i+": "+rect);
                Need(rect.yMax<=bounds.yMax-RerunTheme.DefaultTitleBarHeight-RerunTheme.DefaultViewPadding,name+" control intrudes into title or header padding "+i);
                Need(rect.xMin>=bounds.xMin&&rect.xMax<=bounds.xMax&&rect.yMin>=bounds.yMin&&rect.yMax<=bounds.yMax,name+" clipped control "+i);
                for(int j=0;j<i;j++)Need(!rect.Overlaps(controls[j]),name+" overlapping controls "+i+"/"+j);
            }
            return controls.Length;
        }
        static void Click(ReplayWorkspacePanels browser,Transform panel,Rect rect)
        {
            var point=panel.TransformPoint(rect.center);
            var ray=new Ray(point-panel.forward*.3f,panel.forward);
            browser.Pointer(ray,true,true);Need(browser.Captured,"entity browser did not capture its visible control");
            browser.Pointer(ray,false,false);Need(!browser.Captured,"entity browser retained released control");
        }
        static void VerifyActionableSources()
        {
            var repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../../.."));
            var fixture=JObject.Parse(File.ReadAllText(Path.Combine(repo,"tests/fixtures/ui/actionable-sources.json")));
            foreach(var item in (JArray)fixture["cases"]!){
                var entity=item["entity"]!.ToObject<SceneEntity>()!;var expected=((JArray)item["expected_sources"]!).Values<uint>().OrderBy(id=>id).ToArray();
                var actual=ActionableEntityDescriptor.SourceIds(entity).OrderBy(id=>id).ToArray();
                Need(actual.SequenceEqual(expected),"contributor schema differs: "+item["name"]);
                var rows=ActionableEntityDescriptor.Build(new[]{entity},null);
                Need(rows.Select(row=>row.Key.EntityIndex).OrderBy(id=>id).SequenceEqual(expected),"browser admits provenance or omits contributors: "+item["name"]);
                if(expected.Length==1&&expected[0]==entity.entity_idx)
                    Need(!actual.Any(id=>id!=entity.entity_idx),"visible transform ancestor retains hidden own-source geometry");
            }
            var raster=fixture["cases"]!.First(item=>(string)item["name"]! =="image retains base and actual overlays")["entity"]!.ToObject<SceneEntity>()!;
            var original=(JObject)raster.Parameters.DeepClone();
            var overlayOnly=ActionableEntityDescriptor.ProjectImageVisibility(raster,id=>id!=7);
            var overlays=ImageComposition.Read(overlayOnly.Parameters,overlayOnly.blob_ids,overlayOnly.resource_blob_ids);
            Need(overlays.Rasters.Length==0&&overlays.Overlays.Length==1&&overlays.Overlays[0].EntityIndex==8,"hiding base raster also hides overlay or retains pixels");
            var rasterOnly=ActionableEntityDescriptor.ProjectImageVisibility(raster,id=>id!=8);
            var pixels=ImageComposition.Read(rasterOnly.Parameters,rasterOnly.blob_ids,rasterOnly.resource_blob_ids);
            Need(pixels.Rasters.Length==1&&pixels.Overlays.Length==0,"hiding overlay also hides base raster or retains overlay geometry");
            Need(JToken.DeepEquals(original,raster.Parameters),"visibility projection modified original source metadata");
        }
        static void VerifyRecycledWindowAdmission(RerunTheme theme)
        {
            var root=new GameObject("Window-page identity admission");
            try{
                var browser=root.AddComponent<ReplayWorkspacePanels>();browser.enabled=false;browser.Initialize(theme);
                var views=new JArray(Enumerable.Range(0,8).Select(id=>new JObject{["view_id"]=id,["class"]="Spatial3D",["name"]="View "+id}));
                var layout=new JObject{["source"]="recording",["root_container"]=99,["views"]=views,["containers"]=new JArray(new JObject{["container_id"]=99,["kind"]="Horizontal",["children"]=new JArray(new JObject{["view_id"]=0,["share"]=1})})};
                browser.Apply(layout,new JObject{["store_id"]="window-page-admission"},new[]{new SceneEntity{entity_idx=7,view_id=0,kind="points"}});
                var fill=browser.Chrome.GetComponentsInChildren<RoundedPanelGraphic>().First(graphic=>graphic.name=="View tab");
                ButtonActivationGuard.Bind(fill);var guard=fill.GetComponent<ButtonActivationGuard>();EditModeLifecycle.Invoke(guard,"OnEnable");
                var ready=typeof(ButtonActivationGuard).GetMethod("Ready",BindingFlags.Instance|BindingFlags.NonPublic)!;
                bool At(double now){Canvas.ForceUpdateCanvases();return (bool)ready.Invoke(guard,new object[]{now})!;}
                Need(!At(100)&&At(100.5),"window control initial admission failed");
                browser.SetViewPage(4);
                Need(browser.ViewPageOffset==4&&!At(101)&&!At(101.499)&&At(101.5),"recycled window identity reused previous button admission");
                browser.SetViewPage(0);Need(!At(102)&&At(102.5),"returning window page did not restart admission");
                var catalogue=new JObject{["store_id"]="window-page-admission",["entities"]=new JArray(new JObject{["entity_idx"]=7,["path"]="/recorded"})};
                browser.Apply(layout,catalogue,new[]{new SceneEntity{entity_idx=7,view_id=0,kind="points"}});
                var row=browser.Chrome.GetComponentsInChildren<RoundedPanelGraphic>().First(graphic=>graphic.name=="Source row");
                ButtonActivationGuard.Bind(row);var rowGuard=row.GetComponent<ButtonActivationGuard>();EditModeLifecycle.Invoke(rowGuard,"OnEnable");
                bool RowAt(double now){Canvas.ForceUpdateCanvases();return (bool)ready.Invoke(rowGuard,new object[]{now})!;}
                Need(!RowAt(103)&&RowAt(103.5),"entity row initial admission failed");
                browser.Apply(layout,catalogue,Array.Empty<SceneEntity>());Need(!row.gameObject.activeSelf&&!RowAt(104)&&!RowAt(104.5),"row without a visibility control remained visible or admitted");
                browser.Apply(layout,catalogue,new[]{new SceneEntity{entity_idx=7,view_id=0,kind="points"}});Need(!RowAt(105)&&RowAt(105.5),"newly actionable row bypassed visibility admission");
            }finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        public static void Run()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
            string output=Environment.GetEnvironmentVariable("RERUN_XR_UI_USABILITY_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new InvalidOperationException("External builds required"),"standalone/ui-usability-v1");
            Directory.CreateDirectory(output);
            using var isolated=UnityWorkspacePreferences.OverrideForVerification(new WorkspacePreferences(new MemoryStore()));
            var theme=ScriptableObject.CreateInstance<RerunTheme>();
            var root=new GameObject("UI usability verification workspace");
            var cameraObject=new GameObject("UI usability verification camera");
            var timelineObject=new GameObject("UI usability verification timeline",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            var tensorObject=new GameObject("UI usability verification tensor",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            try
            {
                VerifyActionableSources();VerifyRecycledWindowAdmission(theme);
                var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;cameraObject.tag="MainCamera";cameraObject.transform.position=new Vector3(0,1.65f,0);
                var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.theme=theme;motion.SetReducedMotion(true);motion.requested=motion.ContentReady=true;motion.Place(new Vector3(0,1.2f,1),0);
                var presenter=root.AddComponent<WorkspacePresenter>();presenter.enabled=false;presenter.theme=theme;presenter.motion=motion;presenter.view=camera;
                typeof(WorkspacePresenter).GetProperty("Ready")!.GetSetMethod(true)!.Invoke(presenter,new object[]{true});
                var timeline=timelineObject.AddComponent<TimelinePanel>();timeline.enabled=false;timeline.Initialize(presenter,timelineObject.GetComponent<CanvasGroup>());
                int controls=CheckLayout("timeline",TimelinePanel.PanelRect,TimelinePanel.ControlBounds.Select(pair=>pair.Value));
                foreach(var removed in new[]{TimelinePanel.Control.FitActivity,TimelinePanel.Control.FullRange,TimelinePanel.Control.Views})Need(!TimelinePanel.ControlBounds.Any(pair=>pair.Key==removed),"removed timeline action remains in input bounds");
                var hit=typeof(TimelinePanel).GetMethod("Hit",BindingFlags.Instance|BindingFlags.NonPublic)!;
                foreach(var pair in TimelinePanel.ControlBounds)
                {
                    if(pair.Key==TimelinePanel.Control.Follow)continue; // No negotiated live source in this fixture.
                    if(pair.Key==TimelinePanel.Control.SubjectPin){
                        // This geometry fixture has no source-bound recording or subject anchor.
                        // Actual eligible draw/hit/admission is covered by RecordedPinControlsVerification.
                        Need(!presenter.SubjectPinControlAvailable&&!timeline.SubjectPinButtonVisible,"source-less fixture exposed Follow Object");
                        Need((TimelinePanel.Control)hit.Invoke(timeline,new object[]{pair.Value.center})! == TimelinePanel.Control.None,"unavailable Follow Object retained an input target");
                        continue;
                    }
                    Need((TimelinePanel.Control)hit.Invoke(timeline,new object[]{pair.Value.center})! == pair.Key,"timeline draw/hit disagreement: "+pair.Key);
                }
                Need(!TimelinePanel.StatusRect.Overlaps(TimelinePanel.RailRect)&&!TimelinePanel.TimeRect.Overlaps(TimelinePanel.RailRect),"timeline status or clock obscures scrubbing");
                controls+=CheckLayout("table",TablePanelRenderer.PanelRect,new[]{TablePanelRenderer.TimelineInputRect,TablePanelRenderer.StartInputRect,TablePanelRenderer.EndInputRect,TablePanelRenderer.RangeButtonRect}.Concat(Enumerable.Range(0,7).Select(TablePanelRenderer.FooterButtonRect)));
                controls+=CheckLayout("plot",SeriesPanelRenderer.PanelRect,SeriesPanelRenderer.ControlBounds);
                controls+=CheckLayout("text",RecordedTextPanelRenderer.PanelRect,new[]{RecordedTextPanelRenderer.SearchRect}.Concat(Enumerable.Range(0,4).Select(RecordedTextPanelRenderer.FooterButtonRect)));
                controls+=CheckLayout("graph",GraphPanelRenderer.PanelRect,Enumerable.Range(0,3).Select(GraphPanelRenderer.ToolbarRect));
                controls+=CheckLayout("geo",GeoMapPanelRenderer.PanelRect,Enumerable.Range(0,3).Select(GeoMapPanelRenderer.ToolbarRect));
                controls+=CheckLayout("audio",AudioPanelRenderer.PanelRect,Enumerable.Range(0,6).Select(AudioPanelRenderer.ToolbarRect));
                controls+=CheckLayout("linked playback",PlaybackLinkPanel.PanelRect,PlaybackLinkPanel.ControlBounds);
                controls+=CheckLayout("teleoperation",TeleopPad.PanelRect,TeleopPad.ControlBounds);
                controls+=CheckLayout("selection",SelectionPanelRenderer.PanelRect,SelectionPanelRenderer.ControlBounds);
                controls+=CheckLayout("categorical",CategoricalPanelRenderer.PanelRect,Enumerable.Range(0,7).Select(CategoricalPanelRenderer.ToolbarRect));
                var font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");Need(font!=null,"packaged TMP font unavailable");
                var tensor=tensorObject.AddComponent<TensorPanelRenderer>();tensor.enabled=false;tensor.Initialize(theme,font!,null!);
                controls+=CheckLayout("tensor",TensorPanelRenderer.PanelRect,tensor.ControlBounds.Concat(Enumerable.Range(0,4).Select(TensorPanelRenderer.SliderTrackRect)));

                var browser=root.AddComponent<ReplayWorkspacePanels>();browser.enabled=false;browser.Initialize(theme);browser.SetAnchor(motion.transform);
                var catalogue=new JObject{["store_id"]="ui-usability",["entities"]=new JArray(Enumerable.Range(1,20).Select(i=>new JObject{["entity_idx"]=i,["path"]="/world/"+i.ToString("D2"),["source"]="source"}))};
                var blueprint=JObject.Parse("{\"source\":\"recording\",\"root_container\":99,\"views\":[{\"view_id\":0,\"class\":\"Spatial3D\",\"name\":\"Scene\"},{\"view_id\":1,\"class\":\"EntityTree\",\"name\":\"Entities\"}],\"containers\":[{\"container_id\":99,\"kind\":\"Horizontal\",\"children\":[{\"view_id\":0,\"share\":9},{\"view_id\":1,\"share\":1}]}]}");
                browser.Apply(blueprint,catalogue,Enumerable.Range(1,20).Select(i=>new SceneEntity{entity_idx=(uint)i,view_id=0,kind="points"}));
                var update=typeof(ReplayWorkspacePanels).GetMethod("LateUpdate",BindingFlags.Instance|BindingFlags.NonPublic)!;update.Invoke(browser,null);
                var panel=browser.Chrome.transform;var driver=panel.GetComponent<MotionSystem>();driver.enabled=false;driver.SetReducedMotion(true);
                for(int i=1;i<=80;i++)driver.EvaluateAt(i*.05);update.Invoke(browser,null);
                Need(browser.BrowserVisible,"entity browser is hidden");
                Need(driver.targetPosition.x<motion.transform.position.x-.5f,"recorded right-side tree was not moved to left presentation default");
                // Preserve the previous 0.72 m minimum after the requested 10%
                // physical-size reduction; the authored narrow slot still cannot
                // squeeze the independent 800-unit entity browser.
                float browserWorldWidth=ReplayWorkspacePanels.BrowserSize.x*driver.targetScale;
                Need(panel.GetComponent<RectTransform>().sizeDelta==ReplayWorkspacePanels.BrowserSize&&browserWorldWidth>=.72f*.9f,"entity browser fell below the reduced readable width: "+browserWorldWidth);
                controls+=CheckLayout("browser controls",ReplayWorkspacePanels.BrowserRect,browser.BrowserControlBounds);
                Need(!panel.GetComponent<PanelWindowController>().CanClose,"browser close action must be disabled");int defaultRows=browser.RowCapacity;Need(defaultRows>=8&&browser.RecycledRowCount<=32,"default entity list wastes its available vertical space");
                foreach(var dimensions in new[]{new Vector2(800,800),new Vector2(800,1040),new Vector2(1000,1440),new Vector2(1600,2400)}){browser.ResizeBrowser(dimensions);var hiddenPage=panel.Find("Previous entity page").GetComponent<RectTransform>();Need(!hiddenPage.gameObject.activeSelf&&!browser.BrowserControlBounds.Contains(new Rect(hiddenPage.anchoredPosition-hiddenPage.sizeDelta/2,hiddenPage.sizeDelta)),"hidden pagination remains an interactive layout target");controls+=CheckLayout("resized browser",RerunPanelChrome.Bounds(dimensions),browser.BrowserControlBounds);Need(browser.VisibleRowCount==Math.Min(browser.RowCapacity,20)&&browser.RecycledRowCount<=32,"row pool does not fill available height within its bound");}
                Need(browser.RowCapacity>defaultRows,"taller browser did not admit additional source rows");browser.ResizeBrowser(ReplayWorkspacePanels.BrowserSize);
                for(int row=0;row<5;row++)Need(browser.SourceVisibilityRect(row).width>=60&&browser.SourceVisibilityRect(row).height>=60,"entity visibility target is undersized");
                Need(browser.SourceRowRect(browser.RowCapacity-1).yMin> -browser.ContentSize.y/2+84,"entity rows overlap reserved paging footer");
                Need(panel.Find("Next entity page").gameObject.activeSelf,"bottom page-down control missing");
                var completeCatalog=new JObject{["store_id"]="complete-browser",["entities"]=new JArray(Enumerable.Range(1,55).Select(i=>new JObject{["entity_idx"]=i,["path"]="/world/"+i.ToString("D2")}))};
                browser.Apply(blueprint,completeCatalog,new[]{new SceneEntity{entity_idx=1,view_id=0,kind="points"}});
                Need(browser.CatalogEntryCount==1&&browser.VisibleRowCount==1&&browser.CanToggleSource(1)&&!browser.CanToggleSource(2),"entity browser must omit rows without visibility controls");
                Need(browser.VisibleSourceIds.SequenceEqual(new uint[]{1})&&!panel.Find("Next entity page").gameObject.activeSelf,"inactive rows counted toward paging");
                var actionableIds=Enumerable.Range(1,55).Where(i=>i%2==1).Select(i=>(uint)i).ToArray();
                var actionableRows=actionableIds.Select(id=>new SceneEntity{entity_idx=id,view_id=0,kind="points"}).ToArray();
                browser.Apply(blueprint,completeCatalog,actionableRows);
                var visited=new System.Collections.Generic.HashSet<uint>();int attempts=0;
                do {foreach(var id in browser.VisibleSourceIds){Need(browser.CanToggleSource(id),"non-toggle row rendered");visited.Add(id);}if(browser.FirstVisibleEntry+browser.RowCapacity>=browser.CatalogEntryCount)break;browser.ScrollSources(browser.RowCapacity);Need(++attempts<55,"catalogue paging did not advance");}while(true);
                Need(visited.SetEquals(actionableIds)&&browser.CatalogEntryCount==actionableIds.Length&&!panel.Find("Next entity page").gameObject.activeSelf&&panel.Find("Previous entity page").gameObject.activeSelf,"paging does not reflect actionable entries only");
                uint topId=browser.VisibleSourceIds[0];browser.Apply(blueprint,completeCatalog,actionableRows);
                Need(browser.VisibleSourceIds[0]==topId,"unchanged actionables moved the current page");
                browser.Apply(blueprint,completeCatalog,Array.Empty<SceneEntity>());
                Need(browser.CatalogEntryCount==0&&browser.VisibleRowCount==0&&browser.VisibleSourceIds.Length==0&&browser.FirstVisibleEntry==0&&!browser.CanToggleSource(1),"missing actionables did not clear entity browser");
                Need(!panel.Find("Previous entity page").gameObject.activeSelf&&!panel.Find("Next entity page").gameObject.activeSelf,"empty entity browser retained pagination");
                browser.Apply(blueprint,catalogue,Enumerable.Range(1,20).Select(i=>new SceneEntity{entity_idx=(uint)i,view_id=0,kind="points"}));
                var threeWindows=(JObject)blueprint.DeepClone();((JArray)threeWindows["views"]!).Add(new JObject{["view_id"]=2,["class"]="Spatial2D",["name"]="Camera"});((JArray)threeWindows["views"]!).Add(new JObject{["view_id"]=3,["class"]="TimeSeries",["name"]="Signals"});
                browser.Apply(threeWindows,catalogue,Enumerable.Range(1,20).Select(i=>new SceneEntity{entity_idx=(uint)i,view_id=0,kind="points"}));
                Need(browser.RowCapacity==8,"default 920-unit browser must fit eight rows with three window controls");
                browser.Apply(blueprint,catalogue,Enumerable.Range(1,20).Select(i=>new SceneEntity{entity_idx=(uint)i,view_id=0,kind="points"}));
                var actionables=ActionableEntityDescriptor.Build(new[]{new SceneEntity{entity_idx=999,view_id=3,kind="graph",Parameters=JObject.Parse("{\"graph\":{\"nodes\":[{\"entity_idx\":1},{\"entity_idx\":2}]}}")},new SceneEntity{entity_idx=3,kind="transform"}},catalogue);
                Need(actionables.Length==2&&actionables.All(item=>item.Chart)&&!actionables.Any(item=>item.Key.EntityIndex==999),"grouped contributors or nonvisual entity filtering failed");
                Need(ActionableEntityDescriptor.FriendlyName("/world/prior_map")=="Prior map","canonical source path leaked into fallback display name");
                Need(!panel.GetComponentsInChildren<UnityEngine.UI.Image>(true).Any(image=>image.name.StartsWith("Rerun Entities icon")&&image.transform.parent.name=="Full-height title"),"panel title glyph remains visible");
                foreach(float fraction in new[]{.08f,.5f,.92f}){
                    var row=browser.SourceRowRect(0);bool before=browser.SourceVisible(1);Click(browser,panel,new Rect(row.x+row.width*fraction-1,row.center.y-1,2,2));
                    Need(browser.SourceVisible(1)!=before&&!browser.SelectedEntity.HasValue,"full-width row failed to toggle visibility without selecting a source");
                }
                if(!browser.SourceVisible(1))browser.SetSourceVisible(1,true);
                var rowBounds=browser.SourceRowRect(0);var pressPoint=panel.TransformPoint(rowBounds.center);var pressRay=new Ray(pressPoint-panel.forward*.2f,panel.forward);
                browser.Pointer(pressRay,false,false);browser.Pointer(pressRay,true,true);var movedRay=new Ray(pressRay.origin+panel.up*(68*panel.lossyScale.y),panel.forward);browser.Pointer(movedRay,false,true);browser.Pointer(movedRay,false,false);
                Need(browser.SourceVisible(1),"row drag also toggled visibility");
                browser.ScrollSources(-browser.RowCapacity); // Restore the first-page baseline after the deliberate one-row scroll.
                PresentationKey? cameraSelection=null;browser.CameraAvailable=key=>key.EntityIndex==1;browser.CameraRequested+=key=>cameraSelection=key;browser.SetSelected(new PresentationKey(0,1));Click(browser,panel,(Rect)typeof(ReplayWorkspacePanels).GetProperty("CurrentCamera",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(browser)!);Need(cameraSelection?.EntityIndex==1,"selected-entity camera action did not invoke the original source");
                uint secondPageFirst=(uint)browser.RowCapacity+1;Click(browser,panel,(Rect)typeof(ReplayWorkspacePanels).GetProperty("CurrentNextPage",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(browser)!);Click(browser,panel,browser.SourceVisibilityRect(0));
                Need(browser.SourceVisible(1)&&!browser.SourceVisible(secondPageFirst),"paging did not keep eye controls bound to their displayed source");
                var scrollPoint=panel.TransformPoint(browser.SourceRowRect(0).center);Need(browser.ScrollAt(new Ray(scrollPoint-panel.forward*.2f,panel.forward),-browser.RowCapacity),"visible entity list did not accept scroll paging");
                var imageWindowObject=new GameObject("Visibility linked source",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));imageWindowObject.transform.SetParent(root.transform,false);imageWindowObject.AddComponent<RerunPanelChrome>().Initialize(theme,PanelIcon.Image,"Spatial scene",new Vector2(720,540));PanelMotion.SetViewPersistenceKey(imageWindowObject.transform,0,"image");PanelMotion.Apply(imageWindowObject.transform,motion,Vector3.zero,Quaternion.identity,.001f,true);var linkedWindow=imageWindowObject.GetComponent<PanelWindowController>();
                linkedWindow.Close();Need(!browser.VisibleViews.Contains(0u),"closing an actual window did not update the browser's visible views");Click(browser,panel,browser.WindowControlRect(0));Need(!linkedWindow.Closed&&browser.VisibleViews.Contains(0u),"browser window button did not reopen the actual window");linkedWindow.ToggleMinimized();Click(browser,panel,browser.WindowControlRect(0));Need(!linkedWindow.Minimized&&browser.VisibleViews.Contains(0u),"browser window button failed to restore the minimized window");
                panel.GetComponent<PanelWindowController>().Close();Need(!panel.GetComponent<PanelWindowController>().Closed,"Recorded Entities can still be closed");

                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,nonoverlapping_large_controls=controls,timeline_draw_hit_agreement=true,entity_default_left=true,entity_readable_size_overrides_narrow_recorded_slot=true,entity_browser_world_width=browserWorldWidth,entity_eye_targets_toggle_original_source=true,entity_full_width_toggle_without_selection=true,entity_drag_preserves_visibility=true,entity_paging_preserves_source_binding=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_UI_USABILITY_PASS "+controls+" usable controls, timeline routing, original entity eye/focus/paging");
                UiSynchronousVerificationBatch.Exit(0);
            }
            catch(Exception error)
            {
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);UiSynchronousVerificationBatch.Exit(1);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tensorObject);UnityEngine.Object.DestroyImmediate(timelineObject);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);
            }
        }
    }
}
