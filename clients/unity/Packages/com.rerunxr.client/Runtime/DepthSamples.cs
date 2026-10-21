#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>One source identity with independent bounded sample draws. Resources remain
    /// shared even when identical scalar bytes occur in several original recording rows.</summary>
    public readonly struct DepthSampleKey:IEquatable<DepthSampleKey>
    {
        public readonly PresentationKey Entity;public readonly int Ordinal;
        public DepthSampleKey(PresentationKey entity,int ordinal){Entity=entity;Ordinal=ordinal;}
        public bool Equals(DepthSampleKey other)=>Entity.Equals(other.Entity)&&Ordinal==other.Ordinal;
        public override bool Equals(object? value)=>value is DepthSampleKey key&&Equals(key);
        public override int GetHashCode()=>unchecked(Entity.GetHashCode()*397^Ordinal);
    }
    public sealed class DepthSample
    {
        public readonly ulong Blob;public readonly long SampleTime;public readonly JObject Parameters;
        public DepthSample(ulong blob,long sampleTime,JObject parameters){Blob=blob;SampleTime=sampleTime;Parameters=parameters;}
        public SceneEntity Entity(SceneEntity source)=>new SceneEntity{view_id=source.view_id,entity_idx=source.entity_idx,kind="depth",blob_ids=new[]{Blob},resource_blob_ids=source.resource_blob_ids,Parameters=Parameters};
    }
    public static class DepthSamples
    {
        public const int Maximum=4096;
        public static IReadOnlyList<DepthSample> Read(SceneEntity entity)
        {
            if(entity.Parameters["depth_samples"]==null){if(entity.blob_ids.Length!=1)throw new InvalidDataException("Depth presentation needs one DPTH blob");return new[]{new DepthSample(entity.blob_ids[0],(long?)entity.Parameters["sample_time"]??0,entity.Parameters)};}
            if(!(entity.Parameters["depth_samples"] is JArray samples)||samples.Count==0||samples.Count>Maximum)throw new InvalidDataException("Invalid grouped depth samples");
            var common=new JObject(entity.Parameters.Properties().Where(property=>property.Name!="depth_samples").Select(property=>new JProperty(property.Name,property.Value.DeepClone())));
            long expanded=(long)common.ToString(Newtonsoft.Json.Formatting.None).Length*2*samples.Count;foreach(var row in samples)expanded+=row.ToString(Newtonsoft.Json.Formatting.None).Length*2L;if(expanded>16*1024*1024)throw new InvalidDataException("Grouped depth metadata exceeds16MiBexpanded admission");
            var result=new List<DepthSample>(samples.Count);var referenced=new HashSet<ulong>();long? previous=null;
            foreach(var sample in samples){if(!(sample is JObject row)||row["sample_time"]?.Type!=JTokenType.Integer||!(row["projection"] is JObject projection))throw new InvalidDataException("Invalid depth sample metadata");
                var time=row["sample_time"]!.Value<long>();if(previous.HasValue&&time<previous.Value)throw new InvalidDataException("Depth samples are not in source order");previous=time;
                var id=StrictJson.Unsigned64(row["blob_id"]??throw new InvalidDataException("Missing depth sample resource"));if(!entity.blob_ids.Contains(id))throw new InvalidDataException("Undeclared depth sample resource");referenced.Add(id);
                var parameters=(JObject)common.DeepClone();parameters.Merge(projection,new Newtonsoft.Json.Linq.JsonMergeSettings{MergeArrayHandling=MergeArrayHandling.Replace,MergeNullValueHandling=MergeNullValueHandling.Merge});parameters["sample_time"]=time;
                _=DepthProjection.Read(parameters);if(parameters["color_blob_id"] is JToken color&&color.Type!=JTokenType.Null&&!entity.resource_blob_ids.Contains(StrictJson.Unsigned64(color)))throw new InvalidDataException("Undeclared depth sample color resource");
                result.Add(new DepthSample(id,time,parameters));
            }
            if(!referenced.SetEquals(entity.blob_ids))throw new InvalidDataException("Unused grouped depth resources");return result;
        }
    }
}
