#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production indirect cloud shader/MPB draw, independent 2x2 calibrated source.</summary>
    public static class DepthCloudRenderingVerification
    {
        public static void VerifyAndExit(){try{Verify();UnityEditor.EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);UnityEditor.EditorApplication.Exit(1);}}
        public static void Verify()
        {
            var cameraRoot=new GameObject("Depth indirect proof camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();
            camera.transform.position=new Vector3(0,0,-2);camera.orthographic=true;camera.orthographicSize=.75f;camera.aspect=1;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.123f,.456f,.789f,1);camera.cullingMask=1<<29;
            var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            var capture=new Texture2D(128,128,TextureFormat.RGBAFloat,false,true);var colors=new Texture2D(5,5,TextureFormat.RGBA32,false,false){filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};for(var y=0;y<5;y++)for(var x=0;x<5;x++)colors.SetPixel(x,y,y<3?(x<3?Color.red:Color.green):(x<3?Color.blue:new Color(1,1,0,1)));colors.Apply();
            var material=new Material(Shader.Find("RerunXR/Depth")){enableInstancing=true};material.SetMatrix("_Scene",Matrix4x4.identity);material.SetFloat("_Opacity",1);
            try
            {
                foreach(var typed in new[]{false,true})
                {
                    var frame=Frame(typed);var tile=new DepthTile(frame);var cache=new BlobCache(4096);cache.Add(tile.Header.BlobId,frame);
                    using(var residency=new GpuResidency(GpuResidency.SlotBytes))using(var arguments=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments|GraphicsBuffer.Target.Raw,1,GraphicsBuffer.IndirectDrawArgs.size))
                    {
                        while(!residency.ApplyDepth(new[]{tile.Header.BlobId},cache,64)){}
                        var entity=new SceneEntity{kind="depth",entity_idx=1,view_id=0,blob_ids=new[]{tile.Header.BlobId},Parameters=JObject.Parse("{\"intrinsics\":[2,2,0.5,0.5],\"root_from_rdf\":[1,0,0,0,1,0,0,0,1,0,0,0],\"bounds_min\":[-0.25,-0.25,1],\"bounds_max\":[0.25,0.25,1],\"depth_range\":[0,2],\"colormap\":1,\"point_fill_ratio\":0.2,\"sample_stride\":1,\"sample_origin\":[0,0],\"source_resolution\":[2,2]}")};
                        if(typed){entity.Parameters["source_resolution"]=new JArray(5,5);entity.Parameters["sample_origin"]=new JArray(1,1);entity.Parameters["sample_stride"]=2;}
                        var cloud=DepthCloudRenderer.Create(entity);var resource=residency.Depth(tile.Header.BlobId);cloud.Projection.Validate(tile);DepthGpu.Bind(cloud.Properties,resource);cloud.Properties.SetInteger("_Samples",4);cloud.Properties.SetTexture("_Color",colors);
                        arguments.SetData(new uint[]{24,1,0,0});
                        var parameters=new RenderParams(material){camera=camera,layer=29,matProps=cloud.Properties,worldBounds=new Bounds(new Vector3(0,0,1),Vector3.one*4),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};
                        for(var registered=0;registered<2;registered++)
                        {
                            cloud.Properties.SetFloat("_Registered",registered);Graphics.RenderPrimitivesIndirect(parameters,MeshTopology.Triangles,arguments);camera.Render();
                            var previous=RenderTexture.active;try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();}finally{RenderTexture.active=previous;}
                            var expected=registered==1?new[]{Color.red,Color.green,Color.blue,new Color(1,1,0,1)}:new[]{Color.gray.linear,Color.gray.linear,Color.gray.linear,Color.gray.linear};var coordinates=typed?new[]{new Vector2Int(43,43),new Vector2Int(107,43),new Vector2Int(43,107),new Vector2Int(107,107)}:new[]{new Vector2Int(43,43),new Vector2Int(85,43),new Vector2Int(43,85),new Vector2Int(85,85)};
                            for(var i=0;i<4;i++){var actual=capture.GetPixel(coordinates[i].x,coordinates[i].y);var wanted=expected[i];Require(Mathf.Abs(actual.r-wanted.r)<.01f&&Mathf.Abs(actual.g-wanted.g)<.01f&&Mathf.Abs(actual.b-wanted.b)<.01f,$"typed={typed} registered={registered} point{i}: expected{wanted} actual{actual}");}
                            var directory=Environment.GetEnvironmentVariable("RERUN_XR_DEVELOPMENT_ROOT");if(directory!=null){var output=Path.Combine(directory,"Builds/rgbd");Directory.CreateDirectory(output);var preview=new Texture2D(128,128,TextureFormat.RGBA32,false);preview.SetPixels(capture.GetPixels());preview.Apply();File.WriteAllBytes(Path.Combine(output,$"depth-indirect-{(typed?"typed":"legacy")}-{registered}.png"),preview.EncodeToPNG());UnityEngine.Object.DestroyImmediate(preview);}
                        }
                    }
                }
                Debug.Log("RERUN_XR_DEPTH_INDIRECT_PIXELS_PASS layouts=legacy,typed points=4 modes=colormap,registered shader=production MPB=true");
            }
            finally{camera.targetTexture=null;target.Release();foreach(var item in new UnityEngine.Object[]{cameraRoot,target,capture,colors,material})UnityEngine.Object.DestroyImmediate(item);}
        }
        static byte[] Frame(bool typed)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(new byte[]{68,80,84,72});writer.Write((ushort)(typed?1:0));writer.Write((ushort)0);writer.Write(typed?992UL:991UL);writer.Write(1u);writer.Write(typed?40u:20u);writer.Write((ushort)2);writer.Write((ushort)2);
                if(typed){writer.Write((byte)2);writer.Write((byte)8);writer.Write((ushort)1);writer.Write(1000.0);}else{writer.Write(1u);writer.Write(1000f);}for(var i=0;i<4;i++)writer.Write((ushort)1000);if(typed)foreach(var source in new uint[]{6,9,21,24})writer.Write(source);return stream.ToArray();
            }
        }
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Depth indirect graphics: "+message);}
    }
}
#endif
