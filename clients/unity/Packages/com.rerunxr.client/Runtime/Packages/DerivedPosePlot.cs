#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Packages
{
    /// <summary>Explicitly derived translations from bounded, inventory-verified recorded poses.</summary>
    public sealed class DerivedPosePlot
    {
        readonly LocalPlotSample[][] axes;
        public int SampleCount=>axes[0].Length;
        public const uint ViewId=4;
        public DerivedPosePlot(JObject source){
            if((int?)source["schema"]!=1||(bool?)source["derived"]!=true||(string?)source["timeline"]!="time"||(string?)source["unit"]!="m"||(string?)source["entity_path"]!="/world/camera_lowres"||(string?)source["source_sha256"]!="3460e6d41abaf6f65800d93b99cd9c78f86256f66a4a124acaa9c3275f9222a0")throw new InvalidDataException("Invalid derived camera plot provenance");
            if(source["samples"] is not JArray rows||rows.Count<2||rows.Count>4096)throw new InvalidDataException("Camera plot sample bound");
            axes=new LocalPlotSample[3][];for(int axis=0;axis<3;axis++)axes[axis]=new LocalPlotSample[rows.Count];
            long previous=long.MinValue;
            for(int i=0;i<rows.Count;i++){
                if(!long.TryParse((string?)rows[i]["t"],System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out long t))throw new InvalidDataException("Camera plot time");if(i>0&&t<=previous)throw new InvalidDataException("Camera plot clock order");
                if(rows[i]["xyz"] is not JArray xyz||xyz.Count!=3)throw new InvalidDataException("Camera translation shape");
                for(int axis=0;axis<3;axis++){double value=(double)xyz[axis];if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)throw new InvalidDataException("Camera translation is not finite");axes[axis][i]=new LocalPlotSample(t,value,breakBefore:i==0||t-previous>500000000);}
                previous=t;
            }
        }
        public LocalPlotFrame Query(long start,long end,uint pixels){
            var channels=new JArray();var series=new SeriesData[3];var colors=new[]{new[]{237,105,128,255},new[]{114,204,120,255},new[]{105,163,255,255}};
            for(int axis=0;axis<3;axis++){
                series[axis]=LocalPlotReducer.Reduce((uint)axis,axes[axis],start,end,pixels,PlotAggregation.Off);
                channels.Add(new JObject{{"series_idx",axis},{"entity_idx",9},{"entity_path","/world/camera_lowres"},{"column",axis},{"source_kind","derived_pose"},{"style",new JObject{{"name",new[]{"X","Y","Z"}[axis]},{"unit","m"},{"width",1.5},{"marker_size",3},{"visible",true},{"points",false},{"interpolation",1},{"marker",1},{"aggregation",1},{"rgba",new JArray(colors[axis])}}}});
            }
            return new LocalPlotFrame(ViewId,start,end,series,channels,new[]{"Derived from recorded camera poses · root RFU"});
        }
    }
}
