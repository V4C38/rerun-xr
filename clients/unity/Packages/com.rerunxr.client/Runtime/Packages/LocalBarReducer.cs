#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>The native bar reducer: original indices, negative widths, and per-pixel extrema.</summary>
    public static class LocalBarReducer
    {
        public readonly struct Bar
        {
            public readonly uint SourceIndex;
            public readonly double Left,Width,Value;
            public Bar(uint index,double left,double width,double value){SourceIndex=index;Left=left;Width=width;Value=value;}
            public bool Valid=>Finite(Left)&&Finite(Width)&&Finite(Value)&&Finite(Left+Width*.5)&&Finite(Left+Width);
        }
        struct Extrema
        {
            public Bar Min,Max;
            public uint Count;
            public void Include(Bar bar){if(Count==0||Lower(bar,Min))Min=bar;if(Count==0||Higher(bar,Max))Max=bar;Count++;}
            public void Combine(Extrema other){if(other.Count==0)return;if(Count==0||Lower(other.Min,Min))Min=other.Min;if(Count==0||Higher(other.Max,Max))Max=other.Max;Count=checked(Count+other.Count);}
        }
        static bool Finite(double n)=>!double.IsNaN(n)&&!double.IsInfinity(n);
        static bool Lower(Bar a,Bar b)=>a.Value<b.Value||a.Value==b.Value&&a.SourceIndex<b.SourceIndex;
        static bool Higher(Bar a,Bar b)=>a.Value>b.Value||a.Value==b.Value&&a.SourceIndex<b.SourceIndex;
        static void Update(Extrema[] tree,int node,int lo,int hi,int start,int end,Bar bar)
        {
            if(start<=lo&&hi<=end){tree[node].Include(bar);return;}
            int mid=(lo+hi)/2;if(start<=mid)Update(tree,node*2,lo,mid,start,end,bar);if(end>mid)Update(tree,node*2+1,mid+1,hi,start,end,bar);
        }
        static void Leaves(Extrema[] tree,int node,int lo,int hi,Extrema inherited,Extrema[] output)
        {
            inherited.Combine(tree[node]);if(lo==hi){output[lo]=inherited;return;}int mid=(lo+hi)/2;Leaves(tree,node*2,lo,mid,inherited,output);Leaves(tree,node*2+1,mid+1,hi,inherited,output);
        }
        static JObject Json(Bar bar)=>new JObject{["source_index"]=bar.SourceIndex,["left"]=bar.Left,["width"]=bar.Width,["value"]=bar.Value};
        public static JObject Reduce(IEnumerable<Bar> source,int sourceCount,double start,double end,int pixels,CancellationToken cancellation=default)
        {
            if(sourceCount<0||sourceCount>1000000||pixels<1||pixels>1024||!Finite(start)||!Finite(end)||start>=end||!Finite(end-start))throw new ArgumentOutOfRangeException(nameof(sourceCount));
            bool original=sourceCount<=1024&&sourceCount<=pixels*2;var bars=new JArray();var buckets=new JArray();var tree=new Extrema[pixels*4];int count=0,invalid=0;
            foreach(var bar in source){
                if((count&255)==0)cancellation.ThrowIfCancellationRequested();
                if(count>=sourceCount||bar.SourceIndex!=(uint)count)throw new InvalidDataException("Bar source cardinality/order mismatch");count++;
                if(!bar.Valid){invalid++;continue;}
                double left=Math.Min(bar.Left,bar.Left+bar.Width),right=Math.Max(bar.Left,bar.Left+bar.Width);
                if(right<start||left>end)continue;if(original){bars.Add(Json(bar));continue;}
                int Pixel(double x)=>(int)Math.Max(0,Math.Min(pixels-1,Math.Floor((x-start)/(end-start)*pixels)));
                Update(tree,1,0,pixels-1,Pixel(Math.Max(left,start)),Pixel(Math.Min(right,end)),bar);
            }
            cancellation.ThrowIfCancellationRequested();if(count!=sourceCount)throw new InvalidDataException("Bar vector cardinality differs from declared source");
            if(!original){
                var output=new Extrema[pixels];Leaves(tree,1,0,pixels-1,default,output);var records=new SortedDictionary<uint,Bar>();
                for(int i=0;i<pixels;i++){var bucket=output[i];if(bucket.Count==0)continue;records[bucket.Min.SourceIndex]=bucket.Min;records[bucket.Max.SourceIndex]=bucket.Max;buckets.Add(new JObject{["pixel"]=i,["minimum"]=bucket.Min.SourceIndex,["maximum"]=bucket.Max.SourceIndex,["source_bars"]=bucket.Count});}
                foreach(var bar in records.Values)bars.Add(Json(bar));
            }
            return new JObject{["bars"]=bars,["buckets"]=buckets,["source_count"]=sourceCount,["invalid_count"]=invalid,["pixel_budget"]=pixels,["density_method"]=original?"all original bars":"visible pixel minimum/maximum"};
        }
    }
}
