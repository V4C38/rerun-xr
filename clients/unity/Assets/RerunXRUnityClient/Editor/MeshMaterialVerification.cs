using System;
using System.IO;
using System.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation.Editor
{
    /// <summary>Independent UV/straight-alpha renderer probe, using the actual procedural mesh shader.</summary>
    public static class MeshMaterialVerification
    {
        public static void Verify(WorkspacePresenter presenter)
        {
            var source=presenter.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="mesh"&&(string)e.Parameters["entity_path"]=="/world/global_costmap");
            if(source==null||source.blob_ids.Length!=1)throw new InvalidOperationException("Authentic Go2 costmap mesh missing");
            var mesh=presenter.points.Residency.Mesh(source.blob_ids[0]);
            if(mesh==null||mesh.Tile.TextureBlobId==0||(mesh.Tile.OptionalFlags&1)==0)throw new InvalidOperationException("Costmap material/UV dependency missing");
            var image=presenter.images.Get(mesh.Tile.TextureBlobId);
            if(image==null||image.Tile.Width!=265||image.Tile.Height!=184)throw new InvalidOperationException("Recorded costmap shared texture not completely uploaded");
            var frame=image.Tile.Frame;
            if(image.Tile.Format!=ImageTile.Rgba8)throw new InvalidOperationException("Expected recorded raw costmap conversion");
            var previous=RenderTexture.active;var read=new Texture2D(265,184,TextureFormat.RGBA32,false,false);
            try {
                RenderTexture.active=image.Texture;read.ReadPixels(new Rect(0,0,265,184),0,0);read.Apply();
                var gpu=read.GetRawTextureData<byte>();
                for(var pixel=0;pixel<265*184;pixel+=127)for(var channel=0;channel<4;channel++)
                    if(Math.Abs(gpu[pixel*4+channel]-frame[ImageTile.PixelsOffset+pixel*4+channel])>2)throw new InvalidOperationException("Actual costmap source/GPU row or channel mismatch");
                var expected=new[]{0f,1,1,1,1,0,0,0};
                for(var i=0;i<expected.Length;i++)if(BitConverter.ToSingle(mesh.Tile.Frame,BinaryHeader.Size+mesh.Tile.TexcoordsOffset+i*4)!=expected[i])throw new InvalidOperationException("Actual costmap source UV corner mismatch");
            } finally {RenderTexture.active=previous;UnityEngine.Object.DestroyImmediate(read);}
            Debug.Log("PASS authentic Go2 costmap source/GPU pixels, UV orientation, shared IMG dependency and completed uploads");
        }
        public static void Run()
        {
            var output=Environment.GetEnvironmentVariable("RERUN_XR_MESH_CAPTURE")??throw new InvalidOperationException("Set RERUN_XR_MESH_CAPTURE to an external-SSD PNG path");
            if(!Path.GetFullPath(output).StartsWith("/Volumes/M2_EXT_1/",StringComparison.Ordinal))throw new InvalidOperationException("Capture must stay on external SSD");
            Verify(output); Debug.Log("PASS mesh texture UV corners, transparency and material factor");
        }
        public static void Verify(string output)
        {
            var root=new GameObject("Mesh UV probe camera",typeof(Camera));var camera=root.GetComponent<Camera>();
            camera.transform.position=new Vector3(0,0,-3);camera.orthographic=true;camera.orthographicSize=1.2f;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.cyan;camera.cullingMask=1<<30;
            var target=new RenderTexture(128,128,24);target.Create();camera.targetTexture=target;
            var read=new Texture2D(128,128,TextureFormat.RGBA32,false);
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,false){filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
            // Source top-down row zero is uploaded into GPU row zero, exactly as shared IMG uploads.
            texture.SetPixels(new[]{Color.red,new Color(0,1,0,0),Color.blue,Color.yellow});texture.Apply();
            var material=new Material(Shader.Find("RerunXR/Meshes"));material.enableInstancing=true;
            var positions=new[]{-1f,-1f,0,1,-1,0,1,1,0,-1,1,0};
            var words=new uint[37];words[0]=4;words[1]=6;
            uint Bits(float value)=>BitConverter.ToUInt32(BitConverter.GetBytes(value),0);
            for(var i=0;i<12;i++)words[2+i]=Bits(positions[i]);
            for(var i=14;i<18;i++)words[i]=0xffffffff;
            var indices=new uint[]{0,1,2,0,2,3};Array.Copy(indices,0,words,18,6);
            words[24]=5;words[25]=1;words[27]=0xffffffff;words[28]=1;
            MeshTile Tile(int faceMode) {
                words[28]=(uint)faceMode;
                using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
                writer.Write(new byte[]{(byte)'M',(byte)'E',(byte)'S',(byte)'H'});writer.Write((ushort)1);writer.Write((ushort)0);writer.Write(1UL);writer.Write(1U);writer.Write((uint)(words.Length*4));
                foreach(var word in words)writer.Write(word);writer.Flush();return new MeshTile(stream.ToArray());
            }
            var uv=new[]{0f,0,1,0,1,1,0,1};for(var i=0;i<8;i++)words[29+i]=Bits(uv[i]);
            using var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4);buffer.SetData(words);
            material.SetBuffer("_Poses",buffer);material.SetBuffer("_Mesh",buffer);material.SetMatrix("_Scene",Matrix4x4.identity);material.SetFloat("_Opacity",1);
            // Deliberately wrong material defaults: the actual production MPB binding
            // must supply flags, byte offset and face mode to the graphics shader.
            material.SetInteger("_MeshFlags",0);material.SetInteger("_MeshUvOffset",0);material.SetInteger("_MeshFaceMode",3);
            var properties=new MaterialPropertyBlock();RoboticsMeshRenderer.BindMaterial(properties,Tile(1),texture);
            var parameters=new RenderParams(material){camera=camera,layer=30,matProps=properties,worldBounds=new Bounds(Vector3.zero,Vector3.one*4)};
            var previous=RenderTexture.active;
            try {
                Graphics.RenderPrimitives(parameters,MeshTopology.Triangles,6);camera.Render();RenderTexture.active=target;
                read.ReadPixels(new Rect(0,0,128,128),0,0);read.Apply();
                var red=read.GetPixel(32,32);var clear=read.GetPixel(96,32);var blue=read.GetPixel(32,96);var yellow=read.GetPixel(96,96);
                if(red.r<.8f||red.g>.2f||blue.b<.8f||blue.r>.2f||yellow.r<.8f||yellow.g<.8f)throw new InvalidOperationException($"Mesh UV source corners disagree: {red}/{blue}/{yellow}");
                if(clear.r>.2f||clear.g<.8f||clear.b<.8f)throw new InvalidOperationException("Transparent texel occluded background");
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllBytes(output,read.EncodeToPNG());
                properties.SetColor("_MeshFactor",new Color(.25f,1,1,1));
                Graphics.RenderPrimitives(parameters,MeshTopology.Triangles,6);camera.Render();RenderTexture.active=target;
                read.ReadPixels(new Rect(0,0,128,128),0,0);read.Apply();
                var factored=read.GetPixel(32,32);
                if(factored.r<=.1f||factored.r>=.9f||factored.g>.1f)throw new InvalidOperationException("Material color factor was not multiplied in mesh shader");
                var faceHasRed=new bool[2];
                for(var face=2;face<=3;face++) {
                    RoboticsMeshRenderer.BindMaterial(properties,Tile(face),texture);
                    // Isolate each face draw from frame-scoped RenderPrimitives submissions.
                    var commands=new CommandBuffer {name="Production mesh integer face proof"};
                    try {
                        commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Color.cyan);
                        commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));
                        commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,6,1,properties);
                        Graphics.ExecuteCommandBuffer(commands);
                    } finally {commands.Release();}
                    RenderTexture.active=target;read.ReadPixels(new Rect(0,0,128,128),0,0);read.Apply();
                    faceHasRed[face-2]=read.GetPixels().Any(color=>color.r>.8f&&color.g<.2f);
                }
                if(faceHasRed[0]==faceHasRed[1])throw new InvalidOperationException($"Production integer face modes did not select opposite faces: {faceHasRed[0]}/{faceHasRed[1]}");
                Debug.Log("PASS production mesh MPB integer flags, UV byte offset and opposing face modes in graphics draw/readback");
            } finally {
                RenderTexture.active=previous;camera.targetTexture=null;target.Release();
                foreach(var item in new UnityEngine.Object[]{root,target,read,texture,material})UnityEngine.Object.DestroyImmediate(item);
            }
        }
    }
}
