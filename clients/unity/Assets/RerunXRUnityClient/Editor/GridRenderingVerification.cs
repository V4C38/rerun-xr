using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Independent analytic geometry and production graphics shader proofs.
    /// These fixtures supplement the authentic DimOS-derived replay acceptance.</summary>
    public static class GridRenderingVerification
    {
        public static void VerifyAndExit(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void Verify()
        {
            VerifyGridPixels();VerifySharedBricks();
            Debug.Log("RERUN_XR_GRIDS_GPU_PASS grid_rgba_corners=true transparent_hole=true shared_brick_placements=2");
        }
        static string Repository=>Path.GetFullPath(Path.Combine(Application.dataPath,"../../.."));
        static void Require(bool condition,string detail){if(!condition)throw new InvalidOperationException("Grid graphics: "+detail);}
        static Texture2D Read(RenderTexture target)
        {
            var previous=RenderTexture.active;
            try{RenderTexture.active=target;var read=new Texture2D(target.width,target.height,TextureFormat.RGBAFloat,false,true);read.ReadPixels(new Rect(0,0,target.width,target.height),0,0);read.Apply();return read;}
            finally{RenderTexture.active=previous;}
        }
        static void Draw(RenderTexture target,Camera camera,Material material,MaterialPropertyBlock properties,int vertices)
        {
            var commands=new CommandBuffer{name="Production grid graphics proof"};
            try{commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Color.cyan);commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,vertices,1,properties);Graphics.ExecuteCommandBuffer(commands);}
            finally{commands.Release();}
        }
        static GameObject CameraRoot(out Camera camera)
        {
            var root=new GameObject("Grid proof camera",typeof(Camera));camera=root.GetComponent<Camera>();camera.transform.position=new Vector3(0,0,-2);camera.orthographic=true;camera.orthographicSize=.6f;camera.aspect=1;camera.nearClipPlane=.1f;camera.farClipPlane=4;return root;
        }
        static void VerifyGridPixels()
        {
            var root=CameraRoot(out var camera);var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();
            var material=new Material(Shader.Find("RerunXR/GridMap"));var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,false);Texture2D read=null;
            try
            {
                texture.SetPixels(new[]{Color.red,new Color(0,1,0,0),Color.blue,new Color(1,1,0,1)});texture.Apply();
                var p=new MaterialPropertyBlock();p.SetMatrix("_Scene",Matrix4x4.identity);p.SetVector("_P0",new Vector4(-.5f,.5f,0,1));p.SetVector("_P1",new Vector4(.5f,.5f,0,1));p.SetVector("_P2",new Vector4(.5f,-.5f,0,1));p.SetVector("_P3",new Vector4(-.5f,-.5f,0,1));p.SetVector("_UvRect",new Vector4(0,0,1,1));p.SetVector("_TextureSize",new Vector4(2,2,0,0));p.SetTexture("_MainTex",texture);p.SetInteger("_FilterMin",1);p.SetInteger("_FilterMag",1);p.SetFloat("_Opacity",1);p.SetFloat("_DrawOrder",0);
                Draw(target,camera,material,p,6);read=Read(target);
                var actual=new[]{read.GetPixel(32,32),read.GetPixel(96,32),read.GetPixel(32,96),read.GetPixel(96,96)};
                var expected=new[]{Color.red,Color.cyan,Color.blue,new Color(1,1,0,1)};
                for(int i=0;i<4;i++)Require(Mathf.Abs(actual[i].r-expected[i].r)<.02f&&Mathf.Abs(actual[i].g-expected[i].g)<.02f&&Mathf.Abs(actual[i].b-expected[i].b)<.02f,$"source row/alpha quadrant {i}: {actual[i]} expected {expected[i]}");
                // Crop a haloed tile to its right texel: all covered pixels must
                // sample that texel, not stretch the left halo into visible data.
                p.SetVector("_UvRect",new Vector4(.5f,.5f,1,1));Draw(target,camera,material,p,6);UnityEngine.Object.DestroyImmediate(read);read=Read(target);var crop=read.GetPixel(64,64);Require(crop.r>.98f&&crop.g>.98f&&crop.b<.02f,"cropped tile UV includes halo");
            }
            finally{if(read!=null)UnityEngine.Object.DestroyImmediate(read);target.Release();foreach(var o in new UnityEngine.Object[]{root,target,material,texture})UnityEngine.Object.DestroyImmediate(o);}
        }
        static void VerifySharedBricks()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.Combine(Repository,"tests/fixtures/grids/analytic.json")));
            var bytes=Hex((string)fixture["mesh_frame_hex"]);
            var tile=new MeshTile(bytes);var entity=fixture["scene"].ToObject<SceneEntity>();var parameters=VoxelParameters.Read(entity.Parameters);parameters.ValidateReferences(entity.blob_ids);
            // Exercise actual source/view/brick bookkeeping with a tiny shared
            // residency, without invoking the unrelated PNTS allocator or LOD.
            var stateRoot=new GameObject("Bounded brick placement state");stateRoot.SetActive(false);
            var pointOwner=stateRoot.AddComponent<PointRenderer>();var renderer=stateRoot.AddComponent<VoxelBrickRenderer>();
            var property=typeof(PointRenderer).GetProperty("Residency");
            using(var residency=new GpuResidency(GpuResidency.SlotBytes))
            {
                property.SetValue(pointOwner,residency);renderer.points=pointOwner;
                try
                {
                    var cache=new BlobCache(4096);cache.Add(tile.Header.BlobId,bytes);while(!residency.ApplyMeshes(new[]{tile.Header.BlobId},cache,64)){}
                    var resource=residency.Mesh(tile.Header.BlobId);var peer=fixture["scene"].ToObject<SceneEntity>();peer.view_id=1;
                    renderer.SetScene(new[]{entity,peer},1);renderer.ApplyResources();
                    Require(renderer.PresentationCount==4&&renderer.BlobIds.Count()==1,"shared source/view placements were deduplicated");
                    renderer.SetScene(Array.Empty<SceneEntity>(),2);renderer.ApplyResources();Require(renderer.PresentationCount==0,"cleared brick draws survive");
                    renderer.SetScene(new[]{entity},3);renderer.ApplyResources();Require(renderer.PresentationCount==2&&ReferenceEquals(resource,residency.Mesh(tile.Header.BlobId)),"reverse seek duplicated/disposed shared mesh");
                }
                finally{property.SetValue(pointOwner,null);UnityEngine.Object.DestroyImmediate(stateRoot);}
            }
            var root=CameraRoot(out var camera);camera.orthographicSize=.06f;
            var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();var material=new Material(Shader.Find("RerunXR/Voxels"));
            using(var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,tile.Header.PayloadLength/4,4))
            {
                var words=new uint[tile.Header.PayloadLength/4];Buffer.BlockCopy(bytes,BinaryHeader.Size,words,0,tile.Header.PayloadLength);buffer.SetData(words);
                try
                {
                    foreach(var brick in parameters.Bricks)
                    {
                        var matrix=VoxelBrickRenderer.Matrix(parameters.RootFromGrid)*Matrix4x4.Scale(new Vector3(.02f,.02f,.02f))*Matrix4x4.Translate(new Vector3(brick.Coordinate[0]*32,0,0));
                        var bounds=VoxelBrickRenderer.BoundsFor(tile,matrix);var expected=fixture["expected_root_bounds"][brick.Coordinate[0]];
                        Require(Vector3.Distance(bounds.min,new Vector3((float)expected[0][0],(float)expected[0][1],(float)expected[0][2]))<1e-5f,"brick instance minimum bounds");
                        Require(Vector3.Distance(bounds.max,new Vector3((float)expected[1][0],(float)expected[1][1],(float)expected[1][2]))<1e-5f,"brick instance maximum bounds");
                        // Both placements use the same immutable GPU buffer. Center
                        // the camera on each actual transformed cell independently.
                        camera.transform.position=new Vector3(bounds.center.x,bounds.center.y,-2);
                        var p=new MaterialPropertyBlock();p.SetBuffer("_Mesh",buffer);p.SetMatrix("_Scene",matrix);p.SetFloat("_Opacity",1);
                        Draw(target,camera,material,p,tile.Indices);var read=Read(target);try{var color=read.GetPixel(64,64);Require(color.r>.98f&&color.b>.98f&&color.g<.02f,$"shared brick disappeared/culled at {brick.Coordinate[0]}: {color}");}finally{UnityEngine.Object.DestroyImmediate(read);}
                    }
                }
                finally{target.Release();foreach(var o in new UnityEngine.Object[]{root,target,material})UnityEngine.Object.DestroyImmediate(o);}
            }
        }
        static byte[] Hex(string text){var bytes=new byte[text.Length/2];for(int i=0;i<bytes.Length;i++)bytes[i]=Convert.ToByte(text.Substring(i*2,2),16);return bytes;}
    }
}
