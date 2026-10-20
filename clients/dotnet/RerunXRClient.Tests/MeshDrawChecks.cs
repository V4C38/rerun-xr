using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class MeshDrawChecks
{
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed mesh placement accepted");}
    public static void Run()
    {
        var golden=JObject.Parse(File.ReadAllText("tests/fixtures/mesh-draws/golden.json"));
        var id=StrictJson.Unsigned64(golden["blob_id"]);var parameters=(JObject)golden["params"]!;
        var read=MeshDrawParameters.Read(parameters,new[]{id});
        if(id!=ulong.MaxValue||read.Draws.Count!=2||read.Draws[0].LinearRank!=2||read.Draws[0].RootFromMesh[9]!=3||read.Draws[1].RootFromMesh[9]!=8||!read.HasBounds)throw new Exception("Independent affine/u64 golden mismatch");
        var tile=new MeshTile(Convert.FromHexString((string)golden["mesh_frame_hex"]!));read.ValidateTile(id,tile);
        var legacy=MeshDrawParameters.Read(new JObject(),new[]{id});if(legacy.HasExplicitDraws||legacy.Draws.Count!=1||legacy.Draws[0].RootFromMesh[0]!=1||legacy.Draws[0].RootFromMesh[9]!=0)throw new Exception("Legacy mesh identity regression");
        foreach(var token in new[]{"-1","18446744073709551616","1.5","\"18446744073709551615\"","null"}){var bad=(JObject)parameters.DeepClone();bad["mesh_draws"]![0]!["blob_id"]=JToken.Parse(token);Reject(()=>MeshDrawParameters.Read(bad,new[]{id}));}
        Reject(()=>MeshDrawParameters.Read(parameters,new[]{1UL}));
        foreach(var token in new[]{"null","true","\"0\"","1e1000"}){var bad=(JObject)parameters.DeepClone();bad["mesh_draws"]![0]!["root_from_mesh"]![0]=JToken.Parse(token);Reject(()=>MeshDrawParameters.Read(bad,new[]{id}));}
        foreach(var count in new[]{0,11,13}){var bad=(JObject)parameters.DeepClone();bad["mesh_draws"]![0]!["root_from_mesh"]=new JArray(Enumerable.Repeat(0,count));Reject(()=>MeshDrawParameters.Read(bad,new[]{id}));}
        foreach(var field in new[]{"mesh_draws","bounds_min","bounds_max"}){var bad=(JObject)parameters.DeepClone();bad[field]=JValue.CreateNull();Reject(()=>MeshDrawParameters.Read(bad,new[]{id}));}
        var missing=(JObject)parameters.DeepClone();missing.Remove("bounds_min");Reject(()=>MeshDrawParameters.Read(missing,new[]{id}));
        var inverted=(JObject)parameters.DeepClone();inverted["bounds_min"]![0]=10;Reject(()=>MeshDrawParameters.Read(inverted,new[]{id}));
        var wrongBounds=(JObject)parameters.DeepClone();wrongBounds["bounds_max"]![0]=8;Reject(()=>MeshDrawParameters.Read(wrongBounds,new[]{id}).ValidateTile(id,tile));
        var mirrored=JObject.Parse("{\"mesh_draws\":[{\"blob_id\":1,\"root_from_mesh\":[-1,0,0,0,1,0,0,0,1,0,0,0]}]}");if(!MeshDrawParameters.Read(mirrored,new[]{1UL}).Draws[0].Mirrored)throw new Exception("Reflected affine sign lost");
        var collapsed=(JObject)mirrored.DeepClone();collapsed["mesh_draws"]![0]!["root_from_mesh"]=new JArray(new double[12]);if(MeshDrawParameters.Read(collapsed,new[]{1UL}).Draws[0].LinearRank!=0)throw new Exception("Valid zero-scale source transform rejected");
        var overflow=(JObject)mirrored.DeepClone();overflow["mesh_draws"]![0]!["root_from_mesh"]![0]=float.MaxValue;overflow["mesh_draws"]![0]!["root_from_mesh"]![9]=float.MaxValue;Reject(()=>MeshDrawParameters.Read(overflow,new[]{1UL}).ValidateTile(1,tile));
        Console.WriteLine("PASS: independent canonical MESH affine/u64 golden, legacy identity, singular/reflected nodes, bounds and malformed controls");
    }
}
