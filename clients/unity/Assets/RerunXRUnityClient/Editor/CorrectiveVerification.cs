using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class CorrectiveVerification
    {
        const string Active="rerunxr.corrective.active";
        static int phase, frames, cycles, baselineMeshes, baselineTextures, disposalFrame;
        static ImagePanelRenderer images;
        static BlobCache cache;
        static ulong valid;
        static int stressUploaded;
        static bool stressBudgetChecked;
        static double stressMaxApply;
        static readonly JObject results=new JObject();
        static CorrectiveVerification() { EditorApplication.update+=Tick; }
        static void Require(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
        public static void Run()
        {
            Directory.CreateDirectory(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"));
            WalkingSkeletonBuild.Configure();
            SessionState.SetBool(Active,true); EditorApplication.isPlaying=true;
        }
        static int Meshes() => Resources.FindObjectsOfTypeAll<Mesh>().Count(m=>m.name=="Calibrated image layer");
        static int Textures() => Resources.FindObjectsOfTypeAll<RenderTexture>().Count(t=>t.name=="Rerun IMG");
        static byte[] Hex(string value) => Enumerable.Range(0,value.Length/2).Select(i=>Convert.ToByte(value.Substring(i*2,2),16)).ToArray();
        static byte[] Frame(ulong id,int format,byte[] payload)
        {
            using var stream=new MemoryStream(); using var writer=new BinaryWriter(stream);
            writer.Write(new byte[]{73,77,71,32}); writer.Write((ushort)0); writer.Write((ushort)0);
            writer.Write(id); writer.Write((uint)900); writer.Write((uint)(8+payload.Length));
            writer.Write((ushort)2); writer.Write((ushort)2); writer.Write((byte)format); writer.Write((byte)1); writer.Write((ushort)0); writer.Write(payload);
            return stream.ToArray();
        }
        static void Tick()
        {
            if(!SessionState.GetBool(Active,false) || !EditorApplication.isPlaying) return;
            try
            {
                if(++frames<10) return;
                if(phase==0)
                {
                    images=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>().images;
                    images.enabled=false; images.applyMilliseconds=100;
                    baselineMeshes=Meshes(); baselineTextures=Textures();
                    cache=new BlobCache(1024*1024);
                    cache.Add(555,Frame(555,2,new byte[]{137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,2,0,0,0,2}));
                    var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/encoded-images.json"))));
                    var png=Hex((string)fixture["png_frame_hex"]);
                    valid=new ImageTile(png).Header.BlobId; cache.Add(valid,png);
                    var jpeg=Hex((string)fixture["jpeg_frame_hex"]).Skip(32).ToArray();
                    cache.Add(556,Frame(556,1,jpeg.Take(jpeg.Length-20).ToArray()));
                    for(var i=0;i<10;i++) images.Apply(new[]{valid,555UL,556UL},cache,0);
                    Require(images.LastUploadBytes==0 && images.ResidentPixels==0 && Textures()==baselineTextures,"Zero allowance allocated a GPU texture");
                    cache.Add(557,Frame(557,4,Enumerable.Repeat((byte)255,16).ToArray()));
                    images.applyMilliseconds=0;
                    Require(images.Apply(new[]{557UL},cache,1024) && images.LastUploadBytes==16,"Admitted image made no progress after bookkeeping exhausted its time slice");
                    images.ResetScene();
                    images.applyMilliseconds=100;
                    phase=1; frames=0; return;
                }
                if(phase==1)
                {
                    if(!images.Apply(new[]{valid,555UL,556UL},cache,1024)) {Require(frames<600,"Mixed image scene did not settle");return;}
                    Require(images.Get(valid)!=null && images.Failure(555)!=null && images.Failure(556)!=null,"Mixed valid/invalid image result incorrect");
                    for(var i=0;i<10;i++) Require(images.Apply(new[]{555UL,556UL},cache,1024),"Failed blob retried");
                    Require(images.ResidentPixels==4 && images.DecodedStagingBytes==0 && images.StagingBytes<=ImageDecodeQueue.ByteLimit,"Failed decode leaked residency/staging");
                    var broken=new SceneEntity{entity_idx=901,kind="image",blob_ids=new[]{555UL},Parameters=JObject.Parse("{\"entity_path\":\"/broken/png\"}")};
                    Require(images.Diagnostics(new[]{broken}).Single().Contains("/broken/png"),"Failure diagnostic lost entity path");
                    Require(images.State(valid)==ImageDecodeQueue.Phase.Ready && images.State(555)==ImageDecodeQueue.Phase.Failed,"Ready and failed state confused");
                    results["mixed_valid_invalid_settled"]=true;
                    results["decode_ms"]=images.LastDecodeMilliseconds;
                    results["apply_ms"]=images.LastApplyMilliseconds;
                    Coverage();
                    var stress=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/image-decoder-stress.json"))));
                    cache.Add(558,Hex((string)stress["frame_hex"]));
                    images.Apply(new[]{558UL},cache,0);
                    phase=4; frames=0; return;
                }
                if(phase==4)
                {
                    images.Apply(new[]{558UL},cache,0);
                    Require(images.LastUploadBytes==0,"Zero budget uploaded a maximum-size image");
                    if(images.State(558)!=ImageDecodeQueue.Phase.Uploading) {Require(frames<600,"Maximum image did not decode");return;}
                    if(!stressBudgetChecked) { Require(images.ResidentPixels==4,"Zero budget allocated maximum image texture"); stressBudgetChecked=true; }
                    images.applyMilliseconds=1;
                    var complete=images.Apply(new[]{558UL},cache,32*1024);
                    Require(images.LastUploadBytes<=32*1024 && images.StagingBytes<=ImageDecodeQueue.ByteLimit && images.WaitingDecodes<=2,"Maximum-image scheduling bound violated");
                    stressUploaded+=images.LastUploadBytes; stressMaxApply=Math.Max(stressMaxApply,images.LastApplyMilliseconds);
                    if(!complete) {Require(frames<2000,"Maximum image did not upload");return;}
                    Require(stressUploaded==1280*720*4 && images.DecodedStagingBytes==0 && images.StagingBytes<=ImageDecodeQueue.ByteLimit && images.Get(558).Decoded==null,"Maximum image staging not released");
                    results["maximum_image_uploaded_bytes"]=stressUploaded; results["maximum_image_peak_apply_ms"]=stressMaxApply;
                    images.ResetScene(); images.applyMilliseconds=100; phase=2;frames=0;return;
                }
                if(phase==2)
                {
                    if(!images.Apply(new[]{valid},cache,1024)) return;
                    var entity=new SceneEntity{entity_idx=900,kind="image",blob_ids=new[]{valid},Parameters=JObject.Parse("{\"entity_path\":\"audit\",\"source_resolution\":[2,2],\"opacity\":1,\"image_plane\":[[0,0,1],[1,0,1],[1,1,1],[0,1,1]]}")};
                    images.motion.requested=true;images.motion.ContentReady=true;
                    images.SetScene(new[]{entity},cycles*2); images.SendMessage("LateUpdate");
                    Require(Meshes()==baselineMeshes+1,"Plane mesh missing");
                    images.SetScene(Array.Empty<SceneEntity>(),cycles*2+1); images.ResetScene();
                    disposalFrame=Time.frameCount; phase=3; frames=0; return;
                }
                if(Time.frameCount < disposalFrame+5) return;
                Require(Meshes()==baselineMeshes && Textures()==baselineTextures,$"Native resources did not return to baseline: meshes {Meshes()}/{baselineMeshes}, textures {Textures()}/{baselineTextures}");
                if(++cycles<5) {phase=2;frames=0;return;}
                results["resource_cycles"]=cycles; results["native_meshes_delta"]=Meshes()-baselineMeshes; results["native_textures_delta"]=Textures()-baselineTextures;
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"corrective-unity.json"),results.ToString());
                Debug.Log("PASS: corrective image failure, budget, coverage and native resource regressions " + results);
                SessionState.SetBool(Active,false); EditorApplication.Exit(0);
            }
            catch(Exception error) {SessionState.SetBool(Active,false);Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Coverage()
        {
            var root=new GameObject("Coverage camera"); var camera=root.AddComponent<Camera>();
            camera.orthographic=true; camera.orthographicSize=1; camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.black;
            camera.cullingMask=1<<29; camera.nearClipPlane=.1f; camera.farClipPlane=10; camera.allowMSAA=true;
            var shader=Shader.Find("RerunXR/ImagePlane");
            var back=GameObject.CreatePrimitive(PrimitiveType.Quad); back.layer=29; back.transform.position=new Vector3(0,0,2);
            var front=GameObject.CreatePrimitive(PrimitiveType.Quad); front.layer=29; front.transform.position=new Vector3(0,0,1);
            var green=new Texture2D(1,1,TextureFormat.RGBA32,false); green.SetPixel(0,0,Color.green); green.Apply();
            var red=new Texture2D(1,1,TextureFormat.RGBA32,false); red.SetPixel(0,0,Color.red); red.Apply();
            var bm=new Material(shader); bm.SetTexture("_MainTex",green); bm.SetFloat("_Opacity",1); back.GetComponent<MeshRenderer>().sharedMaterial=bm;
            var fm=new Material(shader); fm.SetTexture("_MainTex",red); front.GetComponent<MeshRenderer>().sharedMaterial=fm;
            var target=new RenderTexture(64,64,24){antiAliasing=4}; camera.targetTexture=target;
            var read=new Texture2D(64,64,TextureFormat.RGBA32,false);
            Action draw = () => {};
            Color Pixel(float alpha,float opacity)
            {
                red.SetPixel(0,0,new Color(1,0,0,alpha)); red.Apply(); fm.SetFloat("_Opacity",opacity);
                draw(); camera.Render(); RenderTexture.active=target; read.ReadPixels(new Rect(0,0,64,64),0,0); read.Apply(); return read.GetPixel(32,32);
            }
            try
            {
                var zero=Pixel(0,1); var fadeZero=Pixel(1,0); var full=Pixel(1,1); var partial=Pixel(.5f,1); var fade=Pixel(1,.5f);
                Require(zero.g>.95f && fadeZero.g>.95f,"Zero image/workspace coverage occluded geometry");
                Require(full.r>.95f && full.g<.05f,"Full coverage failed depth test");
                Require(partial.r>.1f && partial.g>.1f && fade.r>.1f && fade.g>.1f,"MSAA4 partial/fade coverage occluded all geometry");
                back.SetActive(false);
                // Exercise the actual procedural geometry shaders behind the image plane.
                uint Bits(float value) => BitConverter.ToUInt32(BitConverter.GetBytes(value),0);
                foreach(var kind in new[]{"Points","Meshes","Depth"})
                {
                    var geometry=new Material(Shader.Find("RerunXR/"+kind)); geometry.enableInstancing=true;
                    geometry.SetMatrix("_Scene",Matrix4x4.identity); geometry.SetFloat("_Opacity",1);
                    uint[] words;
                    if(kind=="Points")
                    {
                        words=new uint[196656/4]; words[2]=words[5]=Bits(2); words[9]=1; words[10]=1; words[11]=Bits(.5f); words[14]=0xff00ff00;
                    }
                    else if(kind=="Meshes")
                    {
                        words=new uint[24]; words[0]=4; words[1]=6;
                        var positions=new float[]{-.5f,-.5f,2,.5f,-.5f,2,.5f,.5f,2,-.5f,.5f,2};
                        for(var j=0;j<12;j++) words[2+j]=Bits(positions[j]);
                        for(var j=14;j<18;j++) words[j]=0xff00ff00;
                        var indices=new uint[]{0,1,2,0,2,3}; Array.Copy(indices,0,words,18,6);
                    }
                    else
                    {
                        words=new uint[]{0x10001,2,Bits(1000),2000};
                        geometry.SetMatrix("_CameraToRoot",Matrix4x4.identity);
                        geometry.SetVector("_Intrinsics",new Vector4(1,1,0,0)); geometry.SetFloat("_Fill",.25f);
                        geometry.SetInteger("_Samples",1); geometry.SetFloat("_Registered",1); geometry.SetTexture("_Color",green);
                        geometry.SetInteger("_DepthFormat",1); geometry.SetInteger("_DepthDataType",8); geometry.SetInteger("_DepthValuesOffset",12); geometry.SetInteger("_DepthIndicesOffset",-1); geometry.SetInteger("_ScalarExponent",0); geometry.SetFloat("_DepthMeter",1000);
                        geometry.SetVector("_SourceSize",new Vector4(1,1,0,0)); geometry.SetVector("_Sample",new Vector4(0,0,1,0));
                        geometry.SetVector("_DepthRange",new Vector4(0,4,0,0));
                    }
                    using var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4); buffer.SetData(words);
                    using var args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,1,16); args.SetData(new uint[]{6,1,0,0});
                    geometry.SetBuffer(kind=="Points"?"_Arena":kind=="Meshes"?"_Mesh":"_Depth",buffer);
                    var parameters=new RenderParams(geometry){camera=camera,layer=29,worldBounds=new Bounds(new Vector3(0,0,2),Vector3.one*4)};
                    draw=()=> { if(kind=="Meshes") Graphics.RenderPrimitives(parameters,MeshTopology.Triangles,6); else Graphics.RenderPrimitivesIndirect(parameters,MeshTopology.Triangles,args); };
                    var clear=Pixel(0,1); var solid=Pixel(1,1); var half=Pixel(.5f,1); var faded=Pixel(1,.5f);
                    Require(clear.g>.9f && solid.g<.05f && half.g>.1f && faded.g>.1f,"Image coverage failed over "+kind);
                    results["msaa4_"+kind+"_partial_green"]=half.g;
                    UnityEngine.Object.Destroy(geometry);
                }
                draw=()=>{};
                results["msaa4_zero_green"]=zero.g; results["msaa4_partial_green"]=partial.g; results["msaa4_fade_green"]=fade.g;
            }
            finally
            {
                RenderTexture.active=null; camera.targetTexture=null; target.Release();
                foreach(var item in new UnityEngine.Object[]{target,read,root,front,back,green,red,bm,fm}) UnityEngine.Object.Destroy(item);
            }
        }
    }
}
