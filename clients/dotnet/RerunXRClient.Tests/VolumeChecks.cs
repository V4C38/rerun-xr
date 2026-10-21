using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class VolumeChecks
{
    static void Require(bool value,string message){if(!value)throw new Exception(message);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed volume accepted");}
    public static void Run()
    {
        var source=JObject.Parse(File.ReadAllText("tests/fixtures/volumes/golden.json"));
        foreach(var token in (JArray)source["cases"]!){var frame=Convert.FromHexString((string)token["frame_hex"]!);var tile=new VolumeTile(frame);Require(tile.Format==(int)token["format"]!,"VOLM format changed");Require(tile.Header.BlobId==ulong.MaxValue,"VOLM u64 identity truncated");for(var i=0;i<frame.Length;i++)Reject(()=>new VolumeTile(frame[..i]));}
        var raw=(JObject)((JArray)source["cases"]!).First(c=>(int)c["format"]! ==2);var bytes=Convert.FromHexString((string)raw["frame_hex"]!);var typed=new VolumeTile(bytes);var cache=new BlobCache(1024*1024);cache.Add(typed.Header.BlobId,bytes);
        foreach(var range in new[]{new[]{.5f,.5f},new[]{1f,0f}}){var equal=(byte[])bytes.Clone();BitConverter.GetBytes(range[0]).CopyTo(equal,44);BitConverter.GetBytes(range[1]).CopyTo(equal,48);Require(new VolumeTile(equal).ValueRange.SequenceEqual(range),"Pinned equal/descending raw range lost");}
        var parameters=JObject.FromObject(new{world_from_volume=new[]{-1f,0,0,0,.25f,1,0,0,0,0,1,0,1,2,3,1},source_dimensions=new[]{typed.Width,typed.Height,typed.Depth},source_voxels=typed.Voxels,source_hz=2,delivered_hz=1,static_data=false,sample_time=0});
        var entity=new SceneEntity{entity_idx=1,kind="volume",blob_ids=new[]{typed.Header.BlobId},Parameters=parameters};var scene=new SceneState();scene.Apply(new SceneSnapshot{entities=new[]{entity}},cache);var accepted=scene.Representations;
        var invalid=(JObject)parameters.DeepClone();((JArray)invalid["world_from_volume"]!)[0]=0;entity.Parameters=invalid;Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{entity}},cache));Require(ReferenceEquals(accepted,scene.Representations),"Invalid volume transform mutated scene");
        invalid=(JObject)parameters.DeepClone();invalid["source_dimensions"]=new JArray(1,1,1);invalid["source_voxels"]=1;entity.Parameters=invalid;Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{entity}},cache));Require(ReferenceEquals(accepted,scene.Representations),"Upsampled volume mutated scene");
        Console.WriteLine("PASS: VOLM independent minors/u64/truncations and atomic affine/source validation");
    }
}
