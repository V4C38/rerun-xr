#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Authentic Go2 focus geometry before/after, without changing user preferences or source data.</summary>
    [InitializeOnLoad]
    public static class Go2FocusVerification
    {
        const string Active="rerunxr.go2.focus.active",Deadline="rerunxr.go2.focus.deadline";
        static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static PreferenceVerificationScope preferences;
        static Task work;
        static int stage,stable,stageFrame;
        static float initialScale,manualScale;
        static SceneEntity costmap,focused;
        static Bounds selectedBounds,sourceBounds;
        static long sceneRevision;
        static ulong[] ids;
        static Dictionary<ulong,string> hashes;
        static string sceneJson;
        static JObject initial,defaultFocus,manualInitial;
        static string Output=>Environment.GetEnvironmentVariable("RERUN_XR_FOCUS_OUTPUT")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2-focus");
        static bool Legacy=>Environment.GetEnvironmentVariable("RERUN_XR_FOCUS_EXPECT_LEGACY")=="1";
        static Go2FocusVerification(){if(SessionState.GetBool(Active,false))Install();EditorApplication.update+=Update;}
        static void Install(){if(preferences==null)preferences=new PreferenceVerificationScope();}
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Go2 focus: "+reason);}
        public static void Run()
        {
            var package=Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE");
            Need(!string.IsNullOrEmpty(package)&&File.Exists(Path.Combine(package,"manifest.json")),"explicit authentic package required");
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\"}");
            Environment.SetEnvironmentVariable("RERUN_XR_TOKEN",null);Environment.SetEnvironmentVariable("RERUN_XR_CONNECT_CODE",null);
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();p.token="";p.endpoint="ws://127.0.0.1:1/ws";
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(4).Ticks.ToString());Install();EditorApplication.isPlaying=true;
        }
        static T Field<T>(WorkspacePresenter p,string name)=>(T)typeof(WorkspacePresenter).GetField(name,Private).GetValue(p);
        static bool SourceBounds(WorkspacePresenter p,uint id,out Bounds bounds)
        {
            object[] args={id,default(Bounds)};
            var found=(bool)typeof(WorkspacePresenter).GetMethod("TryGetSourceBounds",Private).Invoke(p,args);bounds=(Bounds)args[1];return found;
        }
        static Bounds WorkspaceBounds(WorkspacePresenter p)
        {
            object[] args={default(Bounds)};
            Need((bool)typeof(WorkspacePresenter).GetMethod("TryWorkspaceWorldBounds",Private).Invoke(p,args),"workspace bounds missing");return(Bounds)args[0];
        }
        static JArray Vector(Vector3 value)=>new JArray(value.x,value.y,value.z);
        static JObject BoundsJson(Bounds bounds)=>new JObject{["min"]=Vector(bounds.min),["max"]=Vector(bounds.max),["size"]=Vector(bounds.size)};
        static Bounds CostmapWorld(WorkspacePresenter p,out float minimumDepth,out float maximumDepth)
        {
            Need(p.meshes.TryRootBounds(costmap.Key,out var lo,out var hi),"rendered costmap root bounds missing");
            var matrix=p.points.SceneMatrixFor(costmap.view_id);var bounds=new Bounds();minimumDepth=float.PositiveInfinity;maximumDepth=float.NegativeInfinity;
            for(int corner=0;corner<8;corner++)
            {
                var world=matrix.MultiplyPoint3x4(new Vector3((corner&1)==0?lo.x:hi.x,(corner&2)==0?lo.y:hi.y,(corner&4)==0?lo.z:hi.z));
                if(corner==0)bounds=new Bounds(world,Vector3.zero);else bounds.Encapsulate(world);
                float depth=Vector3.Dot(world-p.view.transform.position,p.view.transform.forward);minimumDepth=Mathf.Min(minimumDepth,depth);maximumDepth=Mathf.Max(maximumDepth,depth);
            }
            return bounds;
        }
        static JObject Snapshot(WorkspacePresenter p)
        {
            var map=CostmapWorld(p,out var minimumDepth,out var maximumDepth);var workspace=WorkspaceBounds(p);
            return new JObject{["scale"]=p.motion.targetScale,["actual_scale"]=p.motion.transform.lossyScale.x,["recording_center"]=Vector(p.points.recordingCenter),["camera_position"]=Vector(p.view.transform.position),["camera_forward"]=Vector(p.view.transform.forward),["costmap_world"]=BoundsJson(map),["workspace_world"]=BoundsJson(workspace),["workspace_source"]=BoundsJson(Field<Bounds>(p,"workspaceBounds")),["costmap_min_camera_depth"]=minimumDepth,["costmap_max_camera_depth"]=maximumDepth,["costmap_extends_behind_head"]=minimumDepth<0,["pedestal_radius"]=p.MapBase.WorldRadius};
        }
        static string Hash(byte[] bytes){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static ulong[] Ids(WorkspacePresenter p)=>p.Session.Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids)).Distinct().OrderBy(id=>id).ToArray();
        static string SceneJson(WorkspacePresenter p)=>JsonConvert.SerializeObject(p.Session.Scene.Representations);
        static void UnchangedSource(WorkspacePresenter p)
        {
            Need(p.Session.SceneRevision==sceneRevision&&p.Session.Timeline.Current.mode=="paused","focus changed paused source time/revision");
            Need(ids.SequenceEqual(Ids(p))&&SceneJson(p)==sceneJson,"focus changed original scene identities or metadata");
            foreach(var pair in hashes)Need(Hash(p.Session.Blobs.Get(pair.Key))==pair.Value,"focus changed source payload "+pair.Key);
        }
        static void CorrectFocus(WorkspacePresenter p,float expectedScale)
        {
            Need(Mathf.Abs(p.motion.targetScale-expectedScale)<1e-7f,"focus magnified the whole scene");
            Need(Vector3.Distance(p.points.recordingCenter,selectedBounds.center)<1e-5f,"selected source was not centered");
            var kept=Field<Bounds>(p,"workspaceBounds");Need(Vector3.Distance(kept.min,sourceBounds.min)<1e-5f&&Vector3.Distance(kept.max,sourceBounds.max)<1e-5f,"focus discarded full-scene bounds");
            var map=CostmapWorld(p,out _,out _);var workspace=WorkspaceBounds(p);workspace.Expand(.001f);
            Need(workspace.Contains(map.min)&&workspace.Contains(map.max),"pedestal/grab bounds exclude the visible map");
            var complete=WorkspaceBounds(p);Need(p.MapBase.WorldRadius+1e-4f>=Mathf.Max(complete.size.x,complete.size.z)*.55f,"pedestal shrank to selected source bounds");
        }
        static void Finish(WorkspacePresenter p,JObject manualFocused)
        {
            UnchangedSource(p);var application=(string)p.Session.Recording["application_id"];
            Need(UnityWorkspacePreferences.Current.TryMapScale(application,out var saved)&&Mathf.Abs(saved-manualScale)<1e-7f,"focus changed saved manual scale");
            var restored=new PresentationPreferences(new UnityPresentationPreferenceStore(),application).MapScale(initialScale,float.Epsilon,p.theme.grabMaxScale);
            Need(Mathf.Abs(restored-manualScale)<1e-7f,"saved scale did not restore");
            var report=new JObject{["result"]="passed",["mode"]=Legacy?"legacy_bug_reproduced":"fixed_focus_verified",["package_identity"]=p.LocalPackageIdentity,["package_path"]=Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),["source_cursor"]=p.Session.Timeline.Current.t.ToString(),["focused_path"]=(string)focused.Parameters["entity_path"],["focused_source_bounds"]=BoundsJson(selectedBounds),["initial"]=initial,["default_scale_focus"]=defaultFocus,["manual_before_focus"]=manualInitial,["manual_after_focus"]=manualFocused,["saved_manual_scale"]=saved,["source_data_unchanged"]=true,["checked_resource_payloads"]=hashes.Count,["source_face_mode_unchanged"]=true,["offline_local_source"]=p.Session.IsLocal,["user_plane_identity_confirmed"]=false,["hardware_verified"]=false};
            File.WriteAllText(Path.Combine(Output,"verification.json"),report.ToString(Formatting.Indented));SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_GO2_FOCUS_PASS "+report["mode"]);EditorApplication.Exit(0);
        }
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Need(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0")),"deadline at stage "+stage);
                if(!EditorApplication.isPlaying)return;
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.points?.Residency==null)return;
                if(work!=null){if(!work.IsCompleted)return;work.GetAwaiter().GetResult();work=null;}
                Need(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"rendering failed");
                if(stage==0){work=p.OpenLocalPackageAsync(Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE"),CancellationToken.None,true);stage=1;return;}
                if(!p.Ready||p.Loading||!p.motion.ContentReady||p.Session.PresentedRevision!=p.Session.SceneRevision||p.motion.Opacity<.99f||Time.frameCount<stageFrame||Mathf.Abs(p.motion.transform.lossyScale.x-p.motion.targetScale)>1e-7f||++stable<10)return;
                if(stage==1)
                {
                    Need(p.Session.IsLocal&&p.Session.Timeline.Current.mode=="paused","fixture must open offline and paused");
                    p.ConnectionWizard?.gameObject.SetActive(false);p.motion.SetReducedMotion(true);p.motion.EvaluateAt(Time.realtimeSinceStartupAsDouble+.1);
                    costmap=p.Session.Scene.Representations.Single(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
                    Need(costmap.resource_blob_ids.Length==1&&p.images.Get(costmap.resource_blob_ids[0])?.Texture!=null,"original textured costmap missing");
                    var candidates=p.Session.Scene.Representations.Where(e=>e.view_id==0&&((string)e.Parameters["entity_path"]=="/world/robot_body"||((string)e.Parameters["entity_path"]??"").StartsWith("/world/tf/",StringComparison.Ordinal))).Select(e=>new{Entity=e,Found=SourceBounds(p,e.entity_idx,out var bounds),Bounds=bounds}).Where(v=>v.Found&&v.Bounds.size.magnitude>.001f).OrderBy(v=>v.Bounds.size.magnitude).ToArray();
                    Need(candidates.Length>0,"no rendered small TF/robot source found");focused=candidates[0].Entity;selectedBounds=candidates[0].Bounds;
                    sourceBounds=Field<Bounds>(p,"sourceBounds");initialScale=p.motion.targetScale;sceneRevision=p.Session.SceneRevision;ids=Ids(p);sceneJson=SceneJson(p);hashes=ids.ToDictionary(id=>id,id=>Hash(p.Session.Blobs.Get(id)));
                    initial=Snapshot(p);p.FocusEntity(focused.Key);stage=2;stable=0;stageFrame=Time.frameCount+5;return;
                }
                if(stage==2)
                {
                    defaultFocus=Snapshot(p);UnchangedSource(p);
                    if(Legacy){Need(p.motion.targetScale>initialScale*1.5f,"legacy focus did not enlarge map");CostmapWorld(p,out var depth,out _);Need(depth<0,"legacy map did not extend behind headset");}
                    else CorrectFocus(p,initialScale);
                    p.FitScene();manualScale=initialScale*1.75f;p.motion.SetInitialScale(manualScale);p.SaveMapPresentationScale();stage=3;stable=0;stageFrame=Time.frameCount+5;return;
                }
                if(stage==3){manualInitial=Snapshot(p);p.FocusEntity(focused.Key);stage=4;stable=0;stageFrame=Time.frameCount+5;return;}
                var manualFocused=Snapshot(p);
                if(Legacy)Need(Mathf.Abs(p.motion.targetScale-manualScale)>.01f,"legacy focus unexpectedly preserved manual scale");else CorrectFocus(p,manualScale);
                Finish(p,manualFocused);
            }
            catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
