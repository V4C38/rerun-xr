using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Material-preserving vehicle presentation, independent of recording calibration.</summary>
    public sealed class ResearchVehiclePresentation:MonoBehaviour
    {
        readonly List<Mesh> meshes=new List<Mesh>();
        readonly List<Material> materials=new List<Material>();
        float shownOpacity=-1;
        const string Root="RerunXR/Brand/ResearchVehicle/";
        public void SetOpacity(float opacity){if(Mathf.Approximately(opacity,shownOpacity))return;shownOpacity=opacity;foreach(var material in materials)material.SetFloat("_Opacity",opacity);}
        public static ResearchVehiclePresentation Create(Transform parent){var root=new GameObject("Illustrative research vehicle");root.transform.SetParent(parent,false);var result=root.AddComponent<ResearchVehiclePresentation>();result.Load();return result;}
        void Load(){
            var index=JObject.Parse(Resources.Load<TextAsset>(Root+"index").text);
            foreach(JObject part in (JArray)index["parts"]){
                using var reader=new BinaryReader(new MemoryStream(Resources.Load<TextAsset>(Root+(string)part["resource"]).bytes,false));
                if(reader.ReadUInt32()!=0x33525854||reader.ReadUInt32()!=3)throw new InvalidDataException("Invalid vehicle mesh");
                int count=reader.ReadInt32(),indices=reader.ReadInt32();if(count<1||count>600000||indices<3||indices>1800000||indices%3!=0||reader.BaseStream.Length!=16L+count*32L+indices*4L)throw new InvalidDataException("Unbounded vehicle mesh");
                Vector3 Vector()=>new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                var vertices=new Vector3[count];var normals=new Vector3[count];var uv=new Vector2[count];var triangles=new int[indices];
                for(int i=0;i<count;i++)vertices[i]=Vector();for(int i=0;i<count;i++)normals[i]=Vector();for(int i=0;i<count;i++)uv[i]=new Vector2(reader.ReadSingle(),reader.ReadSingle());for(int i=0;i<indices;i++){triangles[i]=reader.ReadInt32();if(triangles[i]<0||triangles[i]>=count)throw new InvalidDataException("Vehicle index out of bounds");}
                var mesh=new Mesh{indexFormat=IndexFormat.UInt32,vertices=vertices,normals=normals,uv=uv,triangles=triangles};mesh.RecalculateTangents();mesh.RecalculateBounds();meshes.Add(mesh);
                var material=new Material(Resources.Load<Shader>("ResearchVehicle"));var rgba=(JArray)part["color"];bool glass=(bool)part["glass"];
                material.SetColor("_BaseColor",new Color((float)rgba[0],(float)rgba[1],(float)rgba[2],glass?.72f:1));if(glass)material.SetColor("_BaseColor",new Color(.10f,.14f,.18f,.72f));material.SetFloat("_Metallic",(float)part["metallic"]);material.SetFloat("_Roughness",glass?.08f:(float)part["roughness"]);material.SetFloat("_Opacity",0);
                foreach(var pair in new[]{("albedo","_BaseMap"),("normal","_NormalMap"),("metallicRoughness","_MetallicRoughnessMap")})if(part[pair.Item1]!=null){var texture=Resources.Load<Texture2D>(Root+(string)part[pair.Item1]);if(texture==null)throw new InvalidDataException("Missing vehicle texture: "+part[pair.Item1]);material.SetTexture(pair.Item2,texture);material.SetFloat(pair.Item1=="normal"?"_HasNormal":pair.Item1=="metallicRoughness"?"_HasMetallicRoughness":"_HasAlbedo",1);}
                material.SetInt("_Cull",glass?0:2);material.SetInt("_ZWrite",glass?0:1);material.renderQueue=glass?3000:2450;materials.Add(material);
                var node=new GameObject((string)part["name"],typeof(MeshFilter),typeof(MeshRenderer));node.transform.SetParent(transform,false);node.GetComponent<MeshFilter>().sharedMesh=mesh;var renderer=node.GetComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
            }
        }
        static void Release(UnityEngine.Object value){if(Application.isPlaying)Destroy(value);else DestroyImmediate(value);}
        void OnDestroy(){foreach(var mesh in meshes)Release(mesh);foreach(var material in materials)Release(material);}
    }
}
