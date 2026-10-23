#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RerunXR.Client.Packages
{
    public enum PlotAggregation : byte { Off=1,Average=2,Max=3,Min=4,MinMax=5,MinMaxAverage=6 }
    public readonly struct LocalPlotSample
    {
        public long Time { get; }
        public double Value { get; }
        public double? Variance { get; }
        public bool BreakBefore { get; }
        public LocalPlotSample(long time,double value,double? variance=null,bool breakBefore=false)
        {Time=time;Value=value;Variance=variance;BreakBefore=breakBefore;}
    }
    /// <summary>Portable equivalent of the pinned host rich-series reducer: absolute integer buckets,
    /// authored aggregation, independent envelope/trace, uncertainty and source gaps.</summary>
    public static class LocalPlotReducer
    {
        static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value)&&!float.IsInfinity((float)value);
        static double Variance(LocalPlotSample sample)=>sample.Variance.HasValue&&!double.IsNaN(sample.Variance.Value)&&!double.IsInfinity(sample.Variance.Value)&&sample.Variance.Value>=0?sample.Variance.Value:0;
        public static SeriesData Reduce(uint id,IReadOnlyList<LocalPlotSample> samples,long start,long end,uint pixels,PlotAggregation policy)
        {
            if(start>end||pixels<1||pixels>4096||(byte)policy<1||(byte)policy>6)throw new ArgumentOutOfRangeException(nameof(start));
            if(samples.Count>1000000)throw new InvalidDataException("Excessive plot source rows");
            for(int i=1;i<samples.Count;i++)if(samples[i-1].Time>samples[i].Time)throw new InvalidDataException("Unordered plot source rows");
            var times=new List<long>();var values=new List<float>();var minValues=new List<float>();var maxValues=new List<float>();var breaks=new List<bool>();
            bool hasBand=samples.Any(s=>s.Variance.HasValue);var bandLow=new List<float>();var bandHigh=new List<float>();
            decimal span=(decimal)end-start;decimal width=Math.Max(1,decimal.Floor((span+pixels-1)/pixels));
            void Push(long time,double value,double min,double max,double variance,bool gap)
            {
                if(times.Count>=65536)throw new InvalidDataException("Authored plot policy exceeds 65536 visible samples; narrow the window");
                if(!Finite(value)||!Finite(min)||!Finite(max))throw new InvalidDataException("Plot aggregate is outside finite display range");
                double sigma=Math.Sqrt(variance),low=value-sigma,high=value+sigma;
                if(hasBand&&(!Finite(low)||!Finite(high)))throw new InvalidDataException("Measurement uncertainty exceeds finite display range");
                times.Add(time);values.Add((float)value);minValues.Add((float)min);maxValues.Add((float)max);breaks.Add(gap);
                if(hasBand){bandLow.Add((float)low);bandHigh.Add((float)high);}
            }
            bool broken=true;int begin=0;
            while(begin<samples.Count)
            {
                var first=samples[begin];
                if(first.Time<start||first.Time>end){begin++;continue;}
                if(!Finite(first.Value)){broken=true;begin++;continue;}
                decimal bucket=decimal.Floor((decimal)first.Time/width);int next=begin+1;
                if(policy!=PlotAggregation.Off)while(next<samples.Count)
                {
                    var sample=samples[next];
                    if(sample.Time>end||sample.BreakBefore||!Finite(sample.Value)||decimal.Floor((decimal)sample.Time/width)!=bucket)break;
                    next++;
                }
                var min=first;var max=first;double mean=0,variance=0;int count=next-begin;
                for(int i=begin;i<next;i++)
                {
                    var sample=samples[i];if(sample.Value<min.Value)min=sample;if(sample.Value>max.Value)max=sample;
                    mean+=sample.Value/count;variance+=Variance(sample)/count;
                }
                bool gap=broken||first.BreakBefore;
                switch(policy)
                {
                    case PlotAggregation.Off:Push(first.Time,first.Value,first.Value,first.Value,Variance(first),gap);break;
                    case PlotAggregation.Average:Push(first.Time,mean,min.Value,max.Value,variance,gap);break;
                    case PlotAggregation.Min:Push(first.Time,min.Value,min.Value,max.Value,Variance(min),gap);break;
                    case PlotAggregation.Max:Push(first.Time,max.Value,min.Value,max.Value,Variance(max),gap);break;
                    case PlotAggregation.MinMax:
                        Push(first.Time,min.Value,min.Value,max.Value,Variance(min),gap);
                        if(count>1)Push(first.Time,max.Value,min.Value,max.Value,Variance(max),false);break;
                    case PlotAggregation.MinMaxAverage:Push(first.Time,min.Value/2+max.Value/2,min.Value,max.Value,Variance(min)/2+Variance(max)/2,gap);break;
                }
                broken=false;begin=next;
            }
            if(times.Count!=0)
            {
                times[0]=samples.First(s=>s.Time>=start&&s.Time<=end&&Finite(s.Value)).Time;
                times[times.Count-1]=samples.Last(s=>s.Time>=start&&s.Time<=end&&Finite(s.Value)).Time;
            }
            return new SeriesData{SeriesIndex=id,Times=times.ToArray(),Values=values.ToArray(),Min=minValues.ToArray(),Max=maxValues.ToArray(),Breaks=breaks.ToArray(),BandLow=hasBand?bandLow.ToArray():null,BandHigh=hasBand?bandHigh.ToArray():null};
        }
    }
}
