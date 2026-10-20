using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One payload-relative decoder binding for cloud and panel presentations.</summary>
    public static class DepthGpu
    {
        public static void Bind(MaterialPropertyBlock properties,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            properties.SetBuffer("_Depth",resource.Buffer);properties.SetInteger("_DepthFormat",tile.Format);properties.SetInteger("_DepthDataType",tile.DataType);
            properties.SetInteger("_DepthValuesOffset",tile.ValuesOffset);properties.SetInteger("_DepthIndicesOffset",tile.IndicesOffset);properties.SetFloat("_DepthMeter",(float)tile.Meter);properties.SetInteger("_ScalarExponent",0);
        }
        public static void Bind(Material material,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            material.SetBuffer("_Depth",resource.Buffer);material.SetInteger("_DepthFormat",tile.Format);material.SetInteger("_DepthDataType",tile.DataType);
            material.SetInteger("_DepthValuesOffset",tile.ValuesOffset);material.SetInteger("_DepthIndicesOffset",tile.IndicesOffset);material.SetFloat("_DepthMeter",(float)tile.Meter);
        }

        public static void Bind(ComputeShader shader,int kernel,GpuResidency.DepthResource resource)
        {
            var tile=resource.Tile;
            shader.SetBuffer(kernel,"_Depth",resource.Buffer);shader.SetInt("_DepthFormat",tile.Format);shader.SetInt("_DepthDataType",tile.DataType);
            shader.SetInt("_DepthValuesOffset",tile.ValuesOffset);shader.SetInt("_DepthIndicesOffset",tile.IndicesOffset);shader.SetFloat("_DepthMeter",(float)tile.Meter);shader.SetInt("_ScalarExponent",0);
            shader.SetVector("_Sample",new Vector4(0,0,1,0));shader.SetVector("_SourceSize",new Vector4(tile.Width,tile.Height,0,0));
        }
    }
}
