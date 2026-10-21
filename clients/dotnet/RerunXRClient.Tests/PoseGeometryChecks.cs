using Newtonsoft.Json.Linq;
using RerunXR.Client;
using System.Text;
static class PoseGeometryChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed geometry pose accepted");}
    static byte[] Frame(string kind,byte[] payload,ushort minor=1,ulong id=ulong.MaxValue)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes(kind));writer.Write(minor);writer.Write((ushort)0);writer.Write(id);writer.Write(7u);writer.Write((uint)payload.Length);writer.Write(payload);return stream.ToArray();
    }
    public static void Run()
    {
        var golden=JObject.Parse(File.ReadAllText("tests/fixtures/poses/golden.json"));
        var bytes=Frame("POSE",Convert.FromHexString((string)golden["affine_hex"]!));var pose=new PoseWire(bytes);
        var matrix=new double[12];pose.Affine(0,matrix);
        Check(pose.IsAffine&&pose.Count==1&&matrix.SequenceEqual(golden["affine"]!.Values<double>()),"Independent affine golden lost shear/singularity");
        Check(new PoseTile(bytes).IsAffine,"Convenience POSE reader changed layouts");
        var parameters=JObject.Parse("{\"pose_blob_id\":18446744073709551615,\"pose_count\":1,\"rate_class\":\"points\",\"root_from_geometry\":[0,1,0,-1,0,0,0,0,1,10,20,30]}");
        var binding=PoseDrawParameters.Read(parameters,new[]{ulong.MaxValue});binding.Validate(pose);
        var composed=new double[12];PoseDrawParameters.Compose(binding.RootFromGeometry,matrix,composed);
        Check(composed.SequenceEqual(new double[]{0,1,0,-1,.5,0,0,0,0,6,17,35}),"Noncommuting W*pose composition wrong");
        foreach(var field in new[]{"pose_count","pose_blob_id"})foreach(var token in new[]{"-1","1.5","\"1\"","18446744073709551616","null"}){
            var bad=(JObject)parameters.DeepClone();bad[field]=JToken.Parse(token);Reject(()=>PoseDrawParameters.Read(bad,new[]{ulong.MaxValue}));
        }
        foreach(var count in new[]{0,2,32769}){var bad=(JObject)parameters.DeepClone();bad["pose_count"]=count;if(count==32769)Reject(()=>PoseDrawParameters.Read(bad,new[]{ulong.MaxValue}));else Reject(()=>PoseDrawParameters.Read(bad,new[]{ulong.MaxValue}).Validate(pose));}
        Reject(()=>PoseDrawParameters.Read(parameters,Array.Empty<ulong>()));
        for(var n=0;n<bytes.Length;n++){var shortFrame=bytes[..n];if(n>=24)BitConverter.GetBytes((uint)(n-24)).CopyTo(shortFrame,20);Reject(()=>new PoseWire(shortFrame));}
        foreach(var offset in new[]{4,28,32,40}){var bad=(byte[])bytes.Clone();if(offset==4)BitConverter.GetBytes((ushort)0).CopyTo(bad,offset);else BitConverter.GetBytes(offset==28?2u:0x7fc00000u).CopyTo(bad,offset);Reject(()=>new PoseWire(bad));}
        var legacy=JObject.Parse(File.ReadAllText("tests/fixtures/m2-wire.json"));var old=new PoseWire(Convert.FromHexString((string)legacy["POSE"]!));old.Affine(0,matrix);Check(!old.IsAffine&&matrix[9]==1&&matrix[10]==-2&&matrix[11]==3,"Legacy POSE changed");
        var empty=Frame("POSE",new byte[4]);var identity=PoseDrawParameters.Read(new JObject(),Array.Empty<ulong>());Check(new PoseWire(empty).Count==0&&identity.DrawCount==1,"Cleared pose must keep identity geometry");
        var huge=(double[])PoseDrawParameters.Identity.Clone();huge[0]=float.MaxValue;var twice=(double[])PoseDrawParameters.Identity.Clone();twice[0]=2;Reject(()=>PoseDrawParameters.Compose(huge,twice,composed));
        var capsules=JObject.Parse(File.ReadAllText("tests/fixtures/poses/capsules.json"));var capsuleFrame=Frame("INST",Convert.FromHexString((string)capsules["hex"]!));
        var capsule=new InstanceWire(capsuleFrame);var typed=new InstanceTile(capsuleFrame);
        Check(capsule.CapsuleDimensions&&capsule.Count==1&&capsule.CapsuleRatio(0)==8&&capsule.Float(0,7)==-.25f&&typed.Instances[0].CapsuleRatio==8,"Independent Capsule dimensions golden mismatch");
        for(var n=24;n<capsuleFrame.Length;n++){var truncated=capsuleFrame[..n];BitConverter.GetBytes((uint)(n-24)).CopyTo(truncated,20);Reject(()=>new InstanceWire(truncated));}
        foreach(var change in new[]{(4,(byte)0),(24,(byte)0),(25,(byte)3),(26,(byte)1)}){var bad=(byte[])capsuleFrame.Clone();bad[change.Item1]=change.Item2;Reject(()=>new InstanceWire(bad));}
        foreach(var ratio in new[]{-1f,float.NaN,float.PositiveInfinity}){var bad=(byte[])capsuleFrame.Clone();BitConverter.GetBytes(ratio).CopyTo(bad,76);Reject(()=>new InstanceWire(bad));}
        var zero=(byte[])capsuleFrame.Clone();BitConverter.GetBytes(0f).CopyTo(zero,76);Check(new InstanceWire(zero).CapsuleRatio(0)==0,"Zero-length Capsule must retain sphere geometry");
        Console.WriteLine("PASS: independent affine POSE/Capsule goldens, noncommuting/singular matrices, legacy/clear identity, exact u64 metadata and malformed bounds/layouts");
    }
}
