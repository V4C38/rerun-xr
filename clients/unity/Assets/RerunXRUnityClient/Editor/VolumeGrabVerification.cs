#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
namespace RerunXR.Spikes.Editor
{
    public static class VolumeGrabVerification
    {
        public static void Run(){int code=0;try{Check();}catch(Exception error){Debug.LogException(error);code=1;}EditorApplication.Exit(code);}
        public static void Check()
        {
            var shader=UnityEngine.Object.Instantiate(Resources.Load<ComputeShader>("VolumeGrab"));
            var density=new Texture3D(16,16,16,TextureFormat.RFloat,false){filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            var values=new float[4096];Array.Fill(values,1f);density.SetPixelData(values,0);density.Apply();
            using var result=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,16);
            try{
                int kernel=shader.FindKernel("Grab");shader.SetTexture(kernel,"_Density",density);shader.SetBuffer(kernel,"_Hit",result);
                shader.SetMatrix("_WorldFromVolume",Matrix4x4.identity);shader.SetMatrix("_VolumeFromWorld",Matrix4x4.identity);
                shader.SetVector("_RayOrigin",new Vector4(.5f,.5f,-1,0));shader.SetVector("_RayDirection",new Vector4(0,0,1,0));
                shader.SetVector("_Dimensions",new Vector4(16,16,16,0));shader.SetVector("_Range",new Vector4(0,1,0,0));
                shader.SetFloat("_Gamma",1);shader.SetFloat("_OpticalDensity",100);shader.SetFloat("_Opacity",1);shader.SetInt("_Colormap",1);shader.SetInt("_MaximumSteps",128);
                shader.SetFloat("_VisibleHeightFraction",1);shader.SetVector("_VolumeHeightPlane",new Vector4(0,1,0,0));shader.SetFloat("_MaximumDistance",10);
                shader.SetVector("_WorkspaceCircleAxis",Vector4.zero);shader.SetInt("_VolumeSourceCutMask",0);
                Vector4 Hit(){shader.Dispatch(kernel,1,1,1);var read=AsyncGPUReadback.Request(result);read.WaitForCompletion();Need(!read.hasError,"GPU readback failed");return read.GetData<Vector4>()[0];}
                var hit=Hit();Need(hit.w==1&&Mathf.Abs(hit.z-.03125f)<.0001f,"opaque volume hit must be first density midpoint, not bounding box face");
                shader.SetFloat("_MaximumDistance",.9f);Need(Hit().w==0,"foreground bound did not occlude density");shader.SetFloat("_MaximumDistance",10);
                shader.SetInt("_VolumeSourceCutMask",1);shader.SetVector("_VolumeSourceCut0",new Vector4(0,0,-1,.5f));Need(Mathf.Abs(Hit().z-.53125f)<.0001f,"source cut not applied in texture coordinates");shader.SetInt("_VolumeSourceCutMask",0);
                // Leave the nonzero plane bound: disabling its mask must prevent inout interval mutation.
                var disabledCut=Hit();Need(disabledCut.w==1&&Mathf.Abs(disabledCut.z-.03125f)<.0001f,"disabled source-cut mask still changed first surface: "+disabledCut.ToString("F7"));
                shader.SetFloat("_VisibleHeightFraction",.4f);Need(Hit().w==0,"height-clipped volume admitted grab");shader.SetFloat("_VisibleHeightFraction",1);
                shader.SetVector("_WorkspaceCircle",new Vector4(4,0,0,.01f));shader.SetVector("_WorkspaceCircleAxis",new Vector4(0,1,0,1));Need(Hit().w==0,"outside circle admitted grab");shader.SetVector("_WorkspaceCircleAxis",Vector4.zero);
                shader.SetFloat("_OpticalDensity",0);Need(Hit().w==0,"transparent transfer admitted proxy hit");shader.SetFloat("_OpticalDensity",100);
                Array.Fill(values,0f);density.SetPixelData(values,0);density.Apply();Need(Hit().w==0,"empty texture admitted proxy hit");
                var affine=Matrix4x4.TRS(new Vector3(.2f,1.1f,2),Quaternion.Euler(15,35,7),new Vector3(.7f,1.2f,.4f));affine.m01+=.15f;
                Array.Fill(values,1f);density.SetPixelData(values,0);density.Apply();
                // Oblique traversal is safely between integer voxel spans: ceil(16*sqrt(1+.08^2+.03^2))=17.
                // This independent analytic midpoint avoids asserting an unstable exact ceil boundary.
                var localDirection=new Vector3(.08f,.03f,1);
                shader.SetMatrix("_WorldFromVolume",affine);shader.SetMatrix("_VolumeFromWorld",affine.inverse);shader.SetVector("_RayOrigin",affine.MultiplyPoint3x4(new Vector3(.4f,.4f,-1)));shader.SetVector("_RayDirection",affine.MultiplyVector(localDirection).normalized);
                var transformed=Hit();var actual=new Vector3(transformed.x,transformed.y,transformed.z);var expected=affine.MultiplyPoint3x4(new Vector3(.48f,.43f,0)+localDirection/34);
                Need(transformed.w==1&&Vector3.Distance(actual,expected)<.0001f,"affine source hit differs from analytic presented volume midpoint: valid="+transformed.w+" actual="+actual.ToString("F7")+" expected="+expected.ToString("F7")+" error_m="+Vector3.Distance(actual,expected).ToString("G9"));
                VerifyLease();
                Need(VolumeGeometryGrabQuery.PendingDrainCount==0&&VolumeGeometryGrabQuery.DrainErrorCount==0,"volume query retained a faulted GPU drain");
                var folder=Environment.GetEnvironmentVariable("RERUN_XR_UI_AUDIT_OUTPUT")??Path.GetTempPath();Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"volume-grab.json"),new JObject{["result"]="passed",["actual_density_gpu_query"]=true,["midpoint_depth_not_box"]=true,["empty_transfer_clip_and_ui_bound"]=true}.ToString());
                Debug.Log("RERUN_XR_VOLUME_GRAB_PASS actual density/opacity query, first midpoint, empty/transparent/clipped rejection");
            }finally{UnityEngine.Object.DestroyImmediate(shader);UnityEngine.Object.DestroyImmediate(density);}
        }
        static void VerifyLease(){
            var upload=UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/VolumeUpload.compute");
            using var residency=new VolumeResidency(upload);
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)){
                writer.Write(new byte[]{86,79,76,77});writer.Write((ushort)0);writer.Write((ushort)0);writer.Write(991UL);writer.Write(1u);writer.Write(52u);
                for(int axis=0;axis<3;axis++)writer.Write((ushort)2);writer.Write((byte)1);writer.Write((byte)1);
                for(int axis=0;axis<3;axis++)writer.Write(.5f);writer.Write(0f);writer.Write(1f);writer.Write(1f);writer.Write(100f);
                for(int i=0;i<8;i++)writer.Write(ushort.MaxValue);
            }
            var tile=new VolumeTile(stream.ToArray());residency.Retain(new[]{991UL});Need(residency.Admit(tile,out var reason),reason??"query lease admission failed");residency.Pump(1024,1000);
            var resource=residency.Get(991);Need(resource!=null,"query lease texture not uploaded");
            var lease=residency.AcquireQueryLease(991);residency.Cancel(991);Need(resource.Texture.IsCreated()&&residency.Get(991)==null,"retired query texture was freed or reused before readback");
            residency.Retain(new[]{991UL});Need(residency.Get(991)!=null,"re-retained query volume stayed retired");lease.Dispose();Need(residency.ResourceCount==1,"re-retained query volume freed after drain");
            lease=residency.AcquireQueryLease(991);residency.Cancel(991);lease.Dispose();Need(residency.ResourceCount==0&&residency.ResidentBytes==0,"query lease did not retire texture after release");
        }
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("Volume grab: "+reason);}
    }
}
#endif
