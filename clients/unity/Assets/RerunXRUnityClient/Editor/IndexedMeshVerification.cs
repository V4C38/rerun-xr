using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Spikes.Editor
{
    public static class IndexedMeshVerification
    {
        static byte[] Frame()
        {
            using var memory=new MemoryStream();using(var w=new BinaryWriter(memory,System.Text.Encoding.UTF8,true)){
                w.Write(System.Text.Encoding.ASCII.GetBytes("MESH"));w.Write((ushort)0);w.Write((ushort)0);w.Write(1ul);w.Write(1u);w.Write(96);
                w.Write(4u);w.Write(6u);
                foreach(float f in new[]{-.35f,-.35f,2f,.35f,-.35f,2f,.35f,.35f,2f,-.35f,.35f,2f})w.Write(f);
                foreach(uint color in new[]{0xff0000ffu,0xff00ff00u,0xffff0000u,0xffffffffu})w.Write(color);
                foreach(uint index in new[]{0u,1u,2u,0u,2u,3u})w.Write(index);
            }return memory.ToArray();
        }
        public static void Run()
        {
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"indexed-mesh");Directory.CreateDirectory(output);
            try{
                using var residency=new GpuResidency(GpuResidency.SlotBytes);
                var cache=new BlobCache(4096);cache.Add(1,Frame());while(!residency.ApplyMeshes(new[]{1ul},cache,65536)){}
                var resource=residency.Mesh(1);
                if((resource.Buffer.target&GraphicsBuffer.Target.Index)==0)throw new InvalidOperationException("Mesh GPU buffer is not index-capable");
                var cameraRoot=new GameObject("Indexed source geometry verification camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=.5f;camera.aspect=1;camera.nearClipPlane=.05f;camera.farClipPlane=10;camera.allowMSAA=false;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
                var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var pixels=new Texture2D(128,128,TextureFormat.RGBA32,false,true);int comparisons=0;
                foreach(bool opaque in new[]{true,false})foreach(bool mirrored in new[]{false,true}){
                    var material=new Material(opaque?Resources.Load<Shader>("MeshesOpaque"):Shader.Find("RerunXR/Meshes"));var block=new MaterialPropertyBlock();var scene=Matrix4x4.Scale(new Vector3(mirrored?-1:1,1,1));byte[] original=null;
                    for(int indexed=0;indexed<2;indexed++){
                        RoboticsMeshRenderer.BindDraw(block,resource,null,scene,opaque?1:.6f,mirrored);
                        var parameters=new RenderParams(material){camera=camera,layer=29,matProps=block,worldBounds=new Bounds(new Vector3(0,0,2),Vector3.one*2),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};
                        if(indexed==0)Graphics.RenderPrimitives(parameters,MeshTopology.Triangles,resource.Tile.Indices);
                        else RoboticsMeshRenderer.DrawIndexed(parameters,resource);
                        camera.Render();var prior=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,128,128),0,0);pixels.Apply();RenderTexture.active=prior;
                        var bytes=pixels.GetRawTextureData<byte>().ToArray();File.WriteAllBytes(Path.Combine(output,(opaque?"opaque":"alpha")+(mirrored?"-reflected":"")+(indexed==0?"-legacy":"-indexed")+".png"),pixels.EncodeToPNG());
                        if(indexed==0){original=bytes;if(bytes.Where((value,index)=>index%4!=3&&value>10).Count()<100)throw new InvalidOperationException("Reference mesh did not render");}
                        else{if(!original.SequenceEqual(bytes))throw new InvalidOperationException("Indexed draw changed original mesh pixels");comparisons++;}
                    }
                    UnityEngine.Object.DestroyImmediate(material);
                }
                camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(cameraRoot);
                File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="passed",["byte_exact_comparisons"]=comparisons,["original_vertex_indices_and_triangles"]=true,["opaque_alpha_and_reflection"]=true,["hardware_verified"]=false}.ToString());EditorApplication.Exit(0);
            }catch(Exception error){File.WriteAllText(Path.Combine(output,"verification.json"),new JObject{["result"]="failed",["error"]=error.ToString()}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
