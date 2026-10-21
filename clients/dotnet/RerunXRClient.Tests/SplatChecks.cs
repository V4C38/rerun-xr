using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class SplatChecks
{
    static void Require(bool ok,string why){if(!ok)throw new Exception(why);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed splat accepted");}
    static byte[] Frame(byte[] payload){using var ms=new MemoryStream();using var w=new BinaryWriter(ms);w.Write(System.Text.Encoding.ASCII.GetBytes("SPLT"));w.Write((ushort)0);w.Write((ushort)0);w.Write(ulong.MaxValue);w.Write((uint)7);w.Write((uint)payload.Length);w.Write(payload);return ms.ToArray();}
    public static void Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/splats/splats.json"));
        foreach(var item in (JArray)fixture["cases"]!){var bytes=Frame(Convert.FromHexString((string)item["payload_hex"]!));var tile=new SplatTile(bytes);Require(tile.Header.BlobId==ulong.MaxValue&&tile.Degree==(int)item["degree"]!&&tile.Count==1,"Independent SPLT header/degree mismatch");Require(tile.Center(0).SequenceEqual(new[]{1f,2f,3f})&&tile.MaximumScale==2,"Independent SPLT source geometry mismatch");
            for(int n=0;n<bytes.Length;n++)Reject(()=>new SplatTile(bytes[..n]));
            foreach(var offset in new[]{24+52,24+56+6,24+56+14}){var bad=(byte[])bytes.Clone();bad[offset]=1;Reject(()=>new SplatTile(bad));}
            var malformed=(byte[])bytes.Clone();BitConverter.GetBytes(0xffffffffu).CopyTo(malformed,24+56+16);Reject(()=>new SplatTile(malformed));
            malformed=(byte[])bytes.Clone();BitConverter.GetBytes((ushort)0x7c00).CopyTo(malformed,24+56+8);Reject(()=>new SplatTile(malformed));
            if(tile.Degree>0){malformed=(byte[])bytes.Clone();BitConverter.GetBytes((ushort)0x7e00).CopyTo(malformed,24+tile.ShOffset);Reject(()=>new SplatTile(malformed));}
            var metadata=JObject.FromObject(new{source_splats=2,delivered_splats=1,rendered_splats=1,source_degree=tile.Degree,delivered_degree=tile.Degree,sample_time=0,world_from_splats=new[]{new[]{1f,0,0,0,.25f,1,0,0,0,0,1,0,1,2,3,1}},bounds_min=new[]{1f,2,3},bounds_max=new[]{1f,2,3}});SplatParameters.Read(metadata).Validate(new[]{tile});
            var scene=new SceneState();var cache=new BlobCache(1024*1024);cache.Add(tile.Header.BlobId,bytes);var entity=new SceneEntity{entity_idx=7,kind="splats",blob_ids=new[]{tile.Header.BlobId},Parameters=metadata};scene.Apply(new SceneSnapshot{max_splat_sh_degree=tile.Degree,entities=new[]{entity}},cache);var prior=scene.Representations;
            var invalid=(JObject)metadata.DeepClone();invalid["rendered_splats"]=2;entity.Parameters=invalid;Reject(()=>scene.Apply(new SceneSnapshot{max_splat_sh_degree=tile.Degree,entities=new[]{entity}},cache));Require(ReferenceEquals(prior,scene.Representations),"Rejected SPLT metadata mutated published scene");
            var singular=(JObject)metadata.DeepClone();((JArray)((JArray)singular["world_from_splats"]!)[0]!)[0]=0;if(tile.Degree==0)SplatParameters.Read(singular);else Reject(()=>SplatParameters.Read(singular));
        }
        var fractional=JObject.Parse(File.ReadAllText("tests/fixtures/splats/fractional-bounds.json"));
        var fractionalTile=new SplatTile(Convert.FromHexString((string)fractional["frame_hex"]!));
        Require(fractionalTile.Count==2&&BitConverter.SingleToUInt32Bits(fractionalTile.Quantization[2])==(uint)fractional["quantization_bits"]!,"Fractional f32 quantization changed");
        Require(fractionalTile.Center(0)[2]==(float)fractional["minimum_z"]!&&fractionalTile.Center(1)[2]==(float)fractional["maximum_z"]!,"Fractional SPLT endpoint reconstruction changed");
        var crossZero=new SplatTile(Convert.FromHexString((string)fractional["cross_zero_frame_hex"]!));
        Require(BitConverter.SingleToUInt32Bits(crossZero.Quantization[0])==(uint)fractional["cross_zero_quantization_bits"]!,"SPLT subtraction was not rounded to source f32 precision");
        Console.WriteLine("PASS: independent SPLT degrees0..3, u64, malformed records/SH/padding, singular covariance and atomic scene rejection");
    }
}
