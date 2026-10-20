#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public readonly struct DensityBin
    {
        public long Start { get; }
        public long End { get; }
        public ulong Count { get; }
        public DensityBin(long start, long end, ulong count) { Start=start;End=end;Count=count; }
    }
    /// <summary>Source-wide recorded-row counts. Inclusive i64 bins partition the recording.</summary>
    public sealed class TimelineDensity
    {
        public const int MaxBins=2048;
        public string Timeline { get; }
        public IReadOnlyList<DensityBin> Bins { get; }
        public ulong TotalCount { get; }
        public TimelineRange Bounds => new TimelineRange(Bins[0].Start,Bins[Bins.Count-1].End);
        TimelineDensity(string timeline,DensityBin[] bins,ulong total) {Timeline=timeline;Bins=Array.AsReadOnly(bins);TotalCount=total;}
        public static TimelineDensity Read(JObject message,TimelineDefinition definition)
        {
            if((string?)message["timeline"]!=definition.name || message["bins"] is not JArray raw || raw.Count<1 || raw.Count>MaxBins)
                throw new InvalidDataException("Invalid timeline density identity or bin count");
            var bins=new DensityBin[raw.Count];ulong total=0;
            try {
                for(var i=0;i<raw.Count;i++) {
                    if(raw[i] is not JObject value || value["t0"]?.Type!=JTokenType.Integer || value["t1"]?.Type!=JTokenType.Integer || value["count"]?.Type!=JTokenType.Integer)
                        throw new InvalidDataException("Density bin fields must be integers");
                    var start=value["t0"]!.Value<long>();var end=value["t1"]!.Value<long>();var count=value["count"]!.Value<ulong>();
                    if(start>end || (i>0 && (decimal)bins[i-1].End+1!=start))throw new InvalidDataException("Density bins must be ordered, contiguous and disjoint");
                    total=checked(total+count);bins[i]=new DensityBin(start,end,count);
                }
            } catch(OverflowException error) {throw new InvalidDataException("Density timestamp or count overflow",error);}
            return new TimelineDensity(definition.name,bins,total);
        }
    }
}
