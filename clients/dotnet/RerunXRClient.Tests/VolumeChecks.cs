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
        LargeF16Boundaries();
        SourceAxisCuts();
        Console.WriteLine("PASS: VOLM independent minors/u64/truncations and atomic affine/source validation");
    }
    static void SourceAxisCuts()
    {
        var axial=VolumeSliceClip.ForSourceDimension(0,2,5);var coronal=VolumeSliceClip.ForSourceDimension(1,1,4);var sagittal=VolumeSliceClip.ForSourceDimension(2,0,3);
        Require(axial.X==0&&axial.Y==0&&axial.Z==1&&axial.W==-.5f,"Axial source k dimension did not cut texture z through exact voxel center");
        Require(coronal.Y==1&&coronal.W==-.375f&&sagittal.X==1&&Math.Abs(sagittal.W+1f/6)<1e-7,"Anisotropic coronal/sagittal cut mapped wrong source axis/index");
        float start=0,end=1;Require(axial.ClipRay(.1f,.1f,0,0,0,1,ref start,ref end)&&end==.5f,"Positive ray did not terminate at axial cut");
        start=0;end=1;Require(axial.ClipRay(.1f,.1f,1,0,0,-1,ref start,ref end)&&start==.5f,"Negative ray did not enter retained axial halfspace");
        start=0;end=1;Require(!axial.ClipRay(.1f,.1f,.75f,1,0,0,ref start,ref end),"Parallel ray above cut was retained");
        start=0;end=1;Require(axial.ClipRay(.1f,.1f,.25f,1,0,0,ref start,ref end)&&end==1,"Parallel ray below cut was rejected");
        start=0;end=2;foreach(var plane in new[]{axial,coronal,sagittal})Require(plane.ClipRay(0,0,0,1,1,1,ref start,ref end),"Orthogonal cuts incorrectly emptied retained intersection");Require(Math.Abs(end-1f/6)<1e-7,"Three source-axis cuts did not retain the intersection");
        foreach(int dimension in new[]{0,1,2}){var first=VolumeSliceClip.ForSourceDimension(dimension,0,1);Require(first.W==-.5f,"Singleton dimension lost its voxel center");}
        try{VolumeSliceClip.ForSourceDimension(3,0,2);throw new Exception("Invalid source dimension accepted");}catch(ArgumentOutOfRangeException){}
        try{VolumeSliceClip.ForSourceDimension(1,3,3);throw new Exception("Out-of-volume cut index accepted");}catch(ArgumentOutOfRangeException){}
        Console.WriteLine("PASS: original kji-to-xyz cuts, exact voxel centers, parallel and reversed rays, and three-plane intersection");
    }
    static byte[] Frame(int width,int height,int depth,int format,bool withValues=true)
    {
        int payload=withValues?checked(36+width*height*depth*2):36;var frame=new byte[24+payload];System.Text.Encoding.ASCII.GetBytes("VOLM").CopyTo(frame,0);BitConverter.GetBytes((ushort)1).CopyTo(frame,4);BitConverter.GetBytes(ulong.MaxValue).CopyTo(frame,8);BitConverter.GetBytes(payload).CopyTo(frame,20);
        BitConverter.GetBytes((ushort)width).CopyTo(frame,24);BitConverter.GetBytes((ushort)height).CopyTo(frame,26);BitConverter.GetBytes((ushort)depth).CopyTo(frame,28);frame[30]=(byte)format;frame[31]=1;
        foreach(int offset in new[]{32,36,40,48,52})BitConverter.GetBytes(1f).CopyTo(frame,offset);BitConverter.GetBytes(.5f).CopyTo(frame,56);return frame;
    }
    static void LargeF16Boundaries()
    {
        var frame=Frame(512,512,212,VolumeTile.F16);BitConverter.GetBytes((ushort)0x8000).CopyTo(frame,60);BitConverter.GetBytes((ushort)0x7e55).CopyTo(frame,frame.Length-2);
        var volume=new VolumeTile(frame);Require(volume.Voxels==55_574_528&&volume.Width==512&&volume.Height==512&&volume.Depth==212,"Full MRI shape was rejected or reduced");Require(volume.Bits(0)==0x8000&&volume.Bits(volume.Voxels-1)==0x7e55,"Original F16 bits changed");
        frame[0]=(byte)'M';Reject(()=>BinaryHeader.Read(frame));frame[0]=(byte)'V';frame[4]=0;Reject(()=>BinaryHeader.Read(frame));frame[4]=1;frame[6]=1;Reject(()=>BinaryHeader.ReadWire(frame));frame[6]=0;frame[30]=1;Reject(()=>BinaryHeader.Read(frame));frame[30]=2;
        Reject(()=>new VolumeTile(Frame(257,256,256,VolumeTile.R16)));Reject(()=>new VolumeTile(Frame(512,512,257,VolumeTile.F16,false)));
        var scene=new SceneSnapshot{volume_gpu_bytes=256*1024*1024};Reject(()=>new SceneState().Apply(scene));new SceneState(true).Apply(scene);scene.volume_gpu_bytes++;Reject(()=>new SceneState(true).Apply(scene));
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/package-v1.json"));var metadata=JObject.Parse((string)fixture["manifest_json"]!);var file=(JObject)((JArray)metadata["files"]!)[0]!;
        file["path"]="blobs/data-0000.pack";file["length"]=RerunXR.Client.Packages.PackageManifest.MaximumFrameBytes+1;metadata["payload_minor"]=1;
        var ordinary=new HashSet<string>{"scene_v1"};byte[] Bytes()=>System.Text.Encoding.UTF8.GetBytes(metadata.ToString(Newtonsoft.Json.Formatting.None));Reject(()=>new RerunXR.Client.Packages.PackageManifest(Bytes(),ordinary));
        metadata["required_features"]=new JArray("scene_v1","volumes","volume_f16","large_volume_f16");var supported=new HashSet<string>{"scene_v1","volumes","volume_f16","large_volume_f16"};Require(new RerunXR.Client.Packages.PackageManifest(Bytes(),supported).AllowLargeF16Volumes,"Explicit large F16 manifest not admitted");Reject(()=>new RerunXR.Client.Packages.PackageManifest(Bytes(),ordinary));
        file["path"]="metadata/not-volume.bin";Reject(()=>new RerunXR.Client.Packages.PackageManifest(Bytes(),supported));file["path"]="blobs/data-0000.pack";file["length"]=RerunXR.Client.Packages.PackageManifest.MaximumLargeVolumeFrameBytes+1;Reject(()=>new RerunXR.Client.Packages.PackageManifest(Bytes(),supported));
        Console.WriteLine("PASS: full MRI F16 dimensions/bits, type-specific frame limits and explicit package/GPU admission");
    }

}
