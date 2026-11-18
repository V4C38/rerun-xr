using System;
using System.Collections;
using System.Collections.Generic;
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
    /// <summary>Analytic source fixtures supplement authentic replay. Tests execute
    /// production compute kernels and the actual asynchronous PickPass owner.</summary>
    [InitializeOnLoad] public static class PickRenderingVerification
    {
        const string ShaderPath="Assets/RerunXRUnityClient/Shaders/Pick.compute";
        static int cases;static EditorApplication.CallbackFunction tick;static double deadline;
        const string Active="rerunxr.pick.gpu.active",Started="rerunxr.pick.gpu.started";
        static PickRenderingVerification(){EditorApplication.update+=BeginWhenPlaying;}
        public static void VerifyAndExit()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Single);
            SessionState.SetBool(Active,true);SessionState.SetString(Started,DateTime.UtcNow.AddMinutes(3).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void BeginWhenPlaying()
        {
            if(!SessionState.GetBool(Active,false))return;
            if(DateTime.UtcNow.Ticks>long.Parse(SessionState.GetString(Started,"0"))){SessionState.SetBool(Active,false);Debug.LogError("Picking GPU verification could not enter play mode");EditorApplication.Exit(1);return;}
            if(!EditorApplication.isPlaying)return;
            SessionState.SetBool(Active,false);
            Run(()=>EditorApplication.Exit(0),error=>{Debug.LogException(error);EditorApplication.Exit(1);});
        }
        public static void Run(Action success,Action<Exception> failure)
        {
            try{cases=0;VerifyKernels();VerifyMeshColliders();StartRuntime(()=>{Debug.Log("RERUN_XR_PICK_GPU_PASS cases="+cases);success();},failure);}
            catch(Exception error){failure(error);}
        }
        static void Require(bool value,string reason){if(!value)throw new InvalidOperationException("Picking GPU: "+reason);cases++;}
        static GraphicsBuffer Raw(byte[] bytes){var words=new uint[(bytes.Length+3)/4];Buffer.BlockCopy(bytes,0,words,0,bytes.Length);var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4);buffer.SetData(words);return buffer;}
        static byte[] Bytes(Action<BinaryWriter> body){using(var stream=new MemoryStream()){using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))body(writer);return stream.ToArray();}}
        static byte[] Points(float radius=0.1f,uint flags=1)
        {
            // Three exact positions (0,0,2), (0,0,4), (1,0,2). Degenerate Y.
            return Bytes(w=>{foreach(var f in new[]{0f,0f,2f,1f,0f,4f,1f/65535,0f,2f/65535})w.Write(f);w.Write(3u);w.Write(flags);w.Write(radius);foreach(var q in new[]{new ushort[]{0,0,0,0},new ushort[]{0,0,65535,0},new ushort[]{65535,0,0,0}})foreach(var v in q)w.Write(v);foreach(var rgba in new[]{0xffffffffu,0xffffffffu,0xffffffffu})w.Write(rgba);if(flags==5)foreach(var f in new[]{radius,-8f,.1f})w.Write(f);});
        }
        static byte[] Frame(string kind,byte[] payload,ulong id=1,uint entity=1)=>Bytes(w=>{w.Write(System.Text.Encoding.ASCII.GetBytes(kind));w.Write((ushort)1);w.Write((ushort)0);w.Write(id);w.Write(entity);w.Write(payload.Length);w.Write(payload);});
        static void Common(ComputeShader shader)
        {
            WorkspaceCircleClipBinding.Bind(shader,WorkspaceCircleClipSnapshot.Disabled);
            shader.SetVector("_RayOrigin",Vector3.zero);shader.SetVector("_RayDirection",Vector3.forward);shader.SetVector("_CameraPosition",Vector3.zero);shader.SetVector("_CameraForward",Vector3.forward);shader.SetVector("_CameraRight",Vector3.right);shader.SetVector("_CameraUp",Vector3.up);shader.SetFloat("_MaxDistance",20);shader.SetVector("_CameraNearFar",new Vector4(.001f,20,0,0));shader.SetMatrix("_WorldToClip",Matrix4x4.Perspective(60,1,.001f,20)*Matrix4x4.Scale(new Vector3(1,1,-1)));shader.SetFloat("_WorldUnitsPerPixel",.01f);shader.SetVector("_ProjectionPixelScale",new Vector4(200,200,0,0));shader.SetInt("_Orthographic",0);shader.SetInt("_OwnerIndex",0);shader.SetInt("_PoseIndex",0);shader.SetInt("_CandidateOffset",0);shader.SetInt("_Base",0);shader.SetInt("_HasArgumentCount",0);shader.SetFloat("_RadiusScale",1);shader.SetMatrix("_GeometryToWorld",Matrix4x4.identity);shader.SetMatrix("_WorldToRoot",Matrix4x4.identity);
        }
        static PickPass.Candidate Read(GraphicsBuffer buffer){var result=new PickPass.Candidate[1];buffer.GetData(result);return result[0];}
        static void Hit(PickPass.Candidate value,uint index,float z,string label){Require(value.Valid==1&&value.Index==index&&Mathf.Abs(value.Distance-z)<.0001f&&Vector3.Distance(value.Root,new Vector3(0,0,z))<.0001f,label+": index="+value.Index+" point="+value.Root+" distance="+value.Distance);}
        static void HitAt(PickPass.Candidate value,uint index,Vector3 position,float distance,string label){Require(value.Valid==1&&value.Index==index&&Mathf.Abs(value.Distance-distance)<1e-4f&&Vector3.Distance(value.Root,position)<1e-4f,label);}
        static void VerifyKernels()
        {
            var shader=UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath));if(shader==null)throw new InvalidOperationException("Pick.compute missing");
            var output=new GraphicsBuffer(GraphicsBuffer.Target.Structured,256,32);var result=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,32);var counts=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4);
            try
            {
                Common(shader);int kernel=shader.FindKernel("Points");using(var geometry=Raw(Points()))
                {
                    shader.SetBuffer(kernel,"_Geometry",geometry);shader.SetBuffer(kernel,"_Candidates",output);shader.SetBuffer(kernel,"_ArgumentCounts",counts);shader.SetInt("_Count",3);shader.Dispatch(kernel,1,1,1);Hit(Read(output),0,1.9f,"nearest curved point surface");
                    shader.SetVector("_RayOrigin",new Vector3(.101f,0,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"point disc outside radius");
                    shader.SetVector("_RayOrigin",Vector3.zero);shader.SetInt("_HasArgumentCount",1);counts.SetData(new[]{0u});shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"zero visible PNTS LOD count");counts.SetData(new[]{1u});shader.Dispatch(kernel,1,1,1);Hit(Read(output),0,1.9f,"one visible PNTS LOD count");
                    shader.SetInt("_HasArgumentCount",0);shader.SetMatrix("_GeometryToWorld",Matrix4x4.Translate(new Vector3(0,0,1)));shader.SetMatrix("_WorldToRoot",Matrix4x4.Translate(new Vector3(0,0,-1)));shader.Dispatch(kernel,1,1,1);var moved=Read(output);Require(Mathf.Abs(moved.Distance-2.9f)<1e-5&&Mathf.Abs(moved.Root.z-1.9f)<1e-5,"workspace removed from hit");
                    Common(shader);WorkspaceCircleClipBinding.Bind(shader,new WorkspaceCircleClipSnapshot(new Vector3(0,0,1.9f),Vector3.up,.025f,true,1));shader.Dispatch(kernel,1,1,1);Hit(Read(output),0,1.9f,"circle uses curved point surface rather than its outside billboard center");
                    WorkspaceCircleClipBinding.Bind(shader,new WorkspaceCircleClipSnapshot(new Vector3(0,0,2),Vector3.up,.05f,true,2));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"outside-circle curved point cannot be picked");
                    foreach(float height in new[]{-4f,4f}){
                        var lifted=new Vector3(0,height,0);shader.SetVector("_RayOrigin",lifted);shader.SetVector("_CameraPosition",lifted);
                        shader.SetMatrix("_GeometryToWorld",Matrix4x4.Translate(lifted));shader.SetMatrix("_WorldToRoot",Matrix4x4.Translate(-lifted));
                        shader.SetMatrix("_WorldToClip",Matrix4x4.Perspective(60,1,.001f,20)*Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.Translate(-lifted));
                        WorkspaceCircleClipBinding.Bind(shader,new WorkspaceCircleClipSnapshot(new Vector3(0,100,1.9f),Vector3.forward,.025f,true,3));
                        shader.Dispatch(kernel,1,1,1);Hit(Read(output),0,1.9f,"world-up cylinder retains inside curved surface at height "+height);
                        WorkspaceCircleClipBinding.Bind(shader,new WorkspaceCircleClipSnapshot(Vector3.zero,Vector3.forward,.05f,true,4));
                        shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"tilted requested normal cannot admit a horizontally outside point at height "+height);
                    }
                }
                Common(shader);using(var geometry=Raw(Points(8,3))){shader.SetBuffer(kernel,"_Geometry",geometry);shader.SetVector("_RayOrigin",new Vector3(.15f,0,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==1,"screen radius uses perspective depth");shader.SetInt("_Orthographic",1);shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"screen radius uses orthographic constant");}
                Common(shader);using(var geometry=Raw(Points(.1f,5))){shader.SetBuffer(kernel,"_Geometry",geometry);shader.SetVector("_RayOrigin",new Vector3(.15f,0,0));shader.Dispatch(kernel,1,1,1);HitAt(Read(output),1,new Vector3(.15f,0,4-Mathf.Sqrt(.32f*.32f-.15f*.15f)),4-Mathf.Sqrt(.32f*.32f-.15f*.15f),"mixed signed per-point radii skip narrow near point");}
                Common(shader);kernel=shader.FindKernel("Lines");var line=Bytes(w=>{w.Write(1u);w.Write(2u);w.Write(0u);w.Write(.1f);w.Write(0u);w.Write(2u);foreach(var f in new[]{-1f,0f,2f,1f,0f,2f})w.Write(f);w.Write(0xffffffffu);});
                using(var geometry=Raw(line)){shader.SetBuffer(kernel,"_Geometry",geometry);shader.SetBuffer(kernel,"_Candidates",output);shader.SetInt("_Count",1);shader.Dispatch(kernel,1,1,1);Hit(Read(output),0,2,"billboard line center");shader.SetVector("_RayOrigin",new Vector3(1.05f,0,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"hard line endpoint is not a capsule");shader.SetVector("_RayOrigin",new Vector3(0,.101f,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"line outside width");
                    WorkspaceCircleClipBinding.Bind(shader,new WorkspaceCircleClipSnapshot(new Vector3(0,0,2),Vector3.up,.2f,true,4));shader.SetVector("_RayOrigin",new Vector3(.15f,0,0));shader.Dispatch(kernel,1,1,1);HitAt(Read(output),0,new Vector3(.15f,0,2),2,"line crossing circle retains its inside section");shader.SetVector("_RayOrigin",new Vector3(.25f,0,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"same line outside circle cannot be picked");}
                Common(shader);kernel=shader.FindKernel("Surface");var texture=new Texture2D(2,1,TextureFormat.RGBA32,false,true);texture.filterMode=FilterMode.Point;texture.wrapMode=TextureWrapMode.Clamp;texture.SetPixels(new[]{Color.clear,Color.white});texture.Apply();
                try{shader.SetBuffer(kernel,"_Candidates",output);shader.SetInt("_HasSurfaceTexture",1);shader.SetTexture(kernel,"_SurfaceTexture",texture);shader.SetInt("_Count",7);shader.SetFloat("_SurfaceAlpha",1);shader.SetFloat("_SurfaceDistance",2);shader.SetVector("_SurfaceRoot",new Vector4(0,0,2,1));shader.SetVector("_SurfaceWorld",new Vector4(0,0,2,1));shader.SetVector("_SurfaceUv",new Vector4(.25f,.5f,0,0));shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"transparent texture rejects collider front");shader.SetVector("_SurfaceUv",new Vector4(.75f,.5f,0,0));shader.Dispatch(kernel,1,1,1);Hit(Read(output),7,2,"opaque texture accepts collider hit");}finally{UnityEngine.Object.DestroyImmediate(texture);}
                Common(shader);kernel=shader.FindKernel("Depth");var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/typed-depth/typed-depth.json"))));var selected=fixture["valid"].First(item=>(string)item["name"]=="selected_source_pixel_nonzero_origin_stride");var hex=(string)selected["frame_hex"];var depthBytes=Enumerable.Range(0,hex.Length/2).Select(i=>Convert.ToByte(hex.Substring(i*2,2),16)).ToArray();var tile=new DepthTile(depthBytes);var payload=depthBytes.Skip(BinaryHeader.Size).ToArray();
                using(var buffer=Raw(payload))using(var positive=new GraphicsBuffer(GraphicsBuffer.Target.Structured,tile.PositivePixelIndices().Length,4))
                {
                    var resource=new GpuResidency.DepthResource(tile){Buffer=buffer,PositiveBuffer=positive};positive.SetData(resource.PositivePixels);DepthGpu.Bind(shader,kernel,resource);DepthGpu.BindInterpolation(shader,kernel,resource,null,0);shader.SetVector("_Sample",new Vector4(2,1,2,0));shader.SetVector("_SourceSize",new Vector4(8,6,0,0));shader.SetVector("_Intrinsics",new Vector4(4,8,1,.5f));shader.SetMatrix("_CameraToRoot",Matrix4x4.identity);shader.SetFloat("_Fill",.2f);shader.SetInt("_Colormap",1);shader.SetVector("_DepthRange",new Vector4(0,4,0,0));shader.SetInt("_HasSurfaceTexture",0);shader.SetInt("_SampleCount",4);shader.SetBuffer(kernel,"_Candidates",output);var white=Texture2D.whiteTexture;shader.SetTexture(kernel,"_SurfaceTexture",white);shader.SetVector("_RayOrigin",new Vector3(-.25f,.125f,0));shader.Dispatch(kernel,1,1,1);var picked=Read(output);Require(picked.Valid==1&&picked.Index==2&&Vector3.Distance(picked.Root,new Vector3(-.25f,.125f,2))<1e-5f,"typed depth uses selected source pixel and nonzero sample origin/stride");shader.SetInt("_SampleCount",1);shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==0,"depth pick excludes pixels removed by actual LOD sample count");shader.SetInt("_SampleCount",2);shader.Dispatch(kernel,1,1,1);Require(Read(output).Valid==1&&Read(output).Index==2,"depth actual LOD picks floor-distributed source sample");
                }
                VerifyDepthInterpolation(shader, output);
                kernel=shader.FindKernel("Reduce");output.SetData(new[]{new PickPass.Candidate{Distance=2,Root=new Vector3(0,0,2),Valid=1,Owner=2,Index=0},new PickPass.Candidate{Distance=2,Root=new Vector3(0,0,2),Valid=1,Owner=1,Index=3},new PickPass.Candidate{Distance=2,Root=new Vector3(0,0,2),Valid=1,Owner=1,Index=2}});shader.SetInt("_InputCount",3);shader.SetBuffer(kernel,"_InputCandidates",output);shader.SetBuffer(kernel,"_Result",result);shader.Dispatch(kernel,1,1,1);var tied=Read(result);Require(tied.Owner==1&&tied.Index==2,"stable nearest tie reduction");
            }
            finally{output.Dispose();result.Dispose();counts.Dispose();UnityEngine.Object.DestroyImmediate(shader);}
        }
        static void VerifyDepthInterpolation(ComputeShader shader, GraphicsBuffer output)
        {
            byte[] Grid(ushort depth, int? changedPixel = null, ushort value = 0, int? changedRay = null) =>
                Bytes(writer =>
                {
                    writer.Write((ushort)3); writer.Write((ushort)3);
                    writer.Write((byte)2); writer.Write((byte)8); writer.Write((ushort)1);
                    writer.Write(1000.0);
                    for (int i = 0; i < 9; i++) writer.Write(i == changedPixel ? value : depth);
                    writer.Write((ushort)0);
                    for (int i = 0; i < 9; i++) writer.Write((uint)(i == changedRay ? 0 : i));
                });
            var source = Grid(1000);
            var tile = new DepthTile(Frame("DPTH", source));
            using var current = Raw(source);
            using var positive = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 9, 4);
            var resource = new GpuResidency.DepthResource(tile) { Buffer = current, PositiveBuffer = positive };
            positive.SetData(resource.PositivePixels);
            Common(shader);
            int kernel = shader.FindKernel("Depth");
            DepthGpu.Bind(shader, kernel, resource);
            shader.SetMatrix("_CameraToRoot", Matrix4x4.identity);
            shader.SetVector("_Intrinsics", new Vector4(3, 3, 1, 1));
            shader.SetFloat("_Fill", .1f);
            shader.SetInt("_HasSurfaceTexture", 0);
            shader.SetInt("_SampleCount", 9);
            shader.SetVector("_DepthRange", new Vector4(0, 2, 0, 0));
            shader.SetInt("_Colormap", 1);
            shader.SetTexture(kernel, "_SurfaceTexture", Texture2D.whiteTexture);
            shader.SetBuffer(kernel, "_Candidates", output);
            void Probe(byte[] next, float fraction, float z, string label)
            {
                using var target = Raw(next);
                var nextResource = new GpuResidency.DepthResource(new DepthTile(Frame("DPTH", next))) { Buffer = target };
                DepthGpu.BindInterpolation(shader, kernel, resource, nextResource, fraction);
                shader.Dispatch(kernel, 1, 1, 1);
                Hit(Read(output), 4, z, label);
            }
            Probe(Grid(1016), .5f, 1.008f, "matching surface blends in depth picking");
            Probe(Grid(1016), 0, 1, "zero fraction keeps the original surface");
            Probe(Grid(1016, changedRay: 4), .5f, 1, "different center ray holds");
            Probe(Grid(1016, changedRay: 5), .5f, 1, "non-adjacent neighbour ray holds");
            Probe(Grid(1016, 4), .5f, 1, "invalid future depth holds");
            Probe(Grid(1021), .5f, 1, "large temporal depth change holds");
            Probe(Grid(1016, 5, 1090), .5f, 1, "future depth edge holds");
        }
        static void RaycastsReady(MeshPickCache cache,PickDraw draw,Ray ray,float limit,List<RaycastHit> hits)
        {
            if(cache.TryRaycasts(draw,ray,limit,hits))return;
            Require(cache.PendingBakes>0,"new collider enters worker bake instead of synchronous cooking");
            cache.CompletePendingForVerification();
            Require(cache.TryRaycasts(draw,ray,limit,hits),"explicit fixture barrier completes bake");
        }
        static void VerifyMeshColliders()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/meshes.json"))));var hex=(string)fixture["frame_hex"];var bytes=Enumerable.Range(0,hex.Length/2).Select(i=>Convert.ToByte(hex.Substring(i*2,2),16)).ToArray();var tile=new MeshTile(bytes);
            var affine=Matrix4x4.identity;affine.m01=.4f;affine.m02=.4f;affine.m12=1;affine.m03=3;affine.m13=-1;affine.m23=2;affine.m22=0; // Genuine rank-two placement, no inverse geometry required.
            var scene=Matrix4x4.Translate(new Vector3(2,0,1))*Matrix4x4.Scale(new Vector3(-1,2,.5f));var center=(scene*affine).MultiplyPoint3x4(new Vector3(1,0,.5f));var ray=new Ray(center-Vector3.forward*2,Vector3.forward);var hits=new List<RaycastHit>();
            var draw=new PickDraw{BlobId=tile.Header.BlobId,Mesh=tile,Kind=PickPrimitiveKind.Mesh,Scene=scene,RootFromGeometry=affine};
            using(var cache=new MeshPickCache())
            {
                RaycastsReady(cache,draw,ray,10,hits);Require(hits.Count==1&&Mathf.Abs(hits[0].distance-2)<1e-5f&&Vector3.Distance(hits[0].point,center)<1e-5f,"real baked collider preserves shear, reflection, rank-two affine and original triangle indices");Require(hits[0].triangleIndex==0,"collider cooked/reordered original triangle index");RaycastsReady(cache,draw,ray,10,hits);Require(cache.Count==1,"immutable collider was duplicated for repeated source draw");
                foreach(var face in new[]{2,3})
                {
                    var payload=Bytes(w=>{w.Write(bytes,BinaryHeader.Size,bytes.Length-BinaryHeader.Size);w.Write(0u);w.Write(0ul);w.Write(0xffffffffu);w.Write((byte)face);w.Write(new byte[3]);});var materialTile=new MeshTile(Frame("MESH",payload,(ulong)(100+face)));draw.Mesh=materialTile;draw.BlobId=materialTile.Header.BlobId;
                    RaycastsReady(cache,draw,ray,10,hits);Require((hits.Count>0)==(face==3),"recorded front/back face after display reflection");RaycastsReady(cache,draw,new Ray(center+Vector3.forward*2,Vector3.back),10,hits);Require((hits.Count>0)==(face==2),"reverse ray respects recorded source face");
                }
                Require(cache.BakesStarted==3&&cache.BakesCompleted==3,"immutable collider repeated draw reuses a completed worker bake");
                cache.Clear();Require(cache.Count==0&&cache.ResidentBytes==0,"completed collider budget retires immediately");
                Require(!cache.TryRaycasts(draw,ray,10,hits)&&cache.PendingBakes==1,"new immutable epoch starts asynchronously");
                long pendingBytes=cache.ResidentBytes;cache.Clear();Require(cache.ResidentBytes==pendingBytes&&cache.Count==1,"clear retains native mesh until worker completion");
                cache.CompletePendingForVerification();Require(cache.Count==0&&cache.ResidentBytes==0,"cleared bake retires after worker completion");
                Require(!cache.TryRaycasts(draw,ray,10,hits),"disposed-owner bake starts asynchronously");cache.Dispose();
                Require(cache.ResidentBytes>0&&MeshPickCache.OutstandingBakes<=2,"disposed owner retains bounded worker-owned mesh");
                cache.CompletePendingForVerification();Require(cache.ResidentBytes==0&&MeshPickCache.OutstandingBakes==0,"disposed owner drains worker before destroying native resources");
            }
        }
        static void Set(object owner,string field,object value)=>owner.GetType().GetField(field,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).SetValue(owner,value);
        static void StartRuntime(Action success,Action<Exception> failure)
        {
            var root=new GameObject("Production PickPass verification");root.SetActive(false);var cameraRoot=new GameObject("Pick verification camera");var camera=cameraRoot.AddComponent<Camera>();camera.enabled=false;camera.aspect=1;var cameraTarget=RenderTexture.GetTemporary(128,128,24);camera.targetTexture=cameraTarget;camera.farClipPlane=20;
            var point=root.AddComponent<PointRenderer>();var motion=root.AddComponent<MotionSystem>();var theme=ScriptableObject.CreateInstance<RerunTheme>();motion.theme=theme;motion.requested=true;motion.reducedMotion=true;var now=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)motion.EvaluateAt(now+i*.1);point.motion=motion;point.view=camera;
            var residency=new GpuResidency(GpuResidency.SlotBytes);typeof(PointRenderer).GetProperty("Residency").SetValue(point,residency);typeof(PointRenderer).GetProperty("PoseResources").SetValue(point,new InstancePoseResources());var args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,1,16);args.SetData(new[]{18u,1u,0u,0u});Set(point,"args",args);
            var bytes=Frame("PNTS",Points());var cache=new BlobCache(4096);cache.Add(1,bytes);while(!point.Apply(new[]{1ul},cache,65536)){}
            var entity=new SceneEntity{entity_idx=1,view_id=0,kind="points",blob_ids=new[]{1ul},resource_blob_ids=Array.Empty<ulong>(),Parameters=new JObject{{"entity_path","/analytic/points"}}};point.SetScene(new[]{entity});while(!point.Apply(new[]{1ul},cache,65536)){}var groups=(IEnumerable)typeof(PointRenderer).GetMethod("CurrentGroups",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(point,null);var draws=(IList)typeof(PointRenderer).GetField("draws",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(point);foreach(var group in groups){Set(group,"TileCount",1);Set(group,"DrawBase",0);draws.Add(group);}
            var pass=root.AddComponent<PickPass>();pass.shader=AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);pass.points=point;pass.Initialize();int completed=0,missed=0;int stageForHit=0;RoboticsMeshRenderer meshRenderer=null;bool current=true;string error=null;Camera scientificCamera=null;WorkspaceSpatialPresentation spatial=null;GameObject gatewayRoot=null;
            pass.Missed+=_=>missed++;
            pass.Completed+=hit=>{try{Require(hit.SpaceOrigin=="/offset"&&hit.Position[0]==-5&&Math.Abs(hit.Position[2]-(stageForHit==2?2:1.9))<.0001,"runtime view-origin coordinates");if(stageForHit>=1)Require(hit.OfferId==41&&hit.SampleTime==123,"retained completed source was mislabeled as latest requested epoch");if(stageForHit==2)Require(hit.Kind==PickPrimitiveKind.Mesh&&hit.PrimitiveIndex==0,"production mesh worker yields original source triangle");completed++;}catch(Exception e){error=e.Message;}};pass.Failed+=reason=>error=reason;
            pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,10);
            deadline=EditorApplication.timeSinceStartup+15;
            Action cleanup=()=>{EditorApplication.update-=tick;tick=null;if(gatewayRoot!=null)UnityEngine.Object.DestroyImmediate(gatewayRoot);pass.Dispose();AsyncGPUReadback.WaitAllRequests();residency.Dispose();typeof(PointRenderer).GetProperty("Residency").SetValue(point,null);point.PoseResources.Dispose();typeof(PointRenderer).GetProperty("PoseResources").SetValue(point,null);args.Dispose();Set(point,"args",null);UnityEngine.Object.DestroyImmediate(root);if(scientificCamera!=null){scientificCamera.targetTexture=null;UnityEngine.Object.DestroyImmediate(scientificCamera.gameObject);}camera.targetTexture=null;RenderTexture.ReleaseTemporary(cameraTarget);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(theme);};
            int stage=0;
            tick=()=>{try{
                if(error!=null)throw new InvalidOperationException(error);if(EditorApplication.timeSinceStartup>deadline)throw new TimeoutException("Production picking readback timed out");
                pass.RenderPreparedView(0,camera);
                if(stage==0&&completed==1&&!pass.Busy){Require(!pass.RetainedBlobIds.Any(),"completed GPU request releases resource loans");entity.SelectionOffer=41;entity.SelectionTime=123;entity.Parameters["view_from_root"]=new JArray(1,0,0,0,1,0,0,0,1,-5,0,0);entity.Parameters["view_origin"]="/offset";entity.Parameters["view_coordinates"]="RDF";stageForHit=1;current=true;pass.RequestPick(0,"/latest",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),456,()=>current,11,0,42);stage=1;}
                else if(stage==1&&completed==2&&!pass.Busy){pass.RequestPick(0,"/offset",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),123,()=>current,12);pass.RenderPreparedView(0,camera);current=false;pass.Cancel();stage=2;}
                else if(stage==2&&!pass.Busy){Require(completed==2,"cancelled asynchronous hit cannot publish");Require(pass.ColliderBytes==0,"point picking does not allocate mesh colliders");point.SetScene(Array.Empty<SceneEntity>());Require(!point.PickDraws(0).Any(),"hidden source draw metadata retires before the next render pass");
                    draws.Clear();var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/meshes.json"))));var hex=(string)fixture["frame_hex"];var meshBytes=Enumerable.Range(0,hex.Length/2).Select(i=>Convert.ToByte(hex.Substring(i*2,2),16)).ToArray();var tile=new MeshTile(meshBytes);var meshCache=new BlobCache(4096);meshCache.Add(tile.Header.BlobId,meshBytes);while(!residency.ApplyMeshes(new[]{tile.Header.BlobId},meshCache,65536)){}
                    meshRenderer=root.AddComponent<RoboticsMeshRenderer>();meshRenderer.points=point;meshRenderer.motion=motion;
                    var meshEntity=new SceneEntity{entity_idx=2,view_id=0,kind="mesh",blob_ids=new[]{tile.Header.BlobId},resource_blob_ids=Array.Empty<ulong>(),SelectionOffer=41,SelectionTime=123,Parameters=new JObject{{"entity_path","/analytic/mesh"},{"mesh_draws",new JArray(new JObject{{"blob_id",tile.Header.BlobId},{"root_from_mesh",new JArray(1,0,0,0,1,0,0,1,0,-1,-.5,2)}})},{"view_origin","/offset"},{"view_coordinates","RDF"},{"view_from_root",new JArray(1,0,0,0,1,0,0,0,1,-5,0,0)}}};
                    meshRenderer.SetScene(new[]{meshEntity},null);Require(meshRenderer.PickDraws(0).Count()==1,"production mesh renderer supplies immutable source draw");pass.meshes=meshRenderer;stageForHit=2;current=true;pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,13,0,41);pass.RenderPreparedView(0,camera);
                    Require(pass.Busy&&pass.ColliderBakesStarted==1&&completed==2,"PickPass retains draw while asynchronous collider bake is pending");Require(pass.RetainedBlobIds.Contains(tile.Header.BlobId),"pending bake request retains immutable source resource loan");stage=3;
                }
                else if(stage==3&&completed==3&&!pass.Busy){Require(!pass.RetainedBlobIds.Any(),"mesh GPU result releases source loan");pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,14,0,41);stage=4;}
                else if(stage==4&&completed==4&&!pass.Busy){
                    Require(pass.ColliderBakesStarted==1&&pass.ColliderBakesPending==0,"repeated production mesh pick reuses completed worker bake");
                    spatial=motion.EnsureSpatialPresentation();spatial.Initialize(new Vector3(0,0,2),0,.2f,Vector3.zero,1);spatial.Evaluate(new Vector3(0,0,2),Quaternion.identity,1,0,true,true,0,out _,out _,out _);
                    pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,15,0,41);pass.RenderPreparedView(0,camera);
                    // Change the actual presented circle after dispatch, before its
                    // asynchronous result can publish a now invisible source hit.
                    spatial.SetPlatformPose(new Vector3(1,0,2),0);spatial.Evaluate(new Vector3(1,0,2),Quaternion.identity,1,0,true,true,0,out _,out _,out _);stage=5;
                }
                else if(stage==5&&!pass.Busy){Require(completed==4,"circle change did not invalidate an in-flight pick");Require(!pass.RetainedBlobIds.Any(),"stale circle request retained source loans");pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,16,0,41);stage=6;}
                else if(stage==6&&!pass.Busy){
                    Require(completed==4&&missed==1,"outside-circle CPU mesh hit was not rejected");
                    scientificCamera=new GameObject("Alternate world camera").AddComponent<Camera>();scientificCamera.enabled=false;scientificCamera.targetTexture=cameraTarget;scientificCamera.aspect=1;scientificCamera.farClipPlane=20;
                    pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,17,0,41);pass.RenderPreparedView(0,scientificCamera);stage=7;
                }
                else if(stage==7&&!pass.Busy){
                    Require(completed==4&&missed==2,"alternate world camera bypassed the cylinder");
                    spatial.SetPlatformPose(new Vector3(0,0,2),0);spatial.Evaluate(new Vector3(0,0,2),Quaternion.identity,1,0,true,true,0,out _,out _,out _);
                    pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,20,0,41);pass.RenderPreparedView(0,scientificCamera);
                    spatial.SetPlatformPose(new Vector3(1,0,2),0);spatial.Evaluate(new Vector3(1,0,2),Quaternion.identity,1,0,true,true,0,out _,out _,out _);stage=8;
                }
                else if(stage==8&&!pass.Busy){
                    Require(completed==4&&missed==2,"alternate world camera published a pick after its cylinder changed");
                    Require(!pass.RetainedBlobIds.Any(),"alternate-camera stale pick retained source loans");
                    spatial.SetPlatformPose(new Vector3(0,0,2),0);spatial.Evaluate(new Vector3(0,0,2),Quaternion.identity,1,0,true,true,0,out _,out _,out _);
                    pass.RequestPick(0,"/offset",Matrix4x4.Translate(new Vector3(-5,0,0)),new Ray(Vector3.zero,Vector3.forward),123,()=>current,21,0,41);pass.RenderPreparedView(0,scientificCamera);stage=9;
                }
                else if(stage==9&&completed==5&&!pass.Busy){
                    Require(pass.ColliderBakesStarted==1,"world/offscreen clip policy duplicated immutable collider resources");
                    // The ordinary request-current callback runs inside the real
                    // submission gateway, without a test-only runtime hook.
                    var presenter=root.AddComponent<WorkspacePresenter>();presenter.view=camera;presenter.points=point;presenter.motion=motion;presenter.theme=theme;presenter.picking=pass;
                    // The renderers intentionally stay inactive, but recorded panels need
                    // an active hierarchy for their production canvas lifetime policy.
                    gatewayRoot=new GameObject("Active recorded-view gateway fixture");
                    var gateway=gatewayRoot.AddComponent<SpatialViewPresentation>();gateway.Initialize(presenter);point.SpatialViews=gateway;
                    int heroChecks=0,offscreenChecks=0;
                    bool InspectScope(bool offscreen){
                        Require(gateway.SubmittingGeometry&&gateway.Offscreen==offscreen,"clip policy was not inspected inside its actual submission scope");
                        var heroClip=point.CaptureCircleClip(camera);
                        Require(heroClip.Enabled==!offscreen,"hero/default clip did not follow its submission scope");
                        Require(point.CaptureCircleClip().Enabled==!offscreen,"default clip did not follow its submission scope");
                        Require(point.CaptureCircleClip(scientificCamera).Enabled==!offscreen,"alternate world camera did not follow explicit recorded offscreen submission scope");
                        if(offscreen)offscreenChecks++;else{Require(heroClip.Revision==spatial.PresentedClip.Revision,"hero gateway did not capture the presented circle");heroChecks++;}
                        return false;
                    }
                    pass.RequestPick(0,"/",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),123,()=>InspectScope(false),18);presenter.RenderSpatialPresentation();
                    Require(heroChecks==1&&!pass.Busy,"hero gateway did not evaluate its queued request exactly once");
                    var layout=BlueprintLayout.Read(JObject.Parse("{\"source\":\"recording\",\"root_container\":1,\"views\":[{\"view_id\":0,\"class\":\"Spatial3D\"},{\"view_id\":1,\"class\":\"Spatial3D\"}],\"containers\":[{\"container_id\":1,\"kind\":\"Horizontal\",\"children\":[{\"view_id\":0},{\"view_id\":1}]}]}"));
                    gateway.SetScene(layout,Array.Empty<SceneEntity>());
                    gateway.RenderViews(); // Register the recorded panel's real motion owner.
                    var panel=PanelMotion.ViewTransform(1);var panelDriver=panel!=null?panel.GetComponent<MotionSystem>():null;
                    Require(panelDriver!=null&&panel.gameObject.activeInHierarchy,"recorded gateway fixture did not admit an active panel");
                    var panelNow=Time.realtimeSinceStartupAsDouble;for(int i=0;i<30;i++)panelDriver.EvaluateAt(panelNow+i*.1);
                    Require(panelDriver.Visibility==WorkspaceVisibility.Shown,"recorded panel did not complete its deterministic reveal");
                    pass.RequestPick(1,"/",Matrix4x4.identity,new Ray(Vector3.zero,Vector3.forward),123,()=>InspectScope(true),19);gateway.RenderViews();
                    Require(offscreenChecks==1&&!pass.Busy&&gateway.CompletedPasses==1,"recorded offscreen gateway did not evaluate its queued request exactly once: callbacks="+offscreenChecks+" busy="+pass.Busy+" passes="+gateway.CompletedPasses);
                    Require(!gateway.SubmittingGeometry&&!gateway.Offscreen&&point.CaptureCircleClip(camera).Enabled&&point.CaptureCircleClip(scientificCamera).Enabled,"world clip scope was not restored after explicit recorded offscreen submissions");
                    cleanup();success();
                }
            }catch(Exception e){cleanup();failure(e);}};
            EditorApplication.update+=tick;
        }
    }
}
