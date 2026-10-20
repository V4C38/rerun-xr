#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Presentation.Editor
{
    /// <summary>HLSL float output against independently executed original pinned WGSL Metal compute.</summary>
    public static class DepthPaletteVerification
    {
        public static void Verify()
        {
            var directory=Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/colormaps"));
            var metadata=JObject.Parse(File.ReadAllText(Path.Combine(directory,"pinned-wgsl.json")));
            Require((string)metadata["revision"]=="da3164fcb09437b5b32375460a8626cd3f960ddd","palette source revision");
            var bytes=File.ReadAllBytes(Path.Combine(directory,"pinned-wgsl-f32.bin"));
            using(var hash=SHA256.Create())Require(BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()==(string)metadata["output_sha256"],"independent WGSL oracle hash");
            var inputs=((JArray)metadata["input_t"]).Values<float>().ToArray();Require(bytes.Length==inputs.Length*12*8*4,"oracle layout");
            var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Editor/DepthPaletteVerification.compute");Require(shader!=null,"palette verification compute shader");
            VerifyNormalization(shader,directory);
            using(var source=new ComputeBuffer(inputs.Length,4))using(var output=new ComputeBuffer(inputs.Length*12*2,16))
            {
                source.SetData(inputs);var kernel=shader.FindKernel("Verify");shader.SetInt("_Count",inputs.Length);shader.SetBuffer(kernel,"_Inputs",source);shader.SetBuffer(kernel,"_Outputs",output);shader.Dispatch(kernel,(inputs.Length*12+63)/64,1,1);
                var values=new Vector4[inputs.Length*12*2];output.GetData(values);var maximum=0f;
                for(var map=0;map<12;map++)for(var sample=0;sample<inputs.Length;sample++)for(var space=0;space<2;space++)for(var channel=0;channel<4;channel++)
                {
                    var index=(map*inputs.Length+sample)*2+space;var expected=BitConverter.ToSingle(bytes,(index*4+channel)*4);var actual=values[index][channel];var delta=Math.Abs(actual-expected);maximum=Math.Max(maximum,delta);
                    // Continuous polynomial rounding differs across WGSL/HLSL code generation.
                    // Semantic palette branches and alpha must agree to float precision.
                    var tolerance=map>=9||channel==3?0.000002f:0.0003f;
                    Require(!float.IsNaN(actual)&&!float.IsInfinity(actual)&&delta<=tolerance,$"map{map+1} t={inputs[sample]:R} space={space} channel={channel}: expected{expected:R} actual{actual:R} delta{delta:R}");
                }
                Debug.Log($"RERUN_XR_DEPTH_PALETTES_PASS maps=12 samples={inputs.Length} max_float_delta={maximum:R} oracle=original_WGSL_Metal");
            }
        }
        static void VerifyNormalization(ComputeShader shader,string directory)
        {
            var cases=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(directory,"pinned-normalization.json")))["cases"];
            float Float(JToken value)=>BitConverter.Int32BitsToSingle(unchecked((int)value.Value<uint>()));
            var inputs=cases.Select(value=>new Vector4(Float(value["input_bits"][0]),Float(value["input_bits"][1]),Float(value["input_bits"][2]),Float(value["input_bits"][3]))).ToArray();
            using(var source=new ComputeBuffer(inputs.Length,16))using(var output=new ComputeBuffer(inputs.Length*2,16))
            {
                source.SetData(inputs);var kernel=shader.FindKernel("VerifyNormalization");shader.SetInt("_Count",inputs.Length);shader.SetBuffer(kernel,"_Cases",source);shader.SetBuffer(kernel,"_Outputs",output);shader.Dispatch(kernel,(inputs.Length+63)/64,1,1);var values=new Vector4[inputs.Length*2];output.GetData(values);
                for(var i=0;i<inputs.Length;i++)for(var space=0;space<2;space++)for(var channel=0;channel<4;channel++)
                {
                    var expected=Float(cases[i]["output_bits"][space*4+channel]);var actual=values[i*2+space][channel];
                    var same=float.IsNaN(expected)?float.IsNaN(actual):float.IsInfinity(expected)?actual==expected:Math.Abs(expected-actual)<.0003f;
                    Require(same,$"normalization case{i} vector{space} channel{channel}: expected{expected:R} actual{actual:R}");
                }
                Debug.Log($"RERUN_XR_DEPTH_NORMALIZATION_PASS cases={inputs.Length} equal_descending_nonfinite=original_WGSL_Metal");
            }
        }
        static void Require(bool condition,string text){if(!condition)throw new InvalidOperationException("Depth palettes: "+text);}
    }
}
#endif
