using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class MeshMaterialChecks
{
    static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new Exception("Malformed minor-1 MESH accepted");
    }
    public static void Run()
    {
        var json = JObject.Parse(File.ReadAllText("tests/fixtures/meshes-minor1.json"));
        var frame = Convert.FromHexString((string)json["frame_hex"]!);
        var tile = new MeshTile(frame);
        if (tile.TextureBlobId != 18446744073709551599UL || tile.FaceMode != 2 || tile.OptionalFlags != 7 ||
            !tile.AlbedoFactor.SequenceEqual(new byte[]{128,255,64,128}) || tile.TexcoordsOffset != 116 || tile.NormalsOffset != 148)
            throw new Exception("Minor-1 MESH independent golden mismatch");
        for (var n = 0; n < frame.Length; n++) Reject(() => new MeshTile(frame[..n]));
        foreach (var change in new[]{(96,8),(96,3),(113,1),(112,4)})
        {
            var bad = (byte[])frame.Clone(); bad[24+change.Item1] = (byte)change.Item2;
            Reject(() => new MeshTile(bad));
        }
        var nan = (byte[])frame.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(nan,24+116);
        Reject(() => new MeshTile(nan));
        Console.WriteLine("PASS: minor-1 MESH material/UV/normal golden, malformed references/flags/attributes");
    }
}
