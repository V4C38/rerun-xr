using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation { public static class ExampleModelResource {
        public static Mesh LoadMesh(string resource){var asset=Resources.Load<TextAsset>("RerunXR/Brand/"+resource);if(asset==null)throw new InvalidDataException("Missing example model: "+resource);using(var reader=new BinaryReader(new MemoryStream(asset.bytes,false))){if(reader.ReadUInt32()!=0x31525854||reader.ReadUInt32()!=1)throw new InvalidDataException("Invalid example model");int n=reader.ReadInt32(),count=reader.ReadInt32();if(n<1||n>600000||count!=n)throw new InvalidDataException("Unbounded example model");var v=new Vector3[n];var c=new Color32[n];var indices=new int[count];for(int i=0;i<n;i++)v[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());for(int i=0;i<n;i++)c[i]=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());for(int i=0;i<count;i++)indices[i]=reader.ReadInt32();var mesh=new Mesh{indexFormat=IndexFormat.UInt32,vertices=v,colors32=c,triangles=indices};mesh.RecalculateBounds();mesh.RecalculateNormals();return mesh;}}
}}
