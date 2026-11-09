#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Real recorded MRI and mask-derived surfaces through the production renderer. No anatomical QC claim.</summary>
    [InitializeOnLoad]
    public static class AssistantAnatomyVerification
    {
        const string Active="rerunxr.assistant.anatomy.active",Deadline="rerunxr.assistant.anatomy.deadline";
        static int stage,stable,gpuReads,affineChecks,rayChecks;static Task work;static JObject report;
        static readonly List<(string Ref,string View,Vector3[] Vertices,int[] Triangles,JObject Geometry)> surfaces=new List<(string,string,Vector3[],int[],JObject)>();
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"assistant-anatomy");
        static AssistantAnatomyVerification(){EditorApplication.update+=Update;}
        public static void Run()
        {
            stage=stable=gpuReads=affineChecks=rayChecks=0;work=null;report=null;surfaces.Clear();
            Directory.CreateDirectory(Output);Need(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RERUN_XR_ANATOMY_ROOT")),"RERUN_XR_ANATOMY_ROOT must identify actual prepared surface files");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(10).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Actual MRI anatomy: "+reason);}
        static bool Settled(WorkspacePresenter p)=>p.Ready&&!p.Loading&&p.motion.ContentReady&&p.Session?.IsLocal==true&&p.Session.PresentedRevision==p.Session.SceneRevision&&p.motion.Opacity>.99f&&p.OpeningComplete;
        static Matrix4x4 Matrix(JArray rows){Need(rows.Count==4,"affine rows");var m=new Matrix4x4();for(int r=0;r<4;r++)for(int c=0;c<4;c++)m[r,c]=(float)rows[r][c];return m;}
        static void VerifyOriginalGpu(WorkspacePresenter p)
        {
            var entity=p.Session.Scene.Representations.Single(e=>e.kind=="volume");var blob=entity.blob_ids.Single();var original=new VolumeTile(p.Session.Blobs.Get(blob));var resource=p.volumes.Residency.Get(blob);
            Need(resource!=null&&resource.Complete&&resource.Texture.IsCreated(),"original volume GPU resource missing");Need(resource.Texture.width==original.Width&&resource.Texture.height==original.Height&&resource.Texture.volumeDepth==original.Depth,"original MRI dimensions changed");
            foreach(var xyz in new[]{new[]{original.Width/2,original.Height/2,original.Depth/2},new[]{original.Width/3,original.Height/3,original.Depth/3},new[]{original.Width*2/3,original.Height*2/3,original.Depth*2/3}})
            {
                var read=AsyncGPUReadback.Request(resource.Texture,0,xyz[0],1,xyz[1],1,xyz[2],1);read.WaitForCompletion();Need(!read.hasError,"original MRI GPU readback failed");int index=(xyz[2]*original.Height+xyz[1])*original.Width+xyz[0];
                if(resource.Texture.graphicsFormat==GraphicsFormat.R16_SFloat)Need(read.GetData<ushort>()[0]==original.Bits(index),"original half bits changed");
                else Need(BitConverter.SingleToInt32Bits(read.GetData<float>()[0])==BitConverter.SingleToInt32Bits(VolumeTile.Half(original.Bits(index))),"GPU conversion changed MRI values");gpuReads++;
            }
        }
        static void Prepare(WorkspacePresenter p)
        {
            var volume=p.volumes.Visible.Single();var source=new VolumeTile(p.Session.Blobs.Get(volume.Entity.blob_ids.Single()));var volumeMatrix=VolumeRenderer.Matrix(volume.Parameters.world_from_volume);
            var manifest=JObject.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),"manifest.json")));
            var colors=new[]{new Color32(80,160,255,255),new Color32(255,173,75,255),new Color32(97,210,140,255)};
            foreach(int label in new[]{17,53,16})
            {
                var geometry=JObject.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_ANATOMY_ROOT"),label+".json")));
                Need((string)geometry["source_sha256"]==(string)manifest["source_sha256"]&&(string)geometry["replay_manifest_sha256"]==p.LocalPackageIdentity&&(string)geometry["store_id"]==(string)manifest["store_id"],"surface has another recording/package binding");
                Need((string)geometry["coordinate_space"]=="recording_root"&&(string)geometry["units"]=="mm"&&(string)geometry["review_status"]=="unreviewed_model_inference"&&(bool)geometry["approximate_display_geometry"],"missing inference provenance");
                Need((string)geometry["voxel_center_convention"]=="recorded_normalized_texture_centers","missing exact volume texture-center convention");
                var vertices=((JArray)geometry["vertices"]).Select(v=>new Vector3((float)v[0],(float)v[1],(float)v[2])).ToArray();var triangles=((JArray)geometry["triangles"]).SelectMany(t=>((JArray)t).Values<int>()).ToArray();var inverse=Matrix((JArray)geometry["render_voxel_affine"]).inverse;
                for(int i=0;i<vertices.Length;i+=Math.Max(1,vertices.Length/64))
                {
                    var voxel=inverse.MultiplyPoint3x4(vertices[i]);var uv=new Vector3((voxel.x+.5f)/source.Width,(voxel.y+.5f)/source.Height,(voxel.z+.5f)/source.Depth);
                    Need(uv.x>=0&&uv.x<=1&&uv.y>=0&&uv.y<=1&&uv.z>=0&&uv.z<=1,"region surface is outside original volume");
                    Need(Vector3.Distance(volumeMatrix.MultiplyPoint3x4(uv),vertices[i])<.003f,"surface and production volume texture affine disagree");affineChecks++;
                }
                string reference="inferred-mask:"+(string)geometry["mask_sha256"]+":"+label;
                Need(p.ShowAssistantRegion(reference,volume.Entity.entity_idx,vertices,triangles,colors[surfaces.Count],out var viewId,(surfaces.Count+1)+". "+(string)geometry["name"]),"production inferred-surface renderer refused actual MRI geometry");
                surfaces.Add((reference,viewId,vertices,triangles,geometry));
            }
        }
        static void VerifyPresented(WorkspacePresenter p)
        {
            var volume=p.volumes.Visible.Single();var matrix=p.points.SceneMatrixFor(volume.Entity.view_id);
            foreach(var surface in surfaces)
            {
                Need(p.AssistantRegionPresented(surface.View),"actual region frame/label not presented");Need(p.TryAssistantRegionBounds(surface.View,out var bounds),"actual region bounds missing");bounds.Expand(.0001f);
                foreach(var vertex in surface.Vertices)Need(bounds.Contains(matrix.MultiplyPoint3x4(vertex)),"surface renderer world bounds omit original geometry");
                bool hit=false;
                for(int i=0;i<Math.Min(90,surface.Triangles.Length);i+=3)
                {
                    var a=matrix.MultiplyPoint3x4(surface.Vertices[surface.Triangles[i]]);var b=matrix.MultiplyPoint3x4(surface.Vertices[surface.Triangles[i+1]]);var c=matrix.MultiplyPoint3x4(surface.Vertices[surface.Triangles[i+2]]);var normal=Vector3.Cross(b-a,c-a).normalized;if(normal.sqrMagnitude<.9f)continue;
                    var center=(a+b+c)/3;var ray=new Ray(center+normal*.05f,-normal);
                    if(p.AssistantRegionsAlongRay(ray).Contains(surface.Ref)){hit=true;rayChecks++;break;}
                }
                Need(hit,"actual source-aligned triangle cannot be resolved by gaze/pointing ray");
            }
            var labels=p.GetComponentsInChildren<AssistantRegionRenderer>().Select(region=>region.Annotation.LabelRect).ToArray();Need(labels.Length==3,"missing actual inferred-region caption bounds");var rectangles=new List<Rect>();
            foreach(var label in labels)
            {
                var corners=new Vector3[4];label.GetWorldCorners(corners);var projected=corners.Select(point=>p.view.WorldToViewportPoint(point)).ToArray();Need(projected.All(point=>point.z>0),"inferred-region caption is behind the camera");
                var rect=Rect.MinMaxRect(projected.Min(point=>point.x),projected.Min(point=>point.y),projected.Max(point=>point.x),projected.Max(point=>point.y));Need(rect.xMin>=0&&rect.xMax<=1&&rect.yMin>=0&&rect.yMax<=1,"inferred-region caption leaves the viewport");
                Need(rectangles.All(previous=>!previous.Overlaps(rect)),"actual region captions overlap");rectangles.Add(rect);
            }
        }
        static async Task VerifyClearLifecycle(WorkspacePresenter p)
        {
            // Use the actual production adapter with original, source-bound prepared masks; no model/network fixture.
            var bridge=p.AssistantAgent;bool wasEnabled=bridge.enabled;bridge.enabled=false;
            try
            {
                object Field(string name)=>typeof(AssistantAgentBridge).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(bridge);
                var coordinator=p.AssistantNarrator.Coordinator;var manifest=JObject.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),"manifest.json")));
                var facts=new AssistantRecordingFacts((string)manifest["store_id"],p.Session.ActiveTimeline.name,p.TimelinePresentedCursor??p.Session.Timeline.Current.t,(string)manifest["source_sha256"],p.LocalPackageIdentity);
                coordinator.OpenSource(coordinator.Stamp.SourceGeneration,facts);var memory=(AssistantMemory)Field("memory");memory.OpenRecording(facts);var artifacts=(AssistantArtifactRegistry)Field("artifacts");var adapter=(IAssistantPresentationActions)Field("presentation");
                var sources=(System.Collections.IDictionary)Field("sources");var sourceType=sources.GetType().GetGenericArguments()[1];var bound=Activator.CreateInstance(sourceType,true);var volume=p.volumes.Visible.Single();
                sourceType.GetField("Entity").SetValue(bound,volume.Entity.entity_idx);sourceType.GetField("Path").SetValue(bound,"/volume");sourceType.GetField("Label").SetValue(bound,"MRI volume");sources["verified-original-volume"]=bound;
                var tools=new AssistantToolCatalog();AssistantPresentationTools.Register(tools,adapter);var decorate=adapter.GetType().GetMethod("DecorateResult");tools.ResultDecorator=(context,name,args,result)=>(JToken)decorate.Invoke(adapter,new object[]{context,name,args,result});
                var binding=new JObject{["source_sha256"]=facts.SourceSha256,["replay_manifest_sha256"]=facts.PlaybackSha256,["store_id"]=facts.StoreId};
                var geometry=Directory.GetFiles(Environment.GetEnvironmentVariable("RERUN_XR_ANATOMY_ROOT"),"*.json").OrderBy(path=>path,StringComparer.Ordinal).Take(7).Select(path=>JObject.Parse(File.ReadAllText(path))).ToArray();Need(geometry.Length==7,"need seven real prepared masks to verify sequential exploration");
                var references=new List<string>();var names=new JArray();
                foreach(var mesh in geometry)
                {
                    string region="inferred-mask:"+(string)mesh["mask_sha256"]+":"+(string)mesh["label_value"];
                    var data=new JObject{["binding"]=binding.DeepClone(),["region_ref"]=region,["geometry"]=mesh};references.Add((string)artifacts.Capture("xr_region_geometry",data,facts)["artifact_ref"]);names.Add(new JObject{["ref"]=region,["label"]=mesh["name"]});
                }
                tools.Register("xr_anatomy_regions","Trusted prepared MRI region inventory",AssistantToolCatalog.ObjectSchema(),(_,_,_)=>Task.FromResult<JToken>(new JObject{["binding"]=binding.DeepClone(),["regions"]=names}));
                async Task<AssistantToolResult> Call(string tool,JObject arguments)
                {var result=await tools.ExecuteAsync(coordinator,coordinator.Stamp,tool,arguments,CancellationToken.None);Need(result.Succeeded&&(tool=="xr_anatomy_regions"||(bool?)result.Content["presented"]==true),tool+" failed: "+result.Content);return result;}
                await Call("xr_anatomy_regions",new JObject());
                Need(p.ShowAssistantDataPlot("Clear policy fixture","Fixture X","Fixture Y",new[]{Vector2.zero,Vector2.one},new[]{true,false},out var plotId),"plot retention fixture was not admitted");
                var initialClear=tools.ExecuteAsync(coordinator,coordinator.Stamp,"xr_clear_highlights",new JObject(),CancellationToken.None);Need(!initialClear.IsCompleted,"clear reused an earlier camera receipt");Need((bool?)(await initialClear).Content["presented"]==true,"initial clear failed");
                for(int i=0;i<6;i++)await Call("xr_highlight_region",new JObject{["ref"]=references[i]});
                Need(memory.ResolveCurrentGroup("blue")!=null,"presented six-region group has no current color aliases");
                var visibleRegionViews=((IDictionary<string,string>)adapter.GetType().GetField("regionViews",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(adapter)).Values.ToArray();Need(visibleRegionViews.Length==6,"adapter did not retain six acknowledged region views");bool held=p.motion.OpeningHeld;p.motion.OpeningHeld=true;
                try{AssistantRenderCapture.Pump(p);Need(!p.AssistantContentVisible&&visibleRegionViews.All(view=>!p.AssistantRegionPresented(view)),"hidden workspace left assistant region receipts visible");}
                finally{p.motion.OpeningHeld=held;}
                var resume=DateTime.UtcNow.AddSeconds(30);while(!visibleRegionViews.All(view=>p.AssistantRegionPresented(view))){Need(DateTime.UtcNow<resume,"existing region meshes did not resume after workspace reveal");await Task.Yield();}
                var capped=await tools.ExecuteAsync(coordinator,coordinator.Stamp,"xr_highlight_region",new JObject{["ref"]=references[6]},CancellationToken.None);Need(!capped.Succeeded&&(string)capped.Content["error"]=="unsupported","simultaneous six-region limit was not enforced");
                int history=((JArray)memory.ToJson()["groups"]).Count;var source=p.Session;long? cursor=p.TimelinePresentedCursor;
                Need(p.ShowAssistantHighlightGroup(new[]{volume.Entity.entity_idx},new[]{"Clear policy source fixture"},new[]{Color.blue},out var sourceMarks),"source-group clear fixture was not admitted");
                var fixturePoints=((JArray)geometry[0]["vertices"]).Take(2).Select(point=>new Vector3((float)point[0],(float)point[1],(float)point[2])).ToArray();
                Need(p.ShowAssistantWorldPath(fixturePoints,new[]{true,false},"Clear policy path fixture",out var pathMark),"trajectory-clear fixture was not admitted");
                await Call("xr_clear_highlights",new JObject());Need(memory.ResolveCurrentGroup("blue")==null&&((JArray)memory.ToJson()["groups"]).Count==history,"clear retained active aliases or erased history");
                Need(p.GetComponentsInChildren<AssistantRegionRenderer>().Length==0&&!p.AssistantHighlightGroupPresented(sourceMarks)&&!p.AssistantWorldPathPresented(pathMark)&&p.AssistantDataPlotPresented(plotId)&&ReferenceEquals(source,p.Session)&&cursor==p.TimelinePresentedCursor,"clear changed original recording/plot or left region/group/path marks visible");
                await Call("xr_highlight_region",new JObject{["ref"]=references[6]});Need(memory.ResolveCurrentGroup("blue")!=null,"seventh sequential region did not become the new first visible region");
                await Call("xr_clear_highlights",new JObject());await Call("xr_clear_highlights",new JObject());Need(p.AssistantDataPlotPresented(plotId),"repeated clear removed the retained plot");VerifyOriginalGpu(p);
                report["sequential_region_exploration_beyond_six"]=true;report["clear_current_aliases_retired_history_retained"]=true;report["clear_idempotent_and_original_plot_retained"]=true;report["workspace_hide_reveal_resumes_existing_regions"]=true;report["gpu_original_value_reads"]=gpuReads;
            }
            finally{bridge.enabled=wasEnabled;}
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(work!=null){if(stage==3)AssistantRenderCapture.Pump(p);if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation failed");
                if(stage==0){work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!Settled(p)||++stable<6)return;
                if(stage==1){p.GetComponent<TimelinePointerInput>().enabled=false;VerifyOriginalGpu(p);p.volumes.RenderPass();Go2ReplayVerification.Capture(p,Path.Combine(Output,"actual-mri-before-inferred-regions.png"));Prepare(p);stage=2;stable=0;return;}
                if(stage==2)
                {
                    AssistantRenderCapture.Pump(p);if(!surfaces.All(s=>p.AssistantRegionPresented(s.View)))return;VerifyPresented(p);VerifyOriginalGpu(p);int pixels=AssistantRenderCapture.IsolateRegions(p,Path.Combine(Output,"actual-inferred-region-meshes-isolated.png"));Need(pixels>100,"actual inferred region shader produced no visible surface pixels");AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-mri-inferred-hippocampi-brainstem.png"));AssistantRenderCapture.Capture(p,Path.Combine(Output,"actual-mri-inferred-regions-closeup.png"),true);
                    report=new JObject{["result"]="passed",["scope"]="actual recorded MRI + SynthSeg unreviewed approximate display surfaces; Unity software rendering",["package_identity"]=p.LocalPackageIdentity,["gpu_original_value_reads"]=gpuReads,["independent_volume_affine_checks"]=affineChecks,["actual_surface_ray_hits"]=rayChecks,["actual_label_bounds_nonoverlapping"]=true,["review_status"]="unreviewed_model_inference",["clinical_validation"]=false,["hardware_verified"]=false,["surfaces"]=new JArray(surfaces.Select(s=>new JObject{["ref"]=s.Ref,["name"]=s.Geometry["name"],["mask_sha256"]=s.Geometry["mask_sha256"],["model_sha256"]=s.Geometry["model_sha256"],["vertices"]=s.Vertices.Length,["triangles"]=s.Triangles.Length/3}))};
                    report["actual_surface_shader_pixels"]=pixels;stage=3;work=VerifyClearLifecycle(p);return;
                }
                if(stage==3){File.WriteAllText(Path.Combine(Output,"verification.json"),report.ToString());AssistantRenderCapture.Release();SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_ASSISTANT_ANATOMY_PASS "+Output);EditorApplication.Exit(0);}
            }
            catch(Exception error){Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),new JObject{["result"]="failed",["stage"]=stage,["error"]=error.ToString(),["hardware_verified"]=false}.ToString());SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
