#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual production query/readback/lease lifecycle, not a stand-in buffer test.</summary>
    public static class VolumeQueryLifecycleVerification
    {
        const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
        static EditorApplication.CallbackFunction tick;
        static GameObject root;static Material material;static VolumeResidency residency;
        static WorkspacePresenter owner;static VolumeRenderer renderer;static VolumeGeometryGrabQuery query;
        static RerunXRSession session;static RecordingGeometryGrabResolver resolver;
        static VolumeResidency.Resource leased;static int stage,callbacks,admitted;static bool finished;
        static double deadline;static ulong blob;static string phase;
        static readonly Ray ray=new Ray(new Vector3(.5f,.5f,-1),Vector3.forward);
        public static void Run()
        {
            finished=false;blob=0;
            try{
                root=new GameObject("Volume production query lifecycle");
                owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;
                var motion=root.AddComponent<MotionSystem>();motion.enabled=false;motion.requested=true;motion.ContentReady=true;
                ((Spring)typeof(MotionSystem).GetField("fade",Fields).GetValue(motion)).Value=1;
                var points=root.AddComponent<PointRenderer>();points.enabled=false;points.motion=motion;
                renderer=root.AddComponent<VolumeRenderer>();renderer.points=points;renderer.motion=motion;
                material=new Material(Shader.Find("RerunXR/Volume"));renderer.material=material;
                residency=new VolumeResidency(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/VolumeUpload.compute"));renderer.Initialize(residency);
                owner.motion=motion;owner.points=points;owner.volumes=renderer;
                session=new RerunXRSession();typeof(WorkspacePresenter).GetProperty("Session").SetValue(owner,session);typeof(WorkspacePresenter).GetProperty("Ready").SetValue(owner,true);
                resolver=RecordingGeometryGrabResolver.Ensure(owner);resolver.enabled=false;
                query=new VolumeGeometryGrabQuery();stage=0;BeginDirect("finite-hit");
                tick=Tick;EditorApplication.update+=tick;
            }catch(Exception error){Finish(false,error);}
        }
        static void Prepare()
        {
            blob++;var id=990UL+blob;
            var tile=new VolumeTile(Frame(id));residency.Retain(new[]{id});Need(residency.Admit(tile,out var reason),reason??"admission failed");residency.Pump(1024,1000);
            leased=residency.Get(id);Need(leased!=null&&leased.Complete,"fixture never uploaded actual density");
            var entity=new SceneEntity{entity_idx=9,view_id=0,kind="volume",blob_ids=new[]{id},Parameters=new JObject()};
            renderer.Visible.Clear();renderer.Visible.Add(new VolumeRenderer.Volume{Entity=entity,Blob=id,Parameters=new VolumeParameters{world_from_volume=new[]{1f,0,0,0,0,1f,0,0,0,0,1f,0,0,0,0,1f},source_dimensions=new[]{2L,2L,2L},source_voxels=8}});
            typeof(SceneState).GetProperty("Representations").SetValue(session.Scene,new[]{entity});
            callbacks=admitted=0;deadline=EditorApplication.timeSinceStartup+20;
        }
        static int Leases()=> (int)typeof(VolumeResidency.Resource).GetField("QueryLeases",Fields).GetValue(leased);
        static void BeginDirect(string name)
        {
            phase=name;Prepare();
            Need(query.Request(owner,ray,5,hit=>{callbacks++;if(hit!=null){admitted++;Need(hit.Kind==PickPrimitiveKind.Volume&&hit.BlobId==990UL+blob&&hit.RayDistance>1&&hit.RayDistance<2,"production query returned wrong material hit");Need(float.IsFinite(hit.WorldPoint.sqrMagnitude),"production query returned nonfinite surface");}}),"actual density query was not accepted");
            Need(query.Pending&&Leases()>0,"query completed without real pending GPU work/texture lease");deadline=EditorApplication.timeSinceStartup+20;
        }
        static void RetirePending()
        {
            residency.Cancel(990UL+blob);Need(leased.Texture.IsCreated()&&Leases()>0,"submitted density texture freed before GPU drain");
        }
        static void Tick()
        {
            if(finished)return;
            try{
                Need(EditorApplication.timeSinceStartup<deadline,"timeout waiting for "+phase);
                if(stage==0&&callbacks==1&&!query.Pending){
                    Need(admitted==1&&!query.LastResultWasMiss&&Leases()==0,"finite query did not complete exactly once");
                    residency.Cancel(990UL+blob);Need(residency.ResourceCount==0,"completed finite query retained its texture lease");
                    stage=1;BeginDirect("cancel");query.Cancel();Need(callbacks==1&&admitted==0&&!query.Pending&&!query.LastResultWasMiss,"cancel did not complete once without admission");RetirePending();
                }else if(stage==1&&residency.ResourceCount==0){
                    Need(callbacks==1&&admitted==0,"cancel allowed a late GPU admission");stage=2;BeginDirect("dispose");query.Dispose();query.Dispose();Need(callbacks==1&&admitted==0,"dispose did not cancel exactly once");Need(!query.Request(owner,ray,5,_=>throw new InvalidOperationException("disposed query callback")),"disposed query accepted work");RetirePending();
                }else if(stage==2&&residency.ResourceCount==0){
                    Need(callbacks==1&&admitted==0,"dispose allowed a late GPU admission");stage=3;phase="resolver-source-replacement";Prepare();
                    Need(resolver.Request(ray,()=>true,hit=>{callbacks++;if(hit!=null)admitted++;}),"volume-only resolver did not accept actual density query");
                    Need(resolver.Pending&&Leases()>0,"resolver source test did not submit volume GPU work");deadline=EditorApplication.timeSinceStartup+20;
                    typeof(RerunXRSession).GetProperty("SourceGeneration").GetSetMethod(true).Invoke(session,new object[]{session.SourceGeneration+1});
                    typeof(RecordingGeometryGrabResolver).GetMethod("Update",Fields).Invoke(resolver,null);
                    Need(!resolver.Pending&&callbacks==1&&admitted==0,"source replacement did not invalidate resolver token exactly once");RetirePending();
                }else if(stage==3&&residency.ResourceCount==0){
                    Need(callbacks==1&&admitted==0,"old volume GPU result admitted after source replacement");
                    Need(VolumeGeometryGrabQuery.PendingDrainCount==0&&VolumeGeometryGrabQuery.DrainErrorCount==0,"query drain diagnostics are not clean");
                    Finish(true,null);
                }
            }catch(Exception error){Finish(false,error);}
        }
        static void Finish(bool passed,Exception error)
        {
            if(finished)return;finished=true;EditorApplication.update-=tick;tick=null;
            try{query?.Dispose();resolver?.Cancel();AsyncGPUReadback.WaitAllRequests();if(root!=null){typeof(WorkspacePresenter).GetProperty("Session").SetValue(owner,null);UnityEngine.Object.DestroyImmediate(root);}session?.Dispose();residency?.Dispose();if(material!=null)UnityEngine.Object.DestroyImmediate(material);}catch(Exception cleanup){passed=false;error=error??cleanup;}
            var folder=Environment.GetEnvironmentVariable("RERUN_XR_UI_AUDIT_OUTPUT")??Path.GetTempPath();Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"volume-query-lifecycle.json"),new JObject{["result"]=passed?"passed":"failed",["phase"]=phase,["actual_production_gpu_request"]=true,["finite_hit_cancel_dispose_source_change"]=passed,["pending_drains"]=VolumeGeometryGrabQuery.PendingDrainCount,["drain_errors"]=VolumeGeometryGrabQuery.DrainErrorCount,["error"]=error?.ToString()}.ToString());
            if(error!=null)Debug.LogException(error);else Debug.Log("RERUN_XR_VOLUME_QUERY_LIFECYCLE_PASS actual GPU request, cancel, dispose, source-token invalidation, texture drain");EditorApplication.Exit(passed?0:1);
        }
        static byte[] Frame(ulong id)
        {
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)){
                writer.Write(new byte[]{86,79,76,77});writer.Write((ushort)0);writer.Write((ushort)0);writer.Write(id);writer.Write(1u);writer.Write(52u);
                for(int axis=0;axis<3;axis++)writer.Write((ushort)2);writer.Write((byte)1);writer.Write((byte)1);
                for(int axis=0;axis<3;axis++)writer.Write(.5f);writer.Write(0f);writer.Write(1f);writer.Write(1f);writer.Write(100f);for(int i=0;i<8;i++)writer.Write(ushort.MaxValue);
            }return stream.ToArray();
        }
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Volume query lifecycle: "+reason);}
    }
}
#endif
