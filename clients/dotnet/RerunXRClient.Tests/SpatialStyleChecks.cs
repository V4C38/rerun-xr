using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class SpatialStyleChecks
{
    public static void Run()
    {
        PresentationChecks.Run();
        var fixtures=JObject.Parse(File.ReadAllText("tests/fixtures/spatial-style-wire.json"));
        byte[] Frame(string key)=>Convert.FromHexString((string)fixtures[key]!);
        void Check(bool condition){if(!condition)throw new Exception("Spatial wire style assertion");}
        void Reject(Action read){try{read();}catch(InvalidDataException){return;}throw new Exception("Malformed spatial style accepted");}
        var screen=new PointTile(Frame("PNTS_SCREEN"));Check(screen.ScreenSpace && screen.RadiusAt(0)==-1.5f && screen.RadiusAt(1)==-1.5f);
        var varying=new PointTile(Frame("PNTS_RADII"));Check(varying.PerPointRadii && varying.RadiusAt(0)==.25f && varying.RadiusAt(1)==-5);
        var inst=new InstanceTile(Frame("INST_SCREEN"));Check(inst.ScreenSpace && inst.Primitive==Primitive.Cone && inst.Instances[0].Pose.Scale[0]==1.5f);
        var wire=new InstanceWire(Frame("INST_SCREEN"));Check(wire.Count==1 && wire.ScreenSpace && wire.Float(0,7)==1.5f && wire.Color(0)==0xff0000ff);
        // This is a valid envelope with an excessive typed record count. Reject before
        // allocating objects/arrays for records (the large input itself is outside the measurement).
        const int excessive=65536;
        var huge=new byte[32+44*excessive];System.Text.Encoding.ASCII.GetBytes("INST").CopyTo(huge,0);
        BitConverter.GetBytes(8+44*excessive).CopyTo(huge,20);BitConverter.GetBytes(excessive).CopyTo(huge,28);
        var before=GC.GetAllocatedBytesForCurrentThread();Reject(()=>new InstanceTile(huge));
        Check(GC.GetAllocatedBytesForCurrentThread()-before<16384);
        var malformedWire=Frame("INST_SCREEN");BitConverter.GetBytes(float.NaN).CopyTo(malformedWire,32);Reject(()=>new InstanceWire(malformedWire));
        foreach(var key in new[]{"PNTS_SCREEN","PNTS_RADII","INST_SCREEN"})
        {
            var bytes=Frame(key);bytes[4]=0;
            if(key.StartsWith("PNTS"))Reject(()=>new PointTile(bytes));else Reject(()=>new InstanceTile(bytes));
        }
        var bad=Frame("PNTS_RADII");BitConverter.GetBytes(float.NaN).CopyTo(bad,bad.Length-4);Reject(()=>new PointTile(bad));
        bad=Frame("PNTS_SCREEN");bad[64]=7;Reject(()=>new PointTile(bad));
        Console.WriteLine("PASS: independent minor-1 PNTS signed/per-point radii and screen-arrow INST, legacy rejection");
    }
}
