#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed class MeshDraw
    {
        public ulong BlobId { get; }
        /// <summary>Column-major 3x4 affine: three basis columns, then translation.</summary>
        public double[] RootFromMesh { get; }
        public int LinearRank { get; }
        public PoseDrawParameters? Poses {get;}
        public double[]? GeometryFromMesh {get;}
        public string? RateClass {get;}
        public bool Mirrored { get; }
        internal MeshDraw(ulong id,double[] affine,PoseDrawParameters? poses=null,double[]? geometryFromMesh=null,string? rateClass=null)
        {
            BlobId=id;RootFromMesh=affine;Poses=poses;GeometryFromMesh=geometryFromMesh;RateClass=rateClass;
            var a=affine;
            var determinant=a[0]*(a[4]*a[8]-a[7]*a[5])-a[3]*(a[1]*a[8]-a[7]*a[2])+a[6]*(a[1]*a[5]-a[4]*a[2]);
            Mirrored=determinant<0;
            // Rank-two flattening is a meaningful surface. Rank-zero/one placements
            // remain valid source transforms but have no rasterizable triangle area.
            if(determinant!=0)LinearRank=3;
            else {
                var rank=0;
                for(var i=0;i<9;i++)if(a[i]!=0){rank=1;break;}
                for(var x=0;x<3;x++)for(var y=x+1;y<3;y++)for(var u=0;u<3;u++)for(var v=u+1;v<3;v++)
                    if(a[x*3+u]*a[y*3+v]-a[x*3+v]*a[y*3+u]!=0)rank=2;
                LinearRank=rank;
            }
        }
    }
    /// <summary>Typed canonical-mesh placements; legacy world-baked meshes use identity.</summary>
    public sealed class MeshDrawParameters
    {
        public const int MaximumDraws=32768;
        public IReadOnlyList<MeshDraw> Draws { get; }
        public bool HasExplicitDraws { get; }
        public double[]? BoundsMin { get; }
        public double[]? BoundsMax { get; }
        public bool HasBounds => BoundsMin!=null;
        static readonly double[] Identity={1,0,0,0,1,0,0,0,1,0,0,0};
        MeshDrawParameters(List<MeshDraw> draws,bool explicitDraws,double[]? min,double[]? max)
        {Draws=draws;HasExplicitDraws=explicitDraws;BoundsMin=min;BoundsMax=max;}
        public static MeshDrawParameters Read(JObject parameters,IEnumerable<ulong> declaredBlobIds,IEnumerable<ulong>? resourceIds=null)
        {
            if(parameters==null || declaredBlobIds==null)throw new InvalidDataException("Missing mesh draw parameters");
            var declared=new HashSet<ulong>(declaredBlobIds);
            if(declared.Count>MaximumDraws)throw new InvalidDataException("Mesh geometry count exceeds draw admission bound");
            double[]? min=null,max=null;
            if(parameters.Property("bounds_min")!=null || parameters.Property("bounds_max")!=null){
                min=Numbers(parameters["bounds_min"],3);max=Numbers(parameters["bounds_max"],3);
                for(var i=0;i<3;i++)if(min[i]>max[i])throw new InvalidDataException("Inverted mesh bounds");
            }
            var draws=new List<MeshDraw>();var explicitDraws=parameters.Property("mesh_draws")!=null;
            if(explicitDraws){
                if(parameters["mesh_draws"] is not JArray values || values.Count>MaximumDraws)throw new InvalidDataException("Invalid mesh draw list");
                foreach(var value in values){
                    if(value is not JObject draw)throw new InvalidDataException("Invalid mesh draw record");
                    var id=StrictJson.Unsigned64(draw["blob_id"]);
                    if(!declared.Contains(id))throw new InvalidDataException("Mesh draw references undeclared geometry");
                    PoseDrawParameters? poses=null;double[]? node=null;
                    if(draw.Property("pose_blob_id")!=null){
                        if(draw.Property("root_from_geometry")==null||draw.Property("geometry_from_mesh")==null)throw new InvalidDataException("Posed mesh requires source root and node affine");
                        poses=PoseDrawParameters.Read(draw,resourceIds??Array.Empty<ulong>());node=Numbers(draw["geometry_from_mesh"],12);
                    }else if(draw.Property("root_from_geometry")!=null||draw.Property("geometry_from_mesh")!=null)throw new InvalidDataException("Mesh pose frames have no pose resource");
                    draws.Add(new MeshDraw(id,Numbers(draw["root_from_mesh"],12),poses,node,PoseDrawParameters.ReadRateClass(draw["rate_class"])));
                }
            }else foreach(var id in declared)draws.Add(new MeshDraw(id,(double[])Identity.Clone()));
            return new MeshDrawParameters(draws,explicitDraws,min,max);
        }
        static double[] Numbers(JToken? token,int count)
        {
            if(token is not JArray values || values.Count!=count)throw new InvalidDataException("Invalid mesh affine/bounds dimensions");
            var result=new double[count];
            for(var i=0;i<count;i++){
                if(values[i].Type!=JTokenType.Integer && values[i].Type!=JTokenType.Float)throw new InvalidDataException("Mesh affine/bounds must be numeric");
                double value;
                try{value=values[i].Value<double>();}catch(Exception error)when(error is OverflowException || error is FormatException || error is InvalidCastException){throw new InvalidDataException("Invalid mesh affine/bounds number",error);}
                if(double.IsNaN(value)||double.IsInfinity(value)||value>float.MaxValue||value< -float.MaxValue)throw new InvalidDataException("Mesh affine/bounds exceed render precision");
                result[i]=value;
            }
            return result;
        }
        /// <summary>Bounds are recording-space declarations, independent of presentation placement.</summary>
        public void ValidateTile(ulong id,MeshTile tile,Func<ulong,PoseWire?>? poseResource=null)
        {
            var local=new double[12];var rootPose=new double[12];var final=new double[12];
            foreach(var draw in Draws.Where(draw=>draw.BlobId==id)){
                PoseWire? poses=null;
                if(draw.Poses?.PoseBlobId is ulong poseId){poses=poseResource?.Invoke(poseId);if(poses==null)continue;draw.Poses.Validate(poses);}
                for(var poseIndex=0;poseIndex<Math.Max(1,poses?.Count??0);poseIndex++){
                    var matrix=draw.RootFromMesh;
                    if(poses!=null){
                        if(poses.Count>0)poses.Affine(poseIndex,local);else Array.Copy(PoseDrawParameters.Identity,local,12);
                        PoseDrawParameters.Compose(draw.Poses!.RootFromGeometry,local,rootPose);
                        PoseDrawParameters.Compose(rootPose,draw.GeometryFromMesh!,final);matrix=final;
                    }
                    for(var corner=0;corner<8;corner++){
                        var x=(corner&1)==0?tile.Min[0]:tile.Max[0];var y=(corner&2)==0?tile.Min[1]:tile.Max[1];var z=(corner&4)==0?tile.Min[2]:tile.Max[2];
                        for(var a=0;a<3;a++){
                            var value=matrix[a]*x+matrix[3+a]*y+matrix[6+a]*z+matrix[9+a];
                            if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new InvalidDataException("Transformed mesh exceeds render precision");
                            if(HasBounds){var tolerance=1e-6*Math.Max(1e-30,Math.Max(Math.Abs(value),Math.Max(Math.Abs(BoundsMin![a]),Math.Abs(BoundsMax![a]))));if(value<BoundsMin![a]-tolerance||value>BoundsMax![a]+tolerance)throw new InvalidDataException("Declared mesh bounds do not enclose transformed geometry");}
                        }
                    }
                }
            }
        }
    }
}
