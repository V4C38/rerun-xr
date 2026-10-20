#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class VoxelParameters
    {
        public sealed class Brick { public ulong BlobId; public int[] Coordinate=Array.Empty<int>(); }
        public double[] RootFromGrid=Array.Empty<double>(),VoxelSize=Array.Empty<double>();
        public double[] BoundsMin=Array.Empty<double>(),BoundsMax=Array.Empty<double>();
        public float Opacity;
        public Brick[] Bricks=Array.Empty<Brick>();
        internal static double[] Numbers(JToken? token,int count)
        {
            if(!(token is JArray array)||array.Count!=count)throw new InvalidDataException("Invalid grid numeric field cardinality");
            var result=new double[count];
            for(int i=0;i<count;i++)
            {
                if(array[i].Type!=JTokenType.Float&&array[i].Type!=JTokenType.Integer)throw new InvalidDataException("Grid field must be numeric");
                if(!double.TryParse(array[i].ToString(Formatting.None),NumberStyles.Float,CultureInfo.InvariantCulture,out var number)||double.IsNaN(number)||double.IsInfinity(number)||Math.Abs(number)>float.MaxValue)throw new InvalidDataException("Grid field exceeds renderer precision/range");
                result[i]=number;
            }
            return result;
        }
        internal static float Uniform(JObject value,string name,float fallback){var token=value[name];return token==null?fallback:(float)Numbers(new JArray(token),1)[0];}
        public static VoxelParameters Read(JObject value)
        {
            var result=new VoxelParameters { RootFromGrid=Numbers(value["root_from_grid"],12),VoxelSize=Numbers(value["voxel_size"],3),Opacity=Uniform(value,"opacity",1) };
            if(result.VoxelSize.Any(size=>size<=0)||result.Opacity<0||result.Opacity>1)throw new InvalidDataException("Invalid voxel size/opacity");
            if(!(value["bricks"] is JArray bricks)||bricks.Count>65536)throw new InvalidDataException("Invalid voxel brick list");
            var coordinates=new HashSet<string>();var parsed=new List<Brick>(bricks.Count);
            var minimum=new[]{double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity};var maximum=new[]{double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity};
            foreach(var item in bricks)
            {
                if(!(item is JObject brick))throw new InvalidDataException("Invalid voxel brick");
                var id=StrictJson.Unsigned64(brick["blob_id"]);if(id==0)throw new InvalidDataException("Voxel blob ID must be nonzero");
                if(!(brick["coordinate"] is JArray coordinate)||coordinate.Count!=3)throw new InvalidDataException("Invalid voxel brick coordinate");
                var position=new int[3];
                for(int axis=0;axis<3;axis++)if(coordinate[axis].Type!=JTokenType.Integer||!int.TryParse(coordinate[axis].ToString(Formatting.None),NumberStyles.Integer,CultureInfo.InvariantCulture,out position[axis]))throw new InvalidDataException("Voxel coordinate must be int32");
                if(!coordinates.Add(string.Join(",",position)))throw new InvalidDataException("Duplicate voxel brick placement");
                // Validate the complete 32-cell brick extent in double before the GPU's
                // single-precision matrix path; this also protects culling Bounds.
                for(int corner=0;corner<8;corner++)for(int row=0;row<3;row++)
                {
                    double point=result.RootFromGrid[9+row];
                    for(int axis=0;axis<3;axis++)point+=result.RootFromGrid[axis*3+row]*result.VoxelSize[axis]*((double)position[axis]*32+((corner&(1<<axis))==0?0:32));
                    if(double.IsNaN(point)||double.IsInfinity(point)||Math.Abs(point)>float.MaxValue)throw new InvalidDataException("Voxel bounds exceed renderer coordinate range");
                    minimum[row]=Math.Min(minimum[row],point);maximum[row]=Math.Max(maximum[row],point);
                }
                parsed.Add(new Brick { BlobId=id,Coordinate=position });
            }
            result.Bricks=parsed.ToArray();
            if(value["bounds_min"]!=null||value["bounds_max"]!=null)
            {
                result.BoundsMin=Numbers(value["bounds_min"],3);result.BoundsMax=Numbers(value["bounds_max"],3);
                for(int axis=0;axis<3;axis++)
                {
                    if(result.BoundsMin[axis]>result.BoundsMax[axis])throw new InvalidDataException("Voxel exact bounds are inverted");
                    var tolerance=1e-5*Math.Max(1,Math.Max(Math.Abs(minimum[axis]),Math.Abs(maximum[axis])));
                    if(bricks.Count>0&&(result.BoundsMin[axis]<minimum[axis]-tolerance||result.BoundsMax[axis]>maximum[axis]+tolerance))throw new InvalidDataException("Voxel exact bounds escape brick geometry envelope");
                }
            }
            return result;
        }
        public void ValidateReferences(IEnumerable<ulong> blobs)
        {
            var declared=new HashSet<ulong>(blobs);
            if(!declared.SetEquals(Bricks.Select(brick=>brick.BlobId)))throw new InvalidDataException("Voxel MESH references differ from declared resources");
        }
    }
    public sealed class GridParameters
    {
        public sealed class Tile { public ulong BlobId;public double[][] Quad=Array.Empty<double[]>();public float[] UvRect=Array.Empty<float>(); }
        public double[][] Quad=Array.Empty<double[]>();public float Opacity,DrawOrder;public float? DepthOffset;public int FilterMin,FilterMag;
        public Tile[] Tiles=Array.Empty<Tile>();
        static double[][] Corners(JToken? token)
        {
            if(!(token is JArray corners)||corners.Count!=4)throw new InvalidDataException("GridMap requires four quad corners");
            return corners.Select(corner=>VoxelParameters.Numbers(corner,3)).ToArray();
        }
        public static GridParameters Read(JObject value,IEnumerable<ulong> references)
        {
            var ids=new HashSet<ulong>(references);
            var result=new GridParameters { Quad=Corners(value["quad"]),Opacity=VoxelParameters.Uniform(value,"opacity",1),DrawOrder=VoxelParameters.Uniform(value,"draw_order",-10),FilterMin=Filter(value["filter_min"],2),FilterMag=Filter(value["filter_mag"],1) };
            if(result.Opacity<0||result.Opacity>1)throw new InvalidDataException("Invalid GridMap opacity");
            if(value["depth_offset"]!=null){var offset=VoxelParameters.Uniform(value,"depth_offset",0);if(Math.Abs(offset)>65536)throw new InvalidDataException("GridMap depth rank exceeds visible-entity bound");result.DepthOffset=offset;}
            if(value["tiles"] is JToken token)
            {
                if(!(token is JArray tiles)||tiles.Count==0||tiles.Count>65536)throw new InvalidDataException("Invalid GridMap tile list");
                result.Tiles=tiles.Select(item=>
                {
                    if(!(item is JObject tile))throw new InvalidDataException("Invalid GridMap tile");
                    var id=StrictJson.Unsigned64(tile["blob_id"]);if(id==0||!ids.Contains(id))throw new InvalidDataException("Undeclared GridMap IMG tile");
                    var uv=VoxelParameters.Numbers(tile["uv_rect"],4);
                    if(uv.Any(v=>v<0||v>1)||uv[0]>=uv[2]||uv[1]>=uv[3])throw new InvalidDataException("Invalid GridMap cropped UV");
                    return new Tile { BlobId=id,Quad=Corners(tile["quad"]),UvRect=uv.Select(v=>(float)v).ToArray() };
                }).ToArray();
            }
            else
            {
                if(ids.Count!=1||ids.Contains(0))throw new InvalidDataException("Single GridMap quad requires one IMG");
                result.Tiles=new[]{new Tile{BlobId=ids.Single(),Quad=result.Quad,UvRect=new[]{0f,0f,1f,1f}}};
            }
            if(!new HashSet<ulong>(result.Tiles.Select(tile=>tile.BlobId)).SetEquals(ids))throw new InvalidDataException("GridMap tile references differ from declared IMG resources");
            return result;
        }
        static int Filter(JToken? token,int fallback)
        {
            if(token==null)return fallback;
            if(token.Type!=JTokenType.Integer||!int.TryParse(token.ToString(Formatting.None),out var value)||(value!=1&&value!=2))throw new InvalidDataException("Unknown GridMap filter");return value;
        }
    }
}
