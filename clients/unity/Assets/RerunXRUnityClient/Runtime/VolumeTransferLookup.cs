using System;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Fixed 320 KiB GPU lookup for continuous palettes. Categorical maps retain exact analytic bins.</summary>
    public sealed class VolumeTransferLookup : IDisposable
    {
        public RenderTexture Texture {get;private set;}
        public VolumeTransferLookup()
        {
            var source=Resources.Load<ComputeShader>("VolumeTransfer");
            if(source==null)throw new InvalidOperationException("Volume transfer kernel is missing");
            var shader=UnityEngine.Object.Instantiate(source);
            Texture=new RenderTexture(4096,10,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear){name="Continuous volume palettes",enableRandomWrite=true,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            try{
                if(!Texture.Create())throw new InvalidOperationException("Volume transfer texture allocation failed");
                int kernel=shader.FindKernel("BuildTransfer");shader.SetTexture(kernel,"_Transfer",Texture);shader.Dispatch(kernel,64,10,1);
            }catch{Dispose();throw;}
            finally{if(Application.isPlaying)UnityEngine.Object.Destroy(shader);else UnityEngine.Object.DestroyImmediate(shader);}
        }
        public void Dispose(){if(Texture==null)return;Texture.Release();if(Application.isPlaying)UnityEngine.Object.Destroy(Texture);else UnityEngine.Object.DestroyImmediate(Texture);Texture=null;}
    }
}
