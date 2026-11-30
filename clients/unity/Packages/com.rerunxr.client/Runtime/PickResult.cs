using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public enum PickPrimitiveKind { Point, Depth, Line, Mesh, Voxel, Instance, Volume }

    /// <summary>A resolved visible primitive. Position is in the recorded view.space_origin local frame,
    /// after removing Unity placement and inverse-transforming the recording root hit.</summary>
    public sealed class PickResult
    {
        public ulong RequestId { get; }
        public ulong OfferId {get;}
        public PresentationKey Key { get; }
        public string EntityPath { get; }
        public string SpaceOrigin { get; }
        public PickPrimitiveKind Kind { get; }
        public uint PrimitiveIndex { get; }
        public uint PoseIndex { get; }
        public ulong BlobId { get; }
        readonly double[] position;
        public double[] Position=>(double[])position.Clone();
        public double Distance { get; }
        public long SampleTime { get; }
        public PickResult(ulong requestId,PresentationKey key,string entityPath,string spaceOrigin,PickPrimitiveKind kind,uint primitiveIndex,uint poseIndex,ulong blobId,double[] position,double distance,long sampleTime,ulong offerId=0)
        {
            if(string.IsNullOrWhiteSpace(entityPath)||entityPath[0]!='/')throw new InvalidDataException("Pick entity path must be absolute");
            if(string.IsNullOrWhiteSpace(spaceOrigin)||spaceOrigin[0]!='/')throw new InvalidDataException("Pick space_origin must be absolute");
            if(position==null||position.Length!=3)throw new InvalidDataException("Pick position requires three coordinates");
            foreach(var value in position)if(double.IsNaN(value)||double.IsInfinity(value))throw new InvalidDataException("Pick position must be finite");
            if(double.IsNaN(distance)||double.IsInfinity(distance)||distance<0)throw new InvalidDataException("Pick ray distance must be finite and nonnegative");
            if(!Enum.IsDefined(typeof(PickPrimitiveKind),kind)||kind==PickPrimitiveKind.Volume)throw new InvalidDataException("Unknown pick primitive kind");
            RequestId=requestId;OfferId=offerId;Key=key;EntityPath=entityPath;SpaceOrigin=spaceOrigin;Kind=kind;PrimitiveIndex=primitiveIndex;PoseIndex=poseIndex;BlobId=blobId;this.position=(double[])position.Clone();Distance=distance;SampleTime=sampleTime;
        }
        public JObject SelectionRequest()=>new JObject{{"type","select_request"},{"request_id",RequestId},{"offer_id",OfferId},{"view_id",Key.ViewId},{"entity_idx",Key.EntityIndex},{"entity_path",EntityPath},{"space_origin",SpaceOrigin},{"sample_time",SampleTime},{"hit",new JObject{{"kind",Kind.ToString().ToLowerInvariant()},{"primitive_index",PrimitiveIndex},{"pose_index",PoseIndex},{"blob_id",BlobId},{"pos",new JArray(position)}}}};
        public JObject ClickWriteback()=>new JObject{{"type","writeback_request"},{"kind","click"},{"selection_request_id",RequestId},{"offer_id",OfferId}};
    }
}
