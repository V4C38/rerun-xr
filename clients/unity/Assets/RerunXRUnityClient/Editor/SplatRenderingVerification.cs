#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;
using RerunXR.Client;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Original pinned WGSL vs the actual shared production HLSL EWA,
    /// object-space SH, affine covariance and premultiplied fragment alpha.</summary>
    public static class SplatRenderingVerification
    {
        [StructLayout(LayoutKind.Sequential)] unsafe struct OracleCase { public fixed float Values[152]; }
        [StructLayout(LayoutKind.Sequential)] struct OracleResult { public Vector4 Clip,Color,ConicOffset,OffsetAlpha; }
        [StructLayout(LayoutKind.Sequential)] struct SortedKey { public uint Key,Index; }
        static void Require(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        public static void Run(){try{RerunXR.Spikes.Editor.WalkingSkeletonBuild.Configure();Verify();VerifySortAndGraphics();EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}}

        static byte[] Frame(ulong id,int count,float zmin,float zmax,uint rgba)
        {
            using(var ms=new MemoryStream())using(var w=new BinaryWriter(ms)){
                w.Write(System.Text.Encoding.ASCII.GetBytes("SPLT"));w.Write((ushort)0);w.Write((ushort)0);w.Write(id);w.Write((uint)1);w.Write((uint)(56+count*24));
                w.Write(0f);w.Write(0f);w.Write(Math.Min(zmin,zmax));w.Write(0f);w.Write(0f);w.Write(Math.Max(zmin,zmax));w.Write(0f);w.Write(0f);w.Write(Math.Abs(zmax-zmin)/65535f);w.Write((uint)count);w.Write(0u);w.Write(0f);w.Write(0u);w.Write(0u);
                for(int i=0;i<count;i++){w.Write((ushort)0);w.Write((ushort)0);w.Write((ushort)(count==1?0:(zmin<=zmax?i*65535L/(count-1):65535-i*65535L/(count-1))));w.Write((ushort)0);w.Write(Mathf.FloatToHalf(.2f));w.Write(Mathf.FloatToHalf(.2f));w.Write(Mathf.FloatToHalf(.2f));w.Write((ushort)0);w.Write((3u<<30)|512u|(512u<<10)|(512u<<20));w.Write(rgba);}return ms.ToArray();
            }
        }
        static SplatResidency.Resource Upload(SplatResidency owner,Dictionary<ulong,byte[]> inputs,ulong[] ids)
        {
            string key=SplatResidency.Key(ids);owner.Retain(new[]{key});Require(owner.Stage(ids,id=>inputs.TryGetValue(id,out var frame)?frame:null)!=null,"Resource admission failed");Require(owner.Upload(0,1000)==0,"Zero upload allowance advanced splats");int iterations=0;
            while(owner.Get(key)==null){int bytes=owner.Upload(6*1024*1024,1000);Require(bytes>0&&bytes<=6*1024*1024,"Splat upload did not respect aggregate transfer budget");Require(++iterations<100,"Splat upload starved");}return owner.Get(key);
        }
        static SplatResidency.SortResource Affines(SplatResidency owner,string key,int count,params Matrix4x4[] matrices)
        {
            var sort=owner.AcquireSort(key,count,matrices.Length);Require(sort!=null,"Sort arena admission failed");var values=new SplatResidency.Affine[matrices.Length];for(int i=0;i<values.Length;i++)values[i]=new SplatResidency.Affine{WorldFromObject=matrices[i],ObjectFromWorld=matrices[i].inverse};owner.StageAffines(key,values,1);Require(owner.UploadAffines(0,1000)==0,"Zero affine upload allowance advanced");Require(owner.UploadAffines(1024*1024,1000)==values.Length*128,"Affine transfer accounting mismatch");Require(sort.AffineEpoch==1,"Partial affine epoch published");return sort;
        }
        static GraphicsBuffer Sort(ComputeShader shader,SplatResidency.Resource source,SplatResidency.SortResource arena,Matrix4x4 view)=>SplatRenderer.Sort(shader,shader.FindKernel("Keys"),shader.FindKernel("Histogram"),shader.FindKernel("Prefix"),shader.FindKernel("Scatter"),source,arena,Matrix4x4.identity,view);
        public static void VerifySortAndGraphics()
        {
            VerifyPackedRecords();
            var compute=UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/SplatSort.compute"));Require(compute!=null,"Missing production GPU sort");
            try{
                using(var owner=new SplatResidency()){
                    var inputs=new Dictionary<ulong,byte[]>{{1,Frame(1,1,-3,-3,0x800000ffu)},{2,Frame(2,1,-4,-4,0x80ff0000u)}};
                    var source=Upload(owner,inputs,new ulong[]{1,2});var arena=Affines(owner,"poses",4,Matrix4x4.identity,Matrix4x4.Translate(new Vector3(0,0,-.5f)));var sorted=Sort(compute,source,arena,Matrix4x4.identity);var read=AsyncGPUReadback.Request(sorted);read.WaitForCompletion();Require(!read.hasError,"Cross-tile/pose sort readback failed");var actual=read.GetData<SortedKey>();uint[] expected={3,1,2,0};for(int i=0;i<4;i++)Require(actual[i].Index==expected[i],"Sort failed to interleave tile/pose copies globally");
                    owner.Clear();Require(owner.AllocatedBytes==0&&owner.ResourceCount==0&&owner.SortCount==0,"Splat arena disposal leaked residency");
                }
                using(var owner=new SplatResidency()){
                    var frames=new Dictionary<ulong,byte[]>();var ids=new List<ulong>();int remaining=1000000;ulong id=10;int first=0;
                    while(remaining>0){int count=Math.Min(65536,remaining);ids.Add(id);frames.Add(id,Frame(id,count,-1-first,-first-count,0xff808080u));first+=count;remaining-=count;id++;}
                    var source=Upload(owner,frames,ids.ToArray());Require(source.Count==1000000&&source.Tiles.Length==16,"Million-splat proof did not use sixteen source tile buffers");var arena=Affines(owner,"million",1000000,Matrix4x4.identity);var sorted=Sort(compute,source,arena,Matrix4x4.identity);var read=AsyncGPUReadback.Request(sorted);read.WaitForCompletion();Require(!read.hasError,"Million-splat GPU sort readback failed");var actual=read.GetData<SortedKey>();
                    // Each tile has monotonically descending Z but quantization can
                    // tie adjacent samples. Stable sort preserves source order for ties.
                    uint priorKey=0,priorIndex=0;for(int i=0;i<actual.Length;i++){Require(i==0||actual[i].Key>=priorKey,"Million-splat GPU sort is not globally monotonic");if(i>0&&actual[i].Key==priorKey)Require(actual[i].Index>priorIndex,"GPU radix sort lost stable source ties");priorKey=actual[i].Key;priorIndex=actual[i].Index;}Require(actual[0].Index==999999&&actual[999999].Index==0,"Million-splat far/near extrema mismatch");Require(owner.AllocatedBytes<64L*1024*1024,"Degree0 million-splat residency exceeded bounded arena plan");Debug.Log($"SPLAT_MILLION_GPU_SORT_PASS splats={actual.Length} bytes={owner.AllocatedBytes} upload={owner.TotalUploadBytes}");
                }
                VerifyGraphics(compute);VerifyEpochLifecycle(compute);
            }finally{UnityEngine.Object.DestroyImmediate(compute);}
        }
        static void VerifyPackedRecords()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/splats/splats.json"))));var compute=UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/SplatVerification.compute"));
            try{foreach(var item in (JArray)fixture["cases"]){int degree=item["degree"].Value<int>();string hex=item["payload_hex"].Value<string>();var payload=new byte[hex.Length/2];for(int i=0;i<payload.Length;i++)payload[i]=byte.Parse(hex.Substring(i*2,2),System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture);ulong id=(ulong)(50+degree);byte[] frame;using(var ms=new MemoryStream())using(var writer=new BinaryWriter(ms)){writer.Write(System.Text.Encoding.ASCII.GetBytes("SPLT"));writer.Write((ushort)0);writer.Write((ushort)0);writer.Write(id);writer.Write(1u);writer.Write((uint)payload.Length);writer.Write(payload);frame=ms.ToArray();}
                using(var owner=new SplatResidency())using(var output=new GraphicsBuffer(GraphicsBuffer.Target.Structured,5,16)){var resource=Upload(owner,new Dictionary<ulong,byte[]>{{id,frame}},new[]{id});int kernel=compute.FindKernel("Decode");compute.SetInt("_SplatTileCount",1);compute.SetBuffer(kernel,"_SplatRaw",resource.Raw);compute.SetBuffer(kernel,"_SplatTiles",resource.Directory);compute.SetBuffer(kernel,"_Decoded",output);compute.Dispatch(kernel,1,1,1);var read=AsyncGPUReadback.Request(output);read.WaitForCompletion();Require(!read.hasError,"Packed SPLT GPU readback failed");var actual=read.GetData<Vector4>();Require((actual[0]-new Vector4(1,2,3,.5f)).sqrMagnitude<1e-10f,"Production packed position/half scale decode differs from independent ABI");Require((actual[1]-new Vector4(1,2,(degree+1)*(degree+1)-1,0)).sqrMagnitude<1e-10f,"Packed SH degree/scale decode mismatch");var quaternion=item["quaternion"] is JArray q?new Vector4((float)q[0],(float)q[1],(float)q[2],(float)q[3]):new Vector4(0,0,0,1);Require((actual[2]-quaternion).sqrMagnitude<.00001f,"Independent packed quaternion component/omitted-index mapping mismatch");Require((actual[3]-new Vector4(1,64f/255,0,128f/255)).sqrMagnitude<1e-10f,"Production packed RGBA decode mismatch");float expected=degree>0?.4886025119029199f*.125f:0;if(degree>1)expected+=.6307831305050401f*.375f;if(degree>2)expected+=.7463526651802308f*.75f;Require((actual[4]-new Vector4(expected,-expected*.5f,expected*.25f,0)).sqrMagnitude<1e-8f,"Production compact RGB SH tail order or tile offset differs from independent original basis");}
            }Debug.Log("SPLAT_PACKED_GPU_PASS independent_cases=5");}finally{UnityEngine.Object.DestroyImmediate(compute);}
        }
        static SceneEntity Entity(uint view,ulong blob,float x)
        {
            return new SceneEntity{view_id=view,entity_idx=7,kind="splats",blob_ids=new[]{blob},Parameters=JObject.FromObject(new{source_splats=1,delivered_splats=1,rendered_splats=1,source_degree=0,delivered_degree=0,sample_time=(long)blob,world_from_splats=new[]{new[]{1f,0,0,0,0,1,0,0,0,0,1,0,x,0,0,1}},bounds_min=new[]{x,0f,3f},bounds_max=new[]{x,0f,3f}})};
        }
        static void VerifyEpochLifecycle(ComputeShader compute)
        {
            var root=new GameObject("Splat presentation ownership oracle");var renderer=root.AddComponent<SplatRenderer>();var template=new Material(Shader.Find("RerunXR/Splats"));
            using(var owner=new SplatResidency()){
                try{
                    renderer.material=template;renderer.sorter=compute;renderer.Initialize(owner);var frames=new Dictionary<ulong,byte[]>{{1,Frame(1,1,3,3,0x800000ffu)}};byte[] Lookup(ulong id)=>frames.TryGetValue(id,out var bytes)?bytes:null;
                    renderer.SetScene(new[]{Entity(0,1,10)},1);Require(renderer.RequiredBlobIds.Contains(1UL),"Prearrival epoch was not pinned");renderer.Apply(Lookup,0,1000);Require(renderer.Visible.Count==0,"Zero allowance published incomplete epoch");renderer.Apply(Lookup,4096,1000);Require(renderer.Visible.Count==1&&renderer.Visible[0].Blobs[0]==1,"First source epoch did not publish");
                    renderer.Playing=true;renderer.SetScene(new[]{Entity(0,2,20)},2);renderer.Apply(Lookup,4096,1000);Require(renderer.Visible[0].Blobs[0]==1&&renderer.Visible[0].Parameters.world_from_splats[0][12]==10,"New incomplete epoch replaced old calibration");Require(renderer.RequiredBlobIds.Contains(2UL),"Pending prearrival source was not retained");
                    renderer.SetScene(new[]{Entity(0,3,30)},3);frames[2]=Frame(2,1,3,3,0x8000ff00u);renderer.Apply(Lookup,4096,1000);Require(renderer.Visible[0].Blobs[0]==2&&renderer.Visible[0].Parameters.world_from_splats[0][12]==20,"Continuous source starved or mixed epochs");
                    renderer.CancelUnavailable(3);Require(!renderer.RequiredBlobIds.Contains(3UL)&&renderer.Visible[0].Blobs[0]==2,"Unavailable prearrival epoch stayed pinned or discarded last complete");
                    renderer.Playing=false;renderer.SetScene(new[]{Entity(0,1,10),Entity(1,1,10)},4);renderer.Apply(Lookup,4096,1000);Require(renderer.Visible.Count==2&&owner.ResourceCount==2&&owner.SortCount==2,"Immutable source did not share geometry across independent view sort arenas");
                    renderer.SetScene(Array.Empty<SceneEntity>(),5);Require(renderer.Visible.Count==0&&!renderer.RequiredBlobIds.Any()&&owner.SortCount==0,"Clear retained presentation/sort ownership");renderer.SetScene(new[]{Entity(0,1,10)},6);renderer.Apply(Lookup,4096,1000);Require(renderer.Visible.Count==1&&renderer.Visible[0].Blobs[0]==1,"Reverse replay did not reuse immutable source");renderer.ResetScene();Require(owner.SortCount==0,"Reset leaked sort arenas");owner.Clear();Require(owner.AllocatedBytes==0,"Resource disposal leaked GPU buffers");Debug.Log("SPLAT_EPOCH_LIFECYCLE_PASS prearrival/playback/seek/clear/reverse/sharedviews/disposal");
                }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(template);}
            }
        }
        static void VerifyGraphics(ComputeShader compute)
        {
            var cameraObject=new GameObject("Splat production graphics oracle",typeof(Camera));var camera=cameraObject.GetComponent<Camera>();camera.transform.position=Vector3.zero;camera.fieldOfView=60;camera.aspect=1;camera.nearClipPlane=.1f;camera.farClipPlane=20;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<30;
            var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var image=new Texture2D(128,128,TextureFormat.RGBAFloat,false,true);var material=new Material(Shader.Find("RerunXR/Splats"));var block=new MaterialPropertyBlock();
            try{using(var owner=new SplatResidency()){
                var source=Upload(owner,new Dictionary<ulong,byte[]>{{1,Frame(1,1,3,3,0x800000ffu)},{2,Frame(2,1,4,4,0x80ff0000u)}},new ulong[]{1,2});var arena=Affines(owner,"graphics",2,Matrix4x4.identity);var sorted=Sort(compute,source,arena,camera.worldToCameraMatrix);SplatRenderer.Bind(block,source,arena,sorted,Matrix4x4.identity,1);
                var render=new RenderParams(material){camera=camera,layer=30,worldBounds=new Bounds(new Vector3(0,0,3.5f),Vector3.one*4),matProps=block,shadowCastingMode=ShadowCastingMode.Off};Graphics.RenderPrimitives(render,MeshTopology.Triangles,12);camera.Render();var prior=RenderTexture.active;try{RenderTexture.active=target;image.ReadPixels(new Rect(0,0,128,128),0,0);image.Apply();}finally{RenderTexture.active=prior;}
                var pixel=image.GetPixel(64,64);float a=128f/255;Require(Mathf.Abs(pixel.r-a)<.04f&&Mathf.Abs(pixel.b-a*(1-a))<.04f&&pixel.g<.01f,$"Production premultiplied global tile composition mismatch {pixel}");var opaqueMaterial=new Material(Shader.Find("Universal Render Pipeline/Unlit"));var occluder=GameObject.CreatePrimitive(PrimitiveType.Cube);
                try{opaqueMaterial.SetColor("_BaseColor",Color.green);occluder.layer=30;occluder.transform.position=new Vector3(0,0,2);occluder.transform.localScale=new Vector3(1,1,.01f);occluder.GetComponent<Renderer>().sharedMaterial=opaqueMaterial;Graphics.RenderPrimitives(render,MeshTopology.Triangles,12);camera.Render();var old=RenderTexture.active;try{RenderTexture.active=target;image.ReadPixels(new Rect(0,0,128,128),0,0);image.Apply();}finally{RenderTexture.active=old;}var blocked=image.GetPixel(64,64);Require(blocked.g>.95f&&blocked.r<.02f&&blocked.b<.02f,$"Opaque depth did not terminate splat blending {blocked}");}
                finally{UnityEngine.Object.DestroyImmediate(occluder);UnityEngine.Object.DestroyImmediate(opaqueMaterial);}
                Debug.Log($"SPLAT_PRODUCTION_GRAPHICS_PASS center={pixel} opaque_depth=true");
            }}finally{camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(image);UnityEngine.Object.DestroyImmediate(material);target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(cameraObject);}
        }

        public static unsafe void Verify()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/splats/pinned-projection.json"))));
            var cases=(JArray)fixture["cases"];Require(cases.Count>=130,"Original WGSL corpus is incomplete");
            var input=new OracleCase[cases.Count];var sh=new byte[((cases.Count*90)+3)&~3];
            for(int n=0;n<cases.Count;n++)
            {
                var sample=(JObject)cases[n];int k=0;
                fixed(float* values=input[n].Values)
                {
                    foreach(var matrix in (JArray)sample["matrices"])foreach(var value in (JArray)matrix)values[k++]=value.Value<float>();
                    foreach(var vector in (JArray)sample["vectors"])foreach(var value in (JArray)vector)values[k++]=value.Value<float>();
                    foreach(var vector in (JArray)sample["coefficients"])foreach(var value in (JArray)vector)values[k++]=value.Value<float>();
                }
                Require(k==152,"WGSL case ABI changed");
                var coefficients=(JArray)sample["coefficients"];
                for(int i=0;i<15;i++)for(int c=0;c<3;c++){ushort bits=Mathf.FloatToHalf(coefficients[i][c].Value<float>());int at=n*90+i*6+c*2;sh[at]=(byte)bits;sh[at+1]=(byte)(bits>>8);}
            }
            var words=new uint[sh.Length/4];Buffer.BlockCopy(sh,0,words,0,sh.Length);
            var compute=UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/SplatVerification.compute"));Require(compute!=null,"Missing production projection compute helper");
            using(var source=new GraphicsBuffer(GraphicsBuffer.Target.Structured,cases.Count,608))
            using(var result=new GraphicsBuffer(GraphicsBuffer.Target.Structured,cases.Count,64))
            using(var raw=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4))
            {
                try{
                    source.SetData(input);raw.SetData(words);int kernel=compute.FindKernel("Projection");compute.SetInt("_OracleCount",cases.Count);compute.SetBuffer(kernel,"_OracleCases",source);compute.SetBuffer(kernel,"_OracleResults",result);compute.SetBuffer(kernel,"_SplatRaw",raw);compute.Dispatch(kernel,(cases.Count+63)/64,1,1);
                    var read=AsyncGPUReadback.Request(result);read.WaitForCompletion();Require(!read.hasError,"Production projection readback failed");var actual=read.GetData<OracleResult>();float maxDelta=0;
                    for(int n=0;n<cases.Count;n++)
                    {
                        var value=actual[n];var vectors=new[]{value.Clip,value.Color,value.ConicOffset,value.OffsetAlpha};var names=new[]{"clip","linear_rgba","conic_offset_x","offset_y_alpha"};
                        for(int v=0;v<4;v++)for(int c=0;c<4;c++){
                            float expected=cases[n][names[v]][c].Value<float>(),observed=vectors[v][c];
                            float delta=Mathf.Abs(observed-expected),tolerance=2e-4f*Mathf.Max(1,Mathf.Abs(expected));
                            Require(!float.IsNaN(observed)&&!float.IsInfinity(observed)&&delta<=tolerance,$"Pinned WGSL mismatch case={n} field={names[v]}[{c}] expected={expected:R} actual={observed:R}");maxDelta=Mathf.Max(maxDelta,delta);
                        }
                    }
                    Debug.Log($"SPLAT_PINNED_PROJECTION_PASS cases={cases.Count} max_delta={maxDelta:R}");
                }finally{UnityEngine.Object.DestroyImmediate(compute);}
            }
        }
    }
}
#endif
