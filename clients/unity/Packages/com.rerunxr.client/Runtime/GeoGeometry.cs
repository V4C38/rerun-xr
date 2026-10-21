#nullable enable
using System;
namespace RerunXR.Client
{
    /// <summary>Analytical clipping before float32 UI upload. Coordinates are panel pixels.</summary>
    public static class GeoGeometry
    {
        public static bool ClipLine(ref double ax,ref double ay,ref double bx,ref double by,double halfWidth,double halfHeight,double padding=0)
        {
            var dx=bx-ax;var dy=by-ay;double lo=0,hi=1;
            if(!Edge(-dx,ax+halfWidth+padding,ref lo,ref hi)||!Edge(dx,halfWidth+padding-ax,ref lo,ref hi)||!Edge(-dy,ay+halfHeight+padding,ref lo,ref hi)||!Edge(dy,halfHeight+padding-ay,ref lo,ref hi))return false;
            bx=ax+hi*dx;by=ay+hi*dy;ax+=lo*dx;ay+=lo*dy;return true;
        }
        static bool Edge(double p,double q,ref double lo,ref double hi){if(p==0)return q>=0;var r=q/p;if(p<0){if(r>hi)return false;if(r>lo)lo=r;}else{if(r<lo)return false;if(r<hi)hi=r;}return true;}
        public static double[][] Segment(GeoPanel panel,double[] a,double[] b)
        {
            var p=GeoProjection.Project(panel.Center,panel.Zoom,a);var q=GeoProjection.Project(panel.Center,panel.Zoom,b);var world=GeoProjection.WorldPixels(panel.Zoom);var dx=q[0]-p[0];dx=((dx+world*.5)%world+world)%world-world*.5;q[0]=p[0]+dx;return new[]{p,q};
        }
        /// <summary>Normalized implicit circle A*(x²+y²)+B*x+C*y+D. This preserves
        /// subpixel edges even when its original center lies millions of pixels outside the panel.</summary>
        public static double[] Circle(double x,double y,double radius,double halfWidth,double halfHeight)
        {
            if(!(radius>0)||double.IsInfinity(radius)||double.IsNaN(radius))throw new ArgumentOutOfRangeException(nameof(radius));
            var d=(x-radius)*(x+radius)+y*y;var scale=Math.Max(1,Math.Max(Math.Abs(d),Math.Max(2*Math.Abs(x)*halfWidth,Math.Max(2*Math.Abs(y)*halfHeight,halfWidth*halfWidth+halfHeight*halfHeight))));return new[]{1/scale,-2*x/scale,-2*y/scale,d/scale};
        }
    }
}
