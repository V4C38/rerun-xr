using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One payload-relative decoder binding for cloud and panel presentations.</summary>
    public static class DepthGpu
    {
        public static void BindInterpolation(ComputeShader shader, int kernel, GpuResidency.DepthResource current,
            GpuResidency.DepthResource next, float fraction)
        {
            shader.SetBuffer(kernel, "_NextDepth", (next ?? current).Buffer);
            shader.SetFloat("_DepthInterpolation", next == null ? 0 : fraction);
        }

        /// <summary>Exact floor(q*positiveCount/quota), without a potentially overflowing uint product.</summary>
        public static int SampleOrdinal(int q,int positiveCount,int quota)
        {
            if(positiveCount<1||positiveCount>DepthTile.MaximumTypedPixels||quota<1||quota>positiveCount||q<0||q>=quota)throw new ArgumentOutOfRangeException();
            uint n=(uint)positiveCount,s=(uint)quota,index=(uint)q,r=n%s,a=(index>>8)*r;
            return (int)(index*(n/s)+(a/s)*256u+((a%s)*256u+(index&255u)*r)/s);
        }
        public static void Bind(MaterialPropertyBlock properties,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            properties.SetBuffer("_PositivePixels",resource.PositiveBuffer);properties.SetInteger("_PositiveCount",resource.PositiveCount);
            properties.SetBuffer("_Depth",resource.Buffer);properties.SetInteger("_DepthFormat",tile.Format);properties.SetInteger("_DepthDataType",tile.DataType);
            properties.SetInteger("_DepthValuesOffset",tile.ValuesOffset);properties.SetInteger("_DepthIndicesOffset",tile.IndicesOffset);properties.SetFloat("_DepthMeter",(float)tile.Meter);properties.SetInteger("_ScalarExponent",0);
        }
        public static void Bind(Material material,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            material.SetBuffer("_PositivePixels",resource.PositiveBuffer);material.SetInteger("_PositiveCount",resource.PositiveCount);
            material.SetBuffer("_Depth",resource.Buffer);material.SetInteger("_DepthFormat",tile.Format);material.SetInteger("_DepthDataType",tile.DataType);
            material.SetInteger("_DepthValuesOffset",tile.ValuesOffset);material.SetInteger("_DepthIndicesOffset",tile.IndicesOffset);material.SetFloat("_DepthMeter",(float)tile.Meter);
        }

        public static void Bind(ComputeShader shader,int kernel,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            shader.SetBuffer(kernel,"_PositivePixels",resource.PositiveBuffer);shader.SetInt("_PositiveCount",resource.PositiveCount);
            shader.SetBuffer(kernel,"_Depth",resource.Buffer);shader.SetInt("_DepthFormat",tile.Format);shader.SetInt("_DepthDataType",tile.DataType);
            shader.SetInt("_DepthValuesOffset",tile.ValuesOffset);shader.SetInt("_DepthIndicesOffset",tile.IndicesOffset);shader.SetFloat("_DepthMeter",(float)tile.Meter);shader.SetInt("_ScalarExponent",0);
            shader.SetVector("_Sample",new Vector4(0,0,1,0));shader.SetVector("_SourceSize",new Vector4(tile.Width,tile.Height,0,0));
        }
    }
}
