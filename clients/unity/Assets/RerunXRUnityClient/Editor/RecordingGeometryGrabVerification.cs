#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Focused real-GPU acquisition proof; no selection/writeback and no disk/bounds proxy.</summary>
    [InitializeOnLoad] public static class RecordingGeometryGrabVerification
    {
        const string Active="rerunxr.geometry.grab.active";
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        static EditorApplication.CallbackFunction tick;
        static RecordingGeometryGrabVerification(){EditorApplication.update+=Begin;}
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Recording geometry grab: "+reason);}
        static void Set(object target,string field,object value)=>target.GetType().GetField(field,Private).SetValue(target,value);
        public static void Run(){UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);SessionState.SetBool(Active,true);EditorApplication.isPlaying=true;}
        static void Begin(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;SessionState.SetBool(Active,false);try{Start();}catch(Exception error){Debug.LogException(error);var output=Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT")??Environment.GetEnvironmentVariable("RERUN_XR_UI_AUDIT_OUTPUT");if(!string.IsNullOrEmpty(output)){Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"recording-geometry-grab.json"),new JObject{["result"]="failed",["stage"]="setup",["actual_geometry_executed"]=false,["error"]=error.ToString()}.ToString());}EditorApplication.Exit(1);}}
        static byte[] Frame()
        {
            using var bytes=new MemoryStream();using var w=new BinaryWriter(bytes);
            using var body=new MemoryStream();using(var b=new BinaryWriter(body,System.Text.Encoding.UTF8,true)){
                foreach(var f in new[]{0f,0f,2f,0f,0f,2f,0f,0f,0f})b.Write(f);b.Write(1u);b.Write(1u);b.Write(.08f);
                foreach(ushort q in new ushort[]{0,0,0,0})b.Write(q);b.Write(0xffffffffu);
            }
            w.Write(System.Text.Encoding.ASCII.GetBytes("PNTS"));w.Write((ushort)1);w.Write((ushort)0);w.Write(701ul);w.Write(9u);w.Write((int)body.Length);w.Write(body.ToArray());return bytes.ToArray();
        }
        static void Start()
        {
            var root=new GameObject("Actual recording geometry grab fixture");root.SetActive(false);
            var cameraNode=new GameObject("Geometry grab camera");var camera=cameraNode.AddComponent<Camera>();camera.enabled=false;camera.aspect=1;camera.farClipPlane=20;
            var target=RenderTexture.GetTemporary(128,128,24);camera.targetTexture=target;
            var theme=ScriptableObject.CreateInstance<RerunTheme>();var motion=root.AddComponent<MotionSystem>();motion.theme=theme;motion.requested=true;motion.reducedMotion=true;
            double now=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)motion.EvaluateAt(now+i*.1);
            // Intentionally transformed source: frame is not camera space or the disk plane.
            motion.transform.SetPositionAndRotation(new Vector3(.05f,.35f,0),Quaternion.Euler(0,15,0));motion.transform.localScale=new Vector3(1.2f,.8f,1.5f);
            var point=root.AddComponent<PointRenderer>();point.motion=motion;point.view=camera;
            var residency=new GpuResidency(GpuResidency.SlotBytes);typeof(PointRenderer).GetProperty("Residency").SetValue(point,residency);typeof(PointRenderer).GetProperty("PoseResources").SetValue(point,new InstancePoseResources());
            var args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,1,16);args.SetData(new[]{18u,1u,0u,0u});Set(point,"args",args);
            var cache=new BlobCache(4096);cache.Add(701,Frame());while(!point.Apply(new[]{701ul},cache,65536)){}
            var entity=new SceneEntity{entity_idx=9,view_id=0,kind="points",blob_ids=new[]{701ul},resource_blob_ids=Array.Empty<ulong>(),SelectionTime=123,Parameters=new JObject()};point.SetScene(new[]{entity});while(!point.Apply(new[]{701ul},cache,65536)){}
            var groups=(IEnumerable)typeof(PointRenderer).GetMethod("CurrentGroups",Private).Invoke(point,null);var draws=(IList)typeof(PointRenderer).GetField("draws",Private).GetValue(point);foreach(var group in groups){Set(group,"TileCount",1);Set(group,"DrawBase",0);draws.Add(group);}
            var pass=root.AddComponent<PickPass>();pass.shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/Pick.compute");pass.points=point;pass.Initialize();
            // Collider-only startup artwork is closer than data, but is not a recorded draw.
            var decoy=GameObject.CreatePrimitive(PrimitiveType.Sphere);decoy.name="Startup artwork must never become a content pivot";decoy.transform.position=new Vector3(0,.15f,.8f);
            var p=root.AddComponent<WorkspacePresenter>();p.enabled=false;p.theme=theme;p.motion=motion;p.points=point;p.picking=pass;
            var resolver=RecordingGeometryGrabResolver.Ensure(p);resolver.enabled=false;
            var center=motion.transform.TransformPoint(new Vector3(0,0,2));var ray=new Ray(camera.transform.position,(center-camera.transform.position).normalized);
            int selections=0,misses=0,failures=0,callbacks=0;RecordingGeometryGrabHit hit=null;
            pass.Completed+=_=>selections++;pass.Missed+=_=>misses++;pass.Failed+=_=>failures++;
            var deadline=EditorApplication.timeSinceStartup+20;int stage=0,resolverCallbacks=0;bool held=true,missDone=false;GameObject frontUi=null;WorkspaceManipulator manipulator=null;Vector3 material=default,anchor=default;Matrix4x4 admissionFrame=default;JObject speedProbe=null;
            Action cleanup=()=>{EditorApplication.update-=tick;tick=null;pass.Dispose();AsyncGPUReadback.WaitAllRequests();residency.Dispose();typeof(PointRenderer).GetProperty("Residency").SetValue(point,null);point.PoseResources.Dispose();typeof(PointRenderer).GetProperty("PoseResources").SetValue(point,null);args.Dispose();Set(point,"args",null);if(frontUi!=null)UnityEngine.Object.DestroyImmediate(frontUi);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(decoy);camera.targetTexture=null;RenderTexture.ReleaseTemporary(target);UnityEngine.Object.DestroyImmediate(cameraNode);UnityEngine.Object.DestroyImmediate(theme);};
            Action<bool,string> finish=(passed,error)=>{var output=Environment.GetEnvironmentVariable("RERUN_XR_WINDOW_OUTPUT")??Environment.GetEnvironmentVariable("RERUN_XR_UI_AUDIT_OUTPUT");if(!string.IsNullOrEmpty(output)){Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"recording-geometry-grab.json"),new JObject{["result"]=passed?"passed":"failed",["error"]=error,["actual_gpu_source_hit"]=passed,["transformed_elevated_material_point"]=passed,["selection_events"]=selections,["cancel_queued_and_inflight"]=passed,["source_callback_fence"]=passed,["production_resolver_release_and_source_invalidation"]=passed,["actual_ui_front_precedence"]=passed,["production_eye_and_laser_admission"]=passed,["elevated_material_pivot_drag_and_scale"]=passed,["bounded_extreme_laser_input"]=passed,["secondary_join_preserves_laser_lifetime_cap"]=passed,["desktop_captured_depth_drag"]=passed,["pending_scroll_no_mutation"]=passed,["ray_specific_definitive_miss_fence"]=passed,["far_controller_geometry_and_laser_lifetime_cap"]=passed,["speed_probe"]=speedProbe,["hardware_verified"]=false}.ToString());}cleanup();EditorApplication.Exit(passed?0:1);};
            pass.RequestGeometryCapture(0,"/",Matrix4x4.identity,ray,123,()=>held,value=>{callbacks++;hit=value;},37);
            tick=()=>{try{
                Need(EditorApplication.timeSinceStartup<deadline,"GPU acquisition timed out");pass.RenderPreparedView(0,camera);
                if(stage==0&&callbacks==1&&!pass.Busy){
                    Need(hit!=null&&hit.Key.EntityIndex==9&&hit.BlobId==701&&hit.SampleTime==123,"actual visible source identity lost");
                    Need(hit.WorldPoint.y>.2f,"hit used horizontal disk or startup artwork");Need(Vector3.Distance(hit.ContentLocalToWorld.MultiplyPoint3x4(hit.ContentLocalPoint),hit.WorldPoint)<.00001f,"world/material point frame mismatch");
                    Need(Vector3.Distance(ray.GetPoint(hit.RayDistance),hit.WorldPoint)<.0001f,"hit distance does not identify rendered geometry");
                    motion.transform.position+=new Vector3(.001f,0,0);
                    var rebased=(RecordingGeometryGrabHit)typeof(RecordingGeometryGrabResolver).GetMethod("Rebase",Private).Invoke(resolver,new object[]{hit});
                    Need(rebased!=null&&Vector3.Distance(rebased.WorldPoint,motion.transform.TransformPoint(hit.ContentLocalPoint))<.00001f,"small mid-settle pose change lost captured material point");
                    motion.transform.position+=Vector3.right;
                    Need(typeof(RecordingGeometryGrabResolver).GetMethod("Rebase",Private).Invoke(resolver,new object[]{hit})==null,"far changed intent admitted a late jump");motion.transform.position-=Vector3.right+new Vector3(.001f,0,0);
                    pass.RequestGeometryCapture(0,"/",Matrix4x4.identity,ray,123,()=>true,value=>{callbacks++;Need(value==null,"cancelled queued query hit");},37);pass.Cancel();Need(callbacks==2,"queued cancellation did not notify admission owner");stage=1;
                }else if(stage==1&&!pass.Busy){
                    pass.RequestGeometryCapture(0,"/",Matrix4x4.identity,ray,123,()=>true,value=>{callbacks++;Need(value==null,"cancelled inflight query hit");},37);pass.RenderPreparedView(0,camera);Need(pass.RetainedBlobIdsForEpoch(37).Contains(701ul),"geometry query missing epoch resource retention");pass.Cancel();Need(callbacks==3,"inflight cancellation did not notify admission owner");stage=2;
                }else if(stage==2&&!pass.Busy){
                    Need(!pass.RetainedBlobIds.Any(),"cancelled query released its owner before/without readback completion");held=true;
                    pass.RequestGeometryCapture(0,"/",Matrix4x4.identity,ray,123,()=>held,value=>{callbacks++;},37);pass.RenderPreparedView(0,camera);held=false;stage=3;
                }else if(stage==3&&!pass.Busy){
                    Need(callbacks==3,"release/source fence published a stale asynchronous hit");held=true;
                    pass.RequestGeometryCapture(0,"/",Matrix4x4.identity,ray,456,()=>held,value=>{callbacks++;hit=value;},37);stage=4;
                }else if(stage==4&&callbacks==4&&!pass.Busy){
                    Need(hit!=null&&hit.SampleTime==123,"advancing request cursor replaced captured source sample identity");
                    var session=new RerunXRSession();typeof(WorkspacePresenter).GetProperty("Session").SetValue(p,session);typeof(WorkspacePresenter).GetProperty("Ready").SetValue(p,true);typeof(SceneState).GetProperty("Representations").SetValue(session.Scene,new[]{entity});
                    held=true;Need(resolver.Request(ray,()=>held,value=>{resolverCallbacks++;Need(value==null,"released resolver returned hit");}),"resolver did not admit actual query");held=false;
                    typeof(RecordingGeometryGrabResolver).GetMethod("Update",Private).Invoke(resolver,null);Need(!resolver.Pending&&resolverCallbacks==1,"release-before-dispatch left pending admission");
                    held=true;Need(resolver.Request(ray,()=>held,value=>{resolverCallbacks++;Need(value==null,"source-replaced resolver returned hit");}),"fresh query failed after release");pass.RenderPreparedView(0,camera);
                    typeof(RerunXRSession).GetProperty("SourceGeneration").GetSetMethod(true).Invoke(session,new object[]{session.SourceGeneration+1});typeof(RecordingGeometryGrabResolver).GetMethod("Update",Private).Invoke(resolver,null);Need(!resolver.Pending&&resolverCallbacks==2,"source replacement left pending admission");stage=5;
                }else if(stage==5&&!pass.Busy){
                    held=true;Need(resolver.Request(ray,()=>held,value=>{resolverCallbacks++;hit=value;}),"fresh acquisition failed after draining stale readback");stage=6;
                }else if(stage==6&&resolverCallbacks==3&&!pass.Busy){
                    Need(hit!=null&&resolver.Current(hit),"actual production resolver did not return current material hit");Need(resolver.TryGetCurrentHit(ray,out var cached)&&cached!=null,"final rebase lost hover cache timestamp");
                    var input=root.AddComponent<TimelinePointerInput>();input.presenter=p;input.enabled=false;
                    frontUi=new GameObject("Actual UI occluder",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));frontUi.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var timeline=frontUi.AddComponent<TimelinePanel>();timeline.enabled=false;timeline.Initialize(p,frontUi.GetComponent<CanvasGroup>());
                    // Production chrome requires a bound workspace anchor and a fully revealed
                    // driver before its body accepts input. An unbound chrome is unavailable.
                    var uiDriver=frontUi.AddComponent<MotionSystem>();uiDriver.enabled=false;uiDriver.theme=theme;uiDriver.ConfigureChoreography(MotionRole.Timeline);uiDriver.SetReducedMotion(true);uiDriver.requested=true;uiDriver.SetFullPose(ray.GetPoint(.8f),Quaternion.LookRotation(ray.direction,Vector3.up),.000625f);
                    var uiAnchor=frontUi.AddComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetMethod("Configure",Private).Invoke(uiAnchor,new object[]{motion,uiDriver});
                    double uiNow=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)uiDriver.EvaluateAt(uiNow+i*.1);
                    frontUi.GetComponent<Canvas>().enabled=true;typeof(WorkspacePresenter).GetProperty("Timeline").SetValue(p,timeline);
                    Need(p.Ready&&uiDriver.Interactive&&timeline.Interactive,"actual UI fixture did not complete production workspace/reveal admission");
                    Need(input.NearestUiDistance(ray)<hit.RayDistance,"actual UI fixture did not occlude recording hit");Need(!resolver.Current(hit),"front application UI did not defeat recording acquisition");
                    typeof(WorkspacePresenter).GetProperty("Timeline").SetValue(p,null);UnityEngine.Object.DestroyImmediate(frontUi);frontUi=null;
                    var spatial=motion.EnsureSpatialPresentation();spatial.Initialize(new Vector3(0,.1f,0),15,3,new Vector3(0,-.35f,0),1);spatial.ApplyRequested(motion);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    ray=new Ray(camera.transform.position,(motion.transform.TransformPoint(new Vector3(0,0,2))-camera.transform.position).normalized);
                    manipulator=root.AddComponent<WorkspaceManipulator>();manipulator.enabled=false;manipulator.presenter=p;manipulator.motion=motion;manipulator.view=camera;typeof(WorkspacePresenter).GetProperty("Manipulator").SetValue(p,manipulator);
                    admissionFrame=motion.transform.localToWorldMatrix;Need(manipulator.BeginPointerWorkspaceGrab(ray,3,true,false),"laser entry point refused real geometry acquisition");Need(manipulator.PointerWorkspaceCaptured&&manipulator.PointerGeometryPending&&!motion.manipulating,"pending laser did not reserve input without moving content");
                    float pendingScale=spatial.ContentScale,pendingYaw=spatial.ContentYaw;var pendingOffset=spatial.ContentOffset;var pendingTarget=motion.targetPosition;float pendingTargetScale=motion.targetScale;
                    manipulator.ScalePointerWorkspace(.2f);
                    Need(spatial.ContentScale==pendingScale&&spatial.ContentYaw==pendingYaw&&spatial.ContentOffset==pendingOffset&&motion.targetPosition==pendingTarget&&motion.targetScale==pendingTargetScale&&!motion.manipulating,"scroll during pending geometry admission mutated content or motion");stage=7;
                }else if(stage==7&&manipulator.PointerWorkspaceCaptured&&!manipulator.PointerGeometryPending){
                    for(int i=0;i<16;i++)Need(Mathf.Abs(motion.transform.localToWorldMatrix[i]-admissionFrame[i])<.00001f,"first laser admission changed rendered content pose");
                    Need(manipulator.TryPointerLaserAnchor(ray,out anchor),"laser has no accepted actual geometry anchor");material=motion.transform.InverseTransformPoint(anchor);
                    manipulator.ScalePointerWorkspace(.2f);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),anchor)<.0001f,"laser scale moved actual elevated grabbed material point");
                    double injectedTime=Time.realtimeSinceStartupAsDouble-.02;
                    var previousAccepted=(Vector3)typeof(WorkspaceManipulator).GetField("pointerAcceptedAnchor",Private).GetValue(manipulator);
                    Set(manipulator,"pointerAnchorTime",injectedTime);
                    manipulator.UpdatePointerWorkspaceGrab(new Ray(ray.origin+new Vector3(1000,1000,1000),Vector3.forward));motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    double productionTime=(double)typeof(WorkspaceManipulator).GetField("pointerAnchorTime",Private).GetValue(manipulator);
                    double elapsed=Math.Max(0,Math.Min(.05,productionTime-injectedTime));float maximumTravel=.5f*(float)elapsed;
                    var acceptedPoint=(Vector3)typeof(WorkspaceManipulator).GetField("pointerAcceptedAnchor",Private).GetValue(manipulator);
                    bool shownAvailable=manipulator.TryPointerLaserAnchor(ray,out var bounded);
                    float acceptedTravel=Vector3.Distance(acceptedPoint,previousAccepted),shownTravel=Vector3.Distance(bounded,anchor),lifetimeTravel=Vector3.Distance(bounded,(Vector3)typeof(WorkspaceManipulator).GetField("pointerPoint",Private).GetValue(manipulator));
                    speedProbe=new JObject{["injected_time"]=injectedTime,["production_time"]=productionTime,["actual_dt_seconds"]=elapsed,["speed_limit_mps"]=.5,["maximum_travel_m"]=maximumTravel,["accepted_travel_m"]=acceptedTravel,["shown_travel_m"]=shownTravel,["lifetime_travel_m"]=lifetimeTravel,["shown_available"]=shownAvailable,["previous_point"]=previousAccepted.ToString("F7"),["accepted_point"]=acceptedPoint.ToString("F7"),["shown_point"]=bounded.ToString("F7")};
                    Need(shownAvailable&&acceptedTravel<=maximumTravel+.0001f&&shownTravel<=maximumTravel+.0001f&&lifetimeTravel<=.3001f,"extreme laser input escaped measured .5m/s or30cm bound: "+speedProbe.ToString(Newtonsoft.Json.Formatting.None));
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),bounded)<.0001f,"laser drag retargeted a different material point");
                    Need((bool)typeof(WorkspaceManipulator).GetMethod("CommitPointerHandJoin",Private).Invoke(manipulator,null),"actual laser ownership transfer refused second hand");
                    var lifetimeOrigin=(Vector3)typeof(WorkspaceManipulator).GetField("laserGestureOrigin",Private).GetValue(manipulator);Need(Vector3.Distance(lifetimeOrigin,anchor)<.00001f,"secondary join reset laser lifetime origin");
                    var left=new Vector3(-.1f,.5f,0);var right=new Vector3(.1f,.5f,0);Set(manipulator,"laserGestureTime",Time.realtimeSinceStartupAsDouble-.02);manipulator.ApplyTrackedHands(left,true,right,true);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    for(int i=0;i<65;i++){
                        Set(manipulator,"laserGestureTime",Time.realtimeSinceStartupAsDouble-.02);var huge=new Vector3(1000,200,300);manipulator.ApplyTrackedHands(left+huge,true,right+huge,true);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                        Need(manipulator.TryPointerLaserAnchor(ray,out var joined)&&Vector3.Distance(joined,lifetimeOrigin)<=.3001f,"secondary joining escaped original 30cm laser lifetime cap");
                        Need(Vector3.Distance(motion.transform.TransformPoint(material),joined)<.0002f,"second hand join changed acquired material point");
                    }
                    manipulator.Release();
                    ray=new Ray(camera.transform.position,(motion.transform.TransformPoint(new Vector3(0,0,2))-camera.transform.position).normalized);admissionFrame=motion.transform.localToWorldMatrix;
                    Need(manipulator.BeginPointerWorkspaceGrab(ray,3,false,true),"eye entry point refused real geometry acquisition");stage=8;
                }else if(stage==8&&manipulator.PointerWorkspaceCaptured&&!manipulator.PointerGeometryPending){
                    for(int i=0;i<16;i++)Need(Mathf.Abs(motion.transform.localToWorldMatrix[i]-admissionFrame[i])<.00001f,"first eye admission changed rendered content pose");
                    var spatial=motion.SpatialPresentation;Need(spatial.TryCurrentContentGrabPoint(out anchor),"eye capture has no actual geometry anchor");material=motion.transform.InverseTransformPoint(anchor);
                    var translation=new Vector3(.03f,.02f,.01f);manipulator.UpdatePointerWorkspaceGrab(new Ray(ray.origin+translation,ray.direction));motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),anchor+translation)<.0001f,"eye translation changed or flattened the actual 3D material pivot");manipulator.ScalePointerWorkspace(.15f);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),anchor+translation)<.0001f,"eye scaling moved the actual elevated grabbed material point");manipulator.EndPointerWorkspaceGrab();
                    ray=new Ray(camera.transform.position,(motion.transform.TransformPoint(new Vector3(0,0,2))-camera.transform.position).normalized);admissionFrame=motion.transform.localToWorldMatrix;
                    Need(manipulator.BeginPointerWorkspaceGrab(ray,4,false,false),"desktop entry point refused real geometry acquisition");stage=9;
                }else if(stage==9&&manipulator.PointerWorkspaceCaptured&&!manipulator.PointerGeometryPending){
                    for(int i=0;i<16;i++)Need(Mathf.Abs(motion.transform.localToWorldMatrix[i]-admissionFrame[i])<.00001f,"first desktop admission changed rendered content pose");
                    Need(motion.SpatialPresentation.TryCurrentContentGrabPoint(out anchor),"desktop capture has no actual geometry anchor");material=motion.transform.InverseTransformPoint(anchor);
                    float depth=Vector3.Dot(anchor-ray.origin,ray.direction);var turned=new Ray(ray.origin,Quaternion.Euler(0,3,0)*ray.direction);var expected=anchor+turned.GetPoint(depth)-ray.GetPoint(depth);
                    manipulator.UpdatePointerWorkspaceGrab(turned);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),expected)<.0001f,"desktop direction drag lost captured depth or inherited laser response");manipulator.ScalePointerWorkspace(.15f);motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                    Need(Vector3.Distance(motion.transform.TransformPoint(material),expected)<.0001f,"desktop scale moved actual geometry pivot");manipulator.EndPointerWorkspaceGrab();
                    ray=new Ray(camera.transform.position,(motion.transform.TransformPoint(new Vector3(0,0,2))-camera.transform.position).normalized);admissionFrame=motion.transform.localToWorldMatrix;
                    Need(manipulator.BeginPointerWorkspaceGrab(ray,1,true,false),"far controller entry point refused real geometry acquisition");stage=10;
                }else if(stage==10&&manipulator.PointerWorkspaceCaptured&&!manipulator.PointerGeometryPending){
                    for(int i=0;i<16;i++)Need(Mathf.Abs(motion.transform.localToWorldMatrix[i]-admissionFrame[i])<.00001f,"first controller admission changed rendered content pose");
                    Need(manipulator.TryPointerLaserAnchor(ray,out anchor),"far controller has no accepted actual geometry anchor");material=motion.transform.InverseTransformPoint(anchor);
                    for(int i=0;i<65;i++){
                        Set(manipulator,"pointerAnchorTime",Time.realtimeSinceStartupAsDouble-.02);manipulator.UpdatePointerWorkspaceGrab(new Ray(ray.origin+new Vector3(500,500,500),Vector3.forward));motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
                        Need(manipulator.TryPointerLaserAnchor(ray,out var controllerAnchor)&&Vector3.Distance(controllerAnchor,anchor)<=.3001f,"far controller escaped original 30cm laser lifetime cap");Need(Vector3.Distance(motion.transform.TransformPoint(material),controllerAnchor)<.0002f,"controller changed acquired material point");
                    }
                    manipulator.EndPointerWorkspaceGrab();ray=new Ray(camera.transform.position,Vector3.up);Need(resolver.Request(ray,()=>true,value=>{Need(value==null&&resolver.LastResultWasMiss,"valid empty ray was not a definitive geometry miss");missDone=true;}),"empty source ray query was not admitted");stage=11;
                }else if(stage==11&&missDone&&!pass.Busy){
                    Need(resolver.TryGetCurrentMiss(ray),"definitive miss was not bound to its source/ray");Need(!resolver.TryGetCurrentMiss(new Ray(ray.origin+Vector3.right*.01f,ray.direction)),"definitive miss leaked to a different ray");Set(p,"pickInputGeneration",(long)typeof(WorkspacePresenter).GetField("pickInputGeneration",Private).GetValue(p)+1);Need(!resolver.TryGetCurrentMiss(ray),"seek/input epoch did not invalidate cached definitive miss");
                    Need(selections==0&&misses==0&&failures==0,"geometry acquisition emitted selection/inspector events");Need(!pass.RetainedBlobIds.Any(),"completed query leaked resource loans");Debug.Log("RERUN_XR_RECORDING_GEOMETRY_GRAB_PASS actual GPU source hit, laser/eye/desktop entrypoints, material pivot, source/release fences, UI precedence and selection isolation");finish(true,"");
                }
            }catch(Exception error){Debug.LogException(error);finish(false,error.ToString());}};EditorApplication.update+=tick;
        }
    }
}
#endif
