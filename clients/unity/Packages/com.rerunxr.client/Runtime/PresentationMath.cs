using System;
namespace RerunXR.Client
{
    public static class GrabMath
    {
        public static double SoftLimit(double value,double min,double max,double resistance)
        {
            if(double.IsNaN(value)||double.IsInfinity(value)||min<=0||max<min||resistance<=0)throw new ArgumentOutOfRangeException();
            var band=Math.Max(.000001,(max-min)*Math.Max(.001,resistance));
            var lowerBand=Math.Min(band,min*.5);
            return value<min?min-lowerBand*Math.Tanh((min-value)/lowerBand):value>max?max+band*Math.Tanh((value-max)/band):value;
        }
    }
    public readonly struct FilterVector
    {
        public readonly double X,Y,Z;
        public FilterVector(double x,double y,double z){X=x;Y=y;Z=z;}
    }
    /// <summary>Allocation-free, rotationally symmetric 1-euro positional filter.</summary>
    public sealed class OneEuroVectorFilter
    {
        FilterVector filtered,previous,derivative;
        double time;
        bool ready;
        public void Reset(){ready=false;}
        static double Alpha(double dt,double cutoff)=>1/(1+1/(2*Math.PI*Math.Max(.001,cutoff)*dt));
        static FilterVector Mix(FilterVector a,FilterVector b,double t)=>new FilterVector(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t,a.Z+(b.Z-a.Z)*t);
        public FilterVector Filter(double x,double y,double z,double now,double minCutoff,double beta,double derivativeCutoff)
        {
            var value=new FilterVector(x,y,z);
            if(!ready || now<time){ready=true;time=now;filtered=previous=value;derivative=default;return value;}
            var dt=now-time;if(dt<=0)return filtered;time=now;dt=Math.Max(.0001,Math.Min(.1,dt));
            derivative=Mix(derivative,new FilterVector((x-previous.X)/dt,(y-previous.Y)/dt,(z-previous.Z)/dt),Alpha(dt,derivativeCutoff));previous=value;
            var speed=Math.Sqrt(derivative.X*derivative.X+derivative.Y*derivative.Y+derivative.Z*derivative.Z);
            filtered=Mix(filtered,value,Alpha(dt,minCutoff+beta*speed));return filtered;
        }
    }
}
