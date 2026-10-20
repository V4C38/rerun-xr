using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class M2WireChecks
{
    public static void Run()
    {
        SpatialStyleChecks.Run();
        var fixtures = JObject.Parse(File.ReadAllText("tests/fixtures/m2-wire.json"));
        byte[] Frame(string kind) => Convert.FromHexString((string)fixtures[kind]!);
        void Read(string kind, byte[] bytes)
        {
            switch (kind) { case "INST": _ = new InstanceTile(bytes); break; case "POSE": _ = new PoseTile(bytes); break;
                case "SERS": _ = new SeriesTile(bytes); break; case "VSMP": _ = new VideoSample(bytes); break; }
        }
        void Check(bool condition) { if (!condition) throw new Exception("M2 wire assertion failed"); }
        void Reject(string kind, byte[] bytes)
        { try { Read(kind, bytes); } catch (InvalidDataException) { return; } throw new Exception("Accepted malformed " + kind); }
        void Corrupt(string kind, int at, byte[] value)
        { var b = Frame(kind); value.CopyTo(b, at); Reject(kind,b); }
        foreach (var kind in new[] { "INST", "POSE", "SERS", "VSMP" })
        {
            var b = Frame(kind); Read(kind,b);
            Check(BinaryHeader.Read(b).BlobId == 18446744073709551600UL);
            for (var n=0; n<b.Length; n++)
            {
                var shortFrame=b[..n];
                if(n>=24) BitConverter.GetBytes((uint)(n-24)).CopyTo(shortFrame,20);
                // VSMP sample framing cannot validate codec-specific sample truncation.
                if(kind!="VSMP" || n<=40) Reject(kind,shortFrame);
            }
        }
        var inst = new InstanceTile(Frame("INST"));
        Check(inst.Primitive == Primitive.Cone && inst.Instances[0].Rgba.SequenceEqual(new byte[]{255,128,0,64}));
        Check(inst.Instances[0].Pose.Scale.SequenceEqual(new float[]{2,-3,0}));
        var poses = new PoseTile(Frame("POSE")); Check(poses.Poses[0].Position.SequenceEqual(new float[]{1,-2,3}));
        var series = new SeriesTile(Frame("SERS"));
        Check(series.ViewId==9 && series.Series[0].Times.SequenceEqual(new long[]{long.MinValue,1700000000000000001}));
        Check(series.Series[1].Times[0]==long.MaxValue && series.Series[1].BandHigh![0]==7);
        var video = new VideoSample(Frame("VSMP")); Check(video.StreamId==17 && video.Codec==VideoCodec.H264 && video.Keyframe && video.Pts==-1700000000000000001);
        foreach(var pair in new[]{("INST",28),("POSE",24),("SERS",28),("SERS",36)}) Corrupt(pair.Item1,pair.Item2,BitConverter.GetBytes(uint.MaxValue));
        foreach(var at in new[]{24,25,26,27}) Corrupt("INST",at,new byte[]{255});
        foreach(var pair in new[]{("INST",32),("INST",44),("POSE",28),("POSE",40),("SERS",60),("SERS",100)}) Corrupt(pair.Item1,pair.Item2,BitConverter.GetBytes(float.NaN));
        Corrupt("INST",56,BitConverter.GetBytes(0f)); Corrupt("POSE",52,BitConverter.GetBytes(0f));
        Corrupt("SERS",40,BitConverter.GetBytes(2u)); Corrupt("SERS",60,BitConverter.GetBytes(1f));
        Corrupt("SERS",44,BitConverter.GetBytes(long.MaxValue)); Corrupt("SERS",76,BitConverter.GetBytes(4u));
        foreach(var at in new[]{28,29,30,31}) Corrupt("VSMP",at,new byte[]{255});
        Console.WriteLine("PASS: INST/POSE/SERS/VSMP independent wire goldens, malformed lengths/flags/values and exact i64 PTS");
    }
}
