using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production GPU buffers/shaders, original source poses and an independent analytical oracle.</summary>
    public static class PoseRenderingVerification
    {
        const int Size=384;
        static readonly Color Clear=new Color(.137f,.419f,.731f,1);
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Pose GPU: "+message);}
        static string PathOf(SceneEntity e)=>(string)e.Parameters["entity_path"]??"";
        static Vector3 Vector(JToken token)=>new Vector3((float)token[0],(float)token[1],(float)token[2]);
        static Vector3 Centroid(JToken positions)=>(Vector(positions[0])+Vector(positions[1])+Vector(positions[2]))/3;
        static bool Ink(Color c)=>Mathf.Abs(c.r-Clear.r)+Mathf.Abs(c.g-Clear.g)+Mathf.Abs(c.b-Clear.b)>.08f;
        static void Read(RenderTexture target,Texture2D image){var old=RenderTexture.active;try{RenderTexture.active=target;image.ReadPixels(new Rect(0,0,Size,Size),0,0);image.Apply();}finally{RenderTexture.active=old;}}
        static void Pixel(Camera camera,Texture2D image,Vector3 point,string label)
        {
            // GPU projection is the exact matrix supplied to the render texture.
            var clip=GL.GetGPUProjectionMatrix(camera.projectionMatrix,true)*camera.worldToCameraMatrix*new Vector4(point.x,point.y,point.z,1);
            var x=Mathf.RoundToInt((clip.x/clip.w*.5f+.5f)*Size);var y=Mathf.RoundToInt((clip.y/clip.w*.5f+.5f)*Size);
            Require(x>2&&x<Size-3&&y>2&&y<Size-3,"oracle outside proof camera: "+label);
            var hit=false;for(var dy=-2;dy<=2;dy++)for(var dx=-2;dx<=2;dx++)hit|=Ink(image.GetPixel(x+dx,y+dy));
            if(!hit){var lo=new Vector2Int(Size,Size);var hi=new Vector2Int(-1,-1);var count=0;for(var py=0;py<Size;py++)for(var px=0;px<Size;px++)if(Ink(image.GetPixel(px,py))){count++;lo=Vector2Int.Min(lo,new Vector2Int(px,py));hi=Vector2Int.Max(hi,new Vector2Int(px,py));}throw new InvalidOperationException($"Pose GPU missing source-derived {label} at{point},pixel{x}/{y}; ink{count} bounds{lo}/{hi}");}
        }
        static void View(Camera camera,Vector3[] expected,float margin)
        {
            var lo=expected.Aggregate(Vector3.Min);var hi=expected.Aggregate(Vector3.Max);var center=lo*.5f+hi*.5f;
            camera.transform.position=center+new Vector3(8,6,-10);camera.transform.LookAt(center);camera.orthographicSize=Mathf.Max(.8f,(hi-lo).magnitude*.65f+margin);
        }
        public static int Verify(WorkspacePresenter p,JObject sample,string output)
        {
            var root=new GameObject("Source pose proof camera",typeof(Camera));var camera=root.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.aspect=1;camera.cullingMask=1<<29;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Clear;
            var target=new RenderTexture(Size,Size,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            var image=new Texture2D(Size,Size,TextureFormat.RGBAFloat,false,true);var material=new Material(Shader.Find("RerunXR/Meshes")){enableInstancing=true};var checkedPixels=0;
            try
            {
                var source=p.Session.Scene.Representations.First(e=>PathOf(e)=="/world/mixed"&&e.kind=="mesh");
                var draws=MeshDrawParameters.Read(source.Parameters,source.blob_ids,source.resource_blob_ids);
                var draw=draws.Draws.First(value=>value.Poses!=null);var resource=p.points.Residency.Mesh(draw.BlobId);Require(resource!=null,"raw mesh not uploaded");
                var pose=p.points.PoseResources.Get(draw.Poses.PoseBlobId.Value);Require(pose!=null&&pose.Wire.Count==2,"shared original pose buffer missing");
                var expected=((JArray)sample["raw_meshes"]).Select(v=>Centroid(v["positions"])).ToArray();View(camera,expected,.7f);
                var properties=new MaterialPropertyBlock();RoboticsMeshRenderer.BindDraw(properties,resource,null,RoboticsMeshRenderer.Matrix(draw.Poses.RootFromGeometry),1,false);
                properties.SetInteger("_PoseEnabled",1);properties.SetMatrix("_GeometryFromMesh",RoboticsMeshRenderer.Matrix(draw.GeometryFromMesh));InstancePoseResources.Bind(properties,p.points.PoseResources,pose);
                var commands=new CommandBuffer{name="Production source POSE + immutable MESH"};try{
                    commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Clear);commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));
                    commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,resource.Tile.Indices,pose.Wire.Count,properties);Graphics.ExecuteCommandBuffer(commands);
                }finally{commands.Release();}
                Read(target,image);Save(image,Path.Combine(output,"mesh-last-gpu.png"));for(var i=0;i<expected.Length;i++){Pixel(camera,image,expected[i],"whole-mesh pose"+i);checkedPixels++;}
                Save(image,Path.Combine(output,"mesh-pose-gpu.png"));
                // The same immutable asset mesh has mirrored, sheared and singular
                // nodes. Probe one canonical node's two poses without duplicating it.
                var asset=p.Session.Scene.Representations.First(e=>PathOf(e)=="/world/assets/glb"&&e.kind=="mesh");var assetDraws=MeshDrawParameters.Read(asset.Parameters,asset.blob_ids,asset.resource_blob_ids);
                var oracle=((JArray)sample["assets"]).Where(v=>(string)v["path"]==PathOf(asset)&&(int)v["node_index"]==1).ToArray();
                var node=oracle[0]["node"].Values<double>().ToArray();var placed=assetDraws.Draws.Single(v=>v.GeometryFromMesh!=null&&v.GeometryFromMesh.Zip(node,(a,b)=>Math.Abs(a-b)<1e-6).All(v=>v));
                var assetResource=p.points.Residency.Mesh(placed.BlobId);var assetPose=p.points.PoseResources.Get(placed.Poses.PoseBlobId.Value);Require(assetResource!=null&&assetPose!=null,"asset dependencies not shared/uploaded");
                expected=oracle.Select(v=>Centroid(v["positions"])).ToArray();View(camera,expected,.6f);
                var texture=assetResource.Tile.TextureBlobId==0?null:p.images.Get(assetResource.Tile.TextureBlobId)?.Texture;Require(texture!=null,"authored asset texture missing");
                RoboticsMeshRenderer.BindDraw(properties,assetResource,texture,RoboticsMeshRenderer.Matrix(placed.Poses.RootFromGeometry),1,false);properties.SetInteger("_PoseEnabled",1);properties.SetMatrix("_GeometryFromMesh",RoboticsMeshRenderer.Matrix(placed.GeometryFromMesh));InstancePoseResources.Bind(properties,p.points.PoseResources,assetPose);
                commands=new CommandBuffer{name="Production shared textured asset with reflected/sheared node"};try{commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Clear);commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,assetResource.Tile.Indices,assetPose.Wire.Count,properties);Graphics.ExecuteCommandBuffer(commands);}finally{commands.Release();}
                Read(target,image);Save(image,Path.Combine(output,"mesh-last-gpu.png"));for(var i=0;i<expected.Length;i++){Pixel(camera,image,expected[i],"textured node pose"+i);checkedPixels++;}Save(image,Path.Combine(output,"asset-pose-gpu.png"));
                checkedPixels+=Points(p,sample,camera,target,image,output);
                checkedPixels+=Capsule(p,sample,camera,target,image,output);
                Require(p.points.PoseResources.Capacity==2*1024*1024&&p.points.PoseResources.ResidentBytes<=2*1024*1024,"pose arena not bounded");
                Debug.Log("RERUN_XR_POSE_GPU_PASS shared_mesh_original_affine_poses_texture_points_global_cap pixels="+checkedPixels);return checkedPixels;
            }
            finally{camera.targetTexture=null;target.Release();foreach(var item in new UnityEngine.Object[]{root,target,image,material})UnityEngine.Object.DestroyImmediate(item);}
        }
        static int Points(WorkspacePresenter p,JObject sample,Camera camera,RenderTexture target,Texture2D image,string output)
        {
            var entity=p.Session.Scene.Representations.Single(e=>PathOf(e)=="/world/mixed"&&e.kind=="points");Require(entity.blob_ids.Length==1,"proof requires one canonical source tile");
            var binding=PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids);var pose=p.points.PoseResources.Get(binding.PoseBlobId.Value);Require(p.points.Residency.TryPointSlot(entity.blob_ids[0],out var slot),"point tile missing");
            var positions=((JArray)sample["points"]).SelectMany(v=>v["positions"]).Select(Vector).ToArray();View(camera,positions,.2f);
            using(var slots=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4))using(var wanted=new GraphicsBuffer(GraphicsBuffer.Target.Structured,2,4))using(var total=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4))using(var arguments=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,2,GraphicsBuffer.IndirectDrawArgs.size)){
                var compute=UnityEngine.Object.Instantiate(p.points.lod);var pointMaterial=new Material(Shader.Find("RerunXR/Points")){enableInstancing=true};try{
                    slots.SetData(new[]{slot});var reset=compute.FindKernel("Reset");var count=compute.FindKernel("Count");var final=compute.FindKernel("Finalize");
                    foreach(var kernel in new[]{reset,count,final}){compute.SetBuffer(kernel,"_Arena",p.points.Residency.Arena);compute.SetBuffer(kernel,"_Slots",slots);compute.SetBuffer(kernel,"_Wanted",wanted);compute.SetBuffer(kernel,"_Total",total);compute.SetBuffer(kernel,"_Args",arguments);InstancePoseResources.Bind(compute,kernel,p.points.PoseResources,pose);}
                    compute.SetMatrix("_Scene",RoboticsMeshRenderer.Matrix(binding.RootFromGeometry));compute.SetMatrix("_LeftVP",camera.projectionMatrix*camera.worldToCameraMatrix);compute.SetMatrix("_RightVP",camera.projectionMatrix*camera.worldToCameraMatrix);compute.SetVector("_Camera",camera.transform.position);compute.SetFloat("_Pixels",Size);compute.SetFloat("_TargetPixels",.01f);compute.SetInt("_EyeInstances",1);compute.SetInt("_TileCount",1);compute.SetInt("_Count",2);compute.SetInt("_SlotBase",0);compute.SetInt("_BaseIndex",0);
                    var read=new uint[8];foreach(var cap in new[]{2,1000000}){compute.SetInt("_MaxVisible",cap);compute.Dispatch(reset,1,1,1);compute.Dispatch(count,1,1,1);compute.Dispatch(final,1,1,1);arguments.GetData(read);Require((read[0]+read[4])/6<=cap,"visible cap counted geometry instead of posed copies");if(cap>2)Require(read[0]==18&&read[4]==18&&read[3]==0&&read[7]==1,"indirect arguments lost pose ordinal/source cloud");}
                    var props=new MaterialPropertyBlock();props.SetBuffer("_Arena",p.points.Residency.Arena);props.SetMatrix("_Scene",RoboticsMeshRenderer.Matrix(binding.RootFromGeometry));props.SetFloat("_Opacity",1);props.SetInteger("_EyeInstances",1);InstancePoseResources.Bind(props,p.points.PoseResources,pose);
                    Graphics.RenderPrimitivesIndirect(new RenderParams(pointMaterial){camera=camera,layer=29,matProps=props,worldBounds=new Bounds(new Vector3(10,1,1),Vector3.one*100)},MeshTopology.Triangles,arguments,2);camera.Render();Read(target,image);
                    foreach(var position in positions)Pixel(camera,image,position,"cloud point pose");Save(image,Path.Combine(output,"point-pose-gpu.png"));return positions.Length;
                }finally{UnityEngine.Object.DestroyImmediate(compute);UnityEngine.Object.DestroyImmediate(pointMaterial);}
            }
        }
        public static int VerifySingular(WorkspacePresenter p,JObject sample,string output)
        {
            var entity=p.Session.Scene.Representations.First(e=>PathOf(e)=="/world/assets/glb"&&e.kind=="mesh");
            var expected=sample["assets"].Single(v=>(string)v["path"]=="/world/assets/glb"&&(int)v["node_index"]==2&&(int)v["pose_index"]==1);
            var points=expected["positions"].Select(Vector).ToArray();
            Require(Vector3.Cross(points[1]-points[0],points[2]-points[0]).sqrMagnitude>.001f,"analytical singular recovery did not retain triangle area");
            var display=p.meshes.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);points=points.Select(display.MultiplyPoint3x4).ToArray();
            var root=new GameObject("Singular pose recovery proof",typeof(Camera));var camera=root.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.aspect=1;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Clear;camera.cullingMask=1<<29;View(camera,points,.1f);
            var target=new RenderTexture(Size,Size,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var image=new Texture2D(Size,Size,TextureFormat.RGBAFloat,false,true);
            var previousCamera=p.points.view;var previousLayer=p.meshes.RenderLayer;
            try{
                p.meshes.SetScene(new[]{entity},p.images);p.points.view=camera;p.meshes.RenderLayer=29;
                p.meshes.SendMessage("LateUpdate",SendMessageOptions.RequireReceiver);camera.Render();Read(target,image);
                // The unposed W*node has rank one. W*pose1*node has rank two;
                // this pixel exists only if the production renderer retains it.
                Pixel(camera,image,(points[0]+points[1]+points[2])/3,"rank2 triangle recovered after singular W");Save(image,Path.Combine(output,"singular-pose-recovery-gpu.png"));return 1;
            }finally{p.points.view=previousCamera;p.meshes.RenderLayer=previousLayer;p.meshes.SetScene(p.Session.Scene.Representations,p.images);camera.targetTexture=null;target.Release();foreach(var item in new UnityEngine.Object[]{root,target,image})UnityEngine.Object.DestroyImmediate(item);}
        }
        static int Capsule(WorkspacePresenter p,JObject sample,Camera camera,RenderTexture target,Texture2D image,string output)
        {
            var entity=p.Session.Scene.Representations.First(e=>PathOf(e)=="/world/capsules"&&e.kind=="instances");
            var id=entity.blob_ids.First(value=>new InstanceWire(p.Session.Blobs.Get(value)).CapsuleDimensions);
            var source=sample["capsules"][0];var affine=RoboticsMeshRenderer.Matrix(source["affine"].Values<double>().ToArray());
            var display=p.instances.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);
            var placement=display*affine;var body=placement.MultiplyPoint3x4(new Vector3(0,0,.8f));var cap=placement.MultiplyPoint3x4(new Vector3(0,0,1.12f));
            var center=placement.MultiplyPoint3x4(new Vector3(0,0,.85f));var up=placement.MultiplyVector(Vector3.forward).normalized;
            camera.transform.position=center+placement.MultiplyVector(new Vector3(3,4,0)).normalized*3;camera.transform.LookAt(center,up);
            // Only the far segment/cap is in this frustum. Unit-hemisphere bounds
            // around the origin would incorrectly reject the complete draw.
            camera.orthographicSize=.3f*placement.MultiplyVector(Vector3.forward).magnitude;
            var oldIds=p.instances.Visible.ToArray();var oldLayer=p.instances.RenderLayer;var oldCamera=p.instances.RenderCamera;
            try{
                p.instances.Visible.Clear();p.instances.Visible.Add(id);p.instances.RenderLayer=29;p.instances.RenderCamera=camera;
                p.instances.SendMessage("LateUpdate",SendMessageOptions.RequireReceiver);camera.Render();Read(target,image);
                Pixel(camera,image,body,"independent-radius Capsule body beyond unit bounds");Pixel(camera,image,cap,"Capsule far hemisphere");
                Save(image,Path.Combine(output,"capsule-dimensions-culling-gpu.png"));return 2;
            }finally{p.instances.Visible.Clear();p.instances.Visible.AddRange(oldIds);p.instances.RenderLayer=oldLayer;p.instances.RenderCamera=oldCamera;}
        }
        static void Save(Texture2D source,string path){Directory.CreateDirectory(Path.GetDirectoryName(path));var preview=new Texture2D(Size,Size,TextureFormat.RGBA32,false);try{preview.SetPixels(source.GetPixels());preview.Apply();File.WriteAllBytes(path,preview.EncodeToPNG());}finally{UnityEngine.Object.DestroyImmediate(preview);}}
    }
}
