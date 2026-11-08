using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation.Editor
{
    /// <summary>One real production raw buffer, two independent draw MPBs, shear/singular/mirrored placements.</summary>
    public static class MeshDrawVerification
    {
        public static void Verify(string output,string shaderName="RerunXR/Meshes")
        {
            if(!Path.GetFullPath(output).StartsWith("/Volumes/M2_EXT_1/",StringComparison.Ordinal))throw new InvalidOperationException("Mesh capture must stay on external SSD");
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/mesh-draws/golden.json"))));
            var hex=(string)fixture["mesh_frame_hex"];var frame=Enumerable.Range(0,hex.Length/2).Select(i=>Convert.ToByte(hex.Substring(i*2,2),16)).ToArray();
            var tile=new MeshTile(frame);var words=new uint[tile.Header.PayloadLength/4];Buffer.BlockCopy(frame,BinaryHeader.Size,words,0,tile.Header.PayloadLength);
            using var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4);buffer.SetData(words);
            var resource=new GpuResidency.MeshResource{Buffer=buffer,Tile=tile};
            var root=new GameObject("Shared canonical mesh probe",typeof(Camera));var camera=root.GetComponent<Camera>();camera.enabled=false;camera.transform.position=new Vector3(0,0,-3);camera.orthographic=true;camera.orthographicSize=.8f;camera.aspect=128f/96;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.cyan;
            var target=new RenderTexture(128,96,24);target.Create();camera.targetTexture=target;var read=new Texture2D(128,96,TextureFormat.RGBA32,false);var material=new Material(Shader.Find(shaderName)){enableInstancing=true};
            var left=RoboticsMeshRenderer.Matrix(new double[]{.6,0,0,.15,.6,0,0,0,0,-.8,-.3,0});
            var right=RoboticsMeshRenderer.Matrix(new double[]{-.6,0,0,0,.6,0,0,0,1,.8,-.3,0});
            var lp=new MaterialPropertyBlock();var rp=new MaterialPropertyBlock();var previous=RenderTexture.active;
            MeshTile Faces(int face){var data=new byte[frame.Length+20];Buffer.BlockCopy(frame,0,data,0,frame.Length);data[4]=1;Buffer.BlockCopy(BitConverter.GetBytes(tile.Header.PayloadLength+20),0,data,20,4);for(var i=0;i<4;i++)data[frame.Length+12+i]=255;data[frame.Length+16]=(byte)face;return new MeshTile(data);}
            bool[] Render(int face,bool presentationMirrored){
                resource.Tile=face==1?tile:Faces(face);
                var basis=presentationMirrored?Matrix4x4.Scale(new Vector3(1,1,-1)):Matrix4x4.identity;
                RoboticsMeshRenderer.BindDraw(lp,resource,null,basis*left,1,presentationMirrored);RoboticsMeshRenderer.BindDraw(rp,resource,null,basis*right,1,presentationMirrored);
                var commands=new CommandBuffer{name="Production shared canonical mesh placements"};
                try{commands.SetRenderTarget(target);commands.ClearRenderTarget(true,true,Color.cyan);commands.SetViewProjectionMatrices(camera.worldToCameraMatrix,GL.GetGPUProjectionMatrix(camera.projectionMatrix,true));commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,tile.Indices,1,lp);commands.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,tile.Indices,1,rp);Graphics.ExecuteCommandBuffer(commands);}finally{commands.Release();}
                RenderTexture.active=target;read.ReadPixels(new Rect(0,0,128,96),0,0);read.Apply();
                bool Red(Color c)=>c.r>.8f&&c.g<.2f&&c.b<.2f;
                if(!ReferenceEquals(resource.Buffer,buffer))throw new InvalidOperationException("Mesh placement duplicated immutable geometry");
                // Analytical triangle centroids are (-.55,-.1,0) and (.6,-.1,0).
                // The explicit render-texture projection reverses readback Y.
                return new[]{Red(read.GetPixel(31,54)),Red(read.GetPixel(100,54))};
            }
            try{
                var both=Render(1,false);if(!both[0]||!both[1])throw new InvalidOperationException($"Shared mesh per-draw matrices were overwritten or rank2 surface lost: {both[0]}/{both[1]}");
                var center=read.GetPixel(64,54);if(center.r>.2f||center.g<.8f||center.b<.8f)throw new InvalidOperationException("Canonical mesh placement did not leave the center empty");
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllBytes(output,read.EncodeToPNG());
                var front=Render(2,false);var back=Render(3,false);if(front[0]==front[1]||back[0]==back[1]||front[0]==back[0]||front[1]==back[1])throw new InvalidOperationException("Mirrored node winding was canceled by source basis correction");
                var converted=Render(2,true);if(converted[0]==front[0]||converted[1]==front[1])throw new InvalidOperationException("Presentation handedness was not corrected independently of node winding");
                if(shaderName=="RerunXR/MeshesOpaque"){
                    resource.Tile=tile;RoboticsMeshRenderer.BindDraw(lp,resource,null,left,1,false);RoboticsMeshRenderer.BindDraw(rp,resource,null,Matrix4x4.Translate(Vector3.forward*.3f)*left,1,false);lp.SetColor("_MeshFactor",new Color(.25f,1,1,1));
                    camera.cullingMask=1<<29;
                    var nearDraw=new RenderParams(material){camera=camera,layer=29,matProps=lp,worldBounds=new Bounds(Vector3.zero,Vector3.one*4)};
                    var farDraw=new RenderParams(material){camera=camera,layer=29,matProps=rp,worldBounds=new Bounds(Vector3.zero,Vector3.one*4)};
                    Graphics.RenderPrimitives(nearDraw,MeshTopology.Triangles,tile.Indices);Graphics.RenderPrimitives(farDraw,MeshTopology.Triangles,tile.Indices);camera.Render();
                    RenderTexture.active=target;read.ReadPixels(new Rect(0,0,128,96),0,0);read.Apply();var redPixels=read.GetPixels().Where(c=>c.r>.1f&&c.g<.2f&&c.b<.2f).ToArray();if(redPixels.Length<50||redPixels.Max(c=>c.r)>.8f)throw new InvalidOperationException("Opaque mesh did not reject farther geometry: pixels="+redPixels.Length+" max="+(redPixels.Length>0?redPixels.Max(c=>c.r):0));Debug.Log("RERUN_XR_OPAQUE_MESH_DEPTH_PASS near source mesh rejects later farther mesh");
                }
                Debug.Log("PASS production shared canonical MESH buffer, two distinct placements, shear/rank2 surface, node reflection and presentation handedness");
            }finally{RenderTexture.active=previous;camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(read);UnityEngine.Object.DestroyImmediate(material);}
        }
    }
}
