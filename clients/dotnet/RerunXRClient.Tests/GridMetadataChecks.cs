using Newtonsoft.Json.Linq;
using RerunXR.Client;

internal static class GridMetadataChecks
{
    static void Check(bool condition,string detail){if(!condition)throw new Exception(detail);}
    static void Reject(Action action,string detail){try{action();}catch(InvalidDataException){return;}throw new Exception(detail);}
    public static void Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/grids/analytic.json"));
        var entity=fixture["scene"]!.ToObject<SceneEntity>()!;
        var mesh=new MeshTile(Convert.FromHexString((string)fixture["mesh_frame_hex"]!));
        Check(mesh.Vertices==8&&mesh.Indices==36,"Independent analytical unit-cube MESH changed");
        var voxel=VoxelParameters.Read(entity.Parameters);voxel.ValidateReferences(entity.blob_ids);
        Check(voxel.Bricks.Length==2&&voxel.Bricks[0].BlobId==voxel.Bricks[1].BlobId,"Shared brick placement deduplicated geometry draw");
        var scene=new SceneState();scene.Apply(new SceneSnapshot{entities=new[]{entity}});
        var duplicate=(JObject)entity.Parameters.DeepClone();duplicate["bricks"]![1]!["coordinate"]=new JArray(0,0,0);
        Reject(()=>VoxelParameters.Read(duplicate),"Duplicate brick coordinate accepted");
        var invalid=(JObject)entity.Parameters.DeepClone();invalid["voxel_size"]=new JArray(0,1,1);
        Reject(()=>VoxelParameters.Read(invalid),"Zero voxel size accepted");
        invalid=(JObject)entity.Parameters.DeepClone();invalid["voxel_size"]=new JArray(1e30,1e30,1e30);invalid["bricks"]![1]!["coordinate"]=new JArray(int.MaxValue,0,0);
        Reject(()=>VoxelParameters.Read(invalid),"Overflowing transformed voxel bounds accepted");
        invalid=(JObject)entity.Parameters.DeepClone();invalid["bounds_min"]=new JArray(-10,0,0);invalid["bounds_max"]=new JArray(10,1,1);
        Reject(()=>VoxelParameters.Read(invalid),"Exact bounds outside conservative brick envelope accepted");
        Reject(()=>voxel.ValidateReferences(new ulong[]{41001,41002}),"Undrawn extra voxel resource accepted");
        // Exercise Newtonsoft's real BigInteger path, not only a constructed ulong JValue.
        var maximum=JObject.Parse("{\"root_from_grid\":[1,0,0,0,1,0,0,0,1,0,0,0],\"voxel_size\":[1,1,1],\"bricks\":[{\"blob_id\":18446744073709551615,\"coordinate\":[0,0,0]}]}");
        VoxelParameters.Read(maximum).ValidateReferences(new[]{ulong.MaxValue});
        var quad=new JArray(new JArray(0,1,0),new JArray(1,1,0),new JArray(1,0,0),new JArray(0,0,0));
        var grid=new JObject{["quad"]=quad,["opacity"]=.5,["draw_order"]=double.MaxValue};
        Reject(()=>GridParameters.Read(grid,new ulong[]{11}),"Unrepresentable GridMap draw order accepted");
        grid["draw_order"]=1e20;
        var single=GridParameters.Read(grid,new ulong[]{11});Check(single.Tiles.Length==1&&single.Tiles[0].UvRect.SequenceEqual(new[]{0f,0f,1f,1f}),"Legacy single-quad map changed");
        grid["tiles"]=new JArray(new JObject{["blob_id"]=11,["quad"]=quad.DeepClone(),["uv_rect"]=new JArray(.1,.2,.9,.8)},new JObject{["blob_id"]=12,["quad"]=quad.DeepClone(),["uv_rect"]=new JArray(0,0,1,1)});
        Check(GridParameters.Read(grid,new ulong[]{11,12}).Tiles.Length==2,"Tiled GridMap metadata missing");
        Reject(()=>GridParameters.Read(grid,new ulong[]{11}),"Undeclared GridMap tile accepted");
        grid["tiles"]![0]!["uv_rect"]=new JArray(0,0,1.01,1);
        Reject(()=>GridParameters.Read(grid,new ulong[]{11,12}),"Out-of-bounds cropped UV accepted");
        var broken=new SceneEntity{entity_idx=entity.entity_idx,kind="voxel_grid",blob_ids=entity.blob_ids,Parameters=duplicate};
        Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{broken}}),"Malformed voxel scene published");
        Check(scene.Entities.Count==1&&ReferenceEquals(scene.Entities[entity.Key],entity),"Failed grid scene transaction mutated prior state");
        Console.WriteLine("PASS: independent voxel geometry, shared placements, full-u64 references, transformed bounds, tiled GridMap validation and scene rollback");
    }
}
