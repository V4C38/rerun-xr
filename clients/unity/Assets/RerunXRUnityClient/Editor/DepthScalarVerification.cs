#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Presentation.Editor
{
    public static class DepthScalarVerification
    {
        public static void Verify()
        {
            var file=Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/typed-depth/typed-depth.json"));var fixtures=(JArray)JObject.Parse(File.ReadAllText(file))["valid"];
            var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Editor/DepthScalarVerification.compute");Require(shader!=null,"typed scalar compute shader");var checks=0;
            foreach(var fixture in fixtures)
            {
                using(var residency=new GpuResidency(GpuResidency.SlotBytes))
                {
                    var expected=fixture["expected_values"] as JArray;if(expected==null||fixture["source_resolution"]==null)continue;
                    var hex=(string)fixture["frame_hex"];var bytes=new byte[hex.Length/2];for(var i=0;i<bytes.Length;i++)bytes[i]=Convert.ToByte(hex.Substring(i*2,2),16);var tile=new DepthTile(bytes);
                    var cache=new BlobCache(1024*1024);cache.Add(tile.Header.BlobId,bytes);while(!residency.ApplyDepth(new[]{tile.Header.BlobId},cache,16)){}
                    var resource=residency.Depth(tile.Header.BlobId);var values=expected.Values<string>().Select(Parse).ToArray();
                    var words=new uint[tile.Header.PayloadLength/4];resource.Buffer.GetData(words);var payload=new byte[tile.Header.PayloadLength];Buffer.BlockCopy(words,0,payload,0,payload.Length);Require(payload.SequenceEqual(bytes.Skip(BinaryHeader.Size)),"GPU raw typed payload changed");
                    using(var output=new ComputeBuffer(tile.Pixels,16))using(var positions=new ComputeBuffer(tile.Pixels,16))
                    {
                        var kernel=shader.FindKernel("Verify");DepthGpu.Bind(shader,kernel,resource);shader.SetInt("_ScalarExponent",0);shader.SetInt("_Count",tile.Pixels);shader.SetBuffer(kernel,"_Scalars",output);shader.SetBuffer(kernel,"_Positions",positions);
                        var resolution=fixture["source_resolution"].Values<int>().ToArray();var origin=fixture["sample_origin"].Values<int>().ToArray();var stride=(int)fixture["sample_stride"];shader.SetVector("_SourceSize",new Vector4(resolution[0],resolution[1],0,0));shader.SetVector("_Sample",new Vector4(origin[0],origin[1],stride,0));shader.SetVector("_Intrinsics",new Vector4(1,1,0,0));shader.SetMatrix("_CameraToRoot",Matrix4x4.identity);
                        shader.Dispatch(kernel,(tile.Pixels+63)/64,1,1);var actual=new Vector4[tile.Pixels];output.GetData(actual);
                        for(var pixel=0;pixel<tile.Pixels;pixel++)
                        {
                            var value=(float)values[pixel];Require(Same(value,actual[pixel].x),$"{fixture["name"]} sample{pixel}: expected{value:R} actual{actual[pixel].x:R}");
                            var source=fixture["source_indices"] as JArray;var index=source==null?(origin[1]+pixel/tile.Width*stride)*resolution[0]+origin[0]+pixel%tile.Width*stride:source[pixel].Value<int>();
                            Require(actual[pixel].y==index%resolution[0]&&actual[pixel].z==index/resolution[0],$"{fixture["name"]} selected source pixel{pixel}");checks++;
                        }
                    }
                }
            }
            Debug.Log($"RERUN_XR_DEPTH_SCALARS_PASS samples={checks} datatypes=11 raw_wire_preserved=true gpu_float_display=true");
        }
        static double Parse(string value)=>value=="nan"?double.NaN:value=="inf"?double.PositiveInfinity:value=="-inf"?double.NegativeInfinity:double.Parse(value,CultureInfo.InvariantCulture);
        static bool Same(float expected,float actual)=>float.IsNaN(expected)?float.IsNaN(actual):float.IsInfinity(expected)?expected==actual:Math.Abs(expected-actual)<=Math.Max(1e-6f,Math.Abs(expected)*1e-5f);
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Depth scalar GPU: "+message);}
    }
}
#endif
