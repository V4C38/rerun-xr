#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Strict view-local tensor selection and scalar styling.</summary>
    public sealed class TensorParameters
    {
        public static readonly string[] Palettes={"Grayscale","Inferno","Magma","Plasma","Turbo","Viridis","CyanToYellow","Spectral","Twilight","RvizMap","RvizCostmap","Costmap"};
        public JObject Raw {get;}
        public JArray Dimensions {get;}
        public JObject Selection {get;}
        public int Width {get;}
        public int Height {get;}
        public int Colormap {get;}
        public int Filter {get;}
        public float Gamma {get;}
        public float Low {get;}
        public float High {get;}
        public bool Static {get;}
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        static long Integer(JToken? v){if(v?.Type!=JTokenType.Integer)throw new InvalidDataException("Tensor integer metadata required");return v.Value<long>();}
        static float Number(JToken? v){if(v==null||(v.Type!=JTokenType.Integer&&v.Type!=JTokenType.Float))throw new InvalidDataException("Tensor numeric metadata required");var value=v.Value<float>();if(!Finite(value))throw new InvalidDataException("Tensor finite metadata required");return value;}
        public TensorParameters(JObject raw)
        {
            try {
            Raw=(JObject)raw.DeepClone();
            if(!(raw["dimensions"] is JArray dimensions)||dimensions.Count<1||dimensions.Count>32||!(raw["selection"] is JObject selection))throw new InvalidDataException("Invalid Tensor shape/selection");
            Dimensions=(JArray)dimensions.DeepClone();Selection=(JObject)selection.DeepClone();
            foreach(var d in Dimensions){if(Integer(d["size"])<1||d["name"]?.Type!=JTokenType.Null&&d["name"]!=null&&(d["name"]!.Type!=JTokenType.String||d["name"]!.Value<string>()!.Length>1024))throw new InvalidDataException("Invalid Tensor dimension");}
            int Axis(string name){var axis=Selection[name];if(axis==null||axis.Type==JTokenType.Null)return -1;if(!(axis is JObject)||axis["invert"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid Tensor axis");var index=Integer(axis["dimension"]);if(index<0||index>=Dimensions.Count)throw new InvalidDataException("Tensor axis outside shape");return (int)index;}
            int w=Axis("width"),h=Axis("height");if(w<0&&h<0||w>=0&&w==h)throw new InvalidDataException("Invalid Tensor display axes");
            if(!(Selection["indices"]is JObject indices)||!(Selection["sliders"]is JArray sliders))throw new InvalidDataException("Missing Tensor selectors");
            foreach(var pair in indices){if(!int.TryParse(pair.Key,out var d)||d<0||d>=Dimensions.Count||d==w||d==h||Integer(pair.Value)<0||Integer(pair.Value)>=Integer(Dimensions[d]["size"]))throw new InvalidDataException("Invalid Tensor index");}
            for(int d=0;d<Dimensions.Count;d++)if(d!=w&&d!=h&&indices[d.ToString()]==null)throw new InvalidDataException("Missing Tensor selected index");
            var sliderDimensions=sliders.Select(Integer).ToArray();if(sliderDimensions.Distinct().Count()!=sliderDimensions.Length||sliderDimensions.Any(d=>d<0||d>=Dimensions.Count||d==w||d==h))throw new InvalidDataException("Invalid Tensor sliders");
            long sw=w<0?1:Integer(Dimensions[w]["size"]),sh=h<0?1:Integer(Dimensions[h]["size"]);
            if(Integer(Selection["source_width"])!=sw||Integer(Selection["source_height"])!=sh)throw new InvalidDataException("Tensor slice dimensions disagree");
            Width=checked((int)Integer(raw["width"]));Height=checked((int)Integer(raw["height"]));if(Width<1||Height<1||Width>4096||Height>4096||Width*Height>921600||Width>sw||Height>sh)throw new InvalidDataException("Invalid Tensor delivered dimensions");
            if(!(raw["value_range"]is JArray range)||range.Count!=2)throw new InvalidDataException("Invalid Tensor range");Low=Number(range[0]);High=Number(range[1]);if(Low==High)throw new InvalidDataException("Tensor range collapsed on GPU");
            if(raw["value_range_override"]!=null&&raw["value_range_override"]!.Type!=JTokenType.Null){if(!(raw["value_range_override"]is JArray authored)||authored.Count!=2||Number(authored[0])!=Low||Number(authored[1])!=High)throw new InvalidDataException("Tensor range override differs from actual display range");}
            Gamma=Number(raw["gamma"]);if(Gamma<.01f||Gamma>100)throw new InvalidDataException("Invalid Tensor gamma");
            Colormap=Array.IndexOf(Palettes,(string?)raw["colormap"])+1;Filter=Array.IndexOf(new[]{"Nearest","Linear","Bicubic"},(string?)raw["filter"])+1;if(Colormap<1||Filter<1)throw new InvalidDataException("Invalid Tensor style");
            if(raw["static_data"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid Tensor sample lifetime");Static=raw["static_data"]!.Value<bool>();
            }catch(Exception error) when(error is Newtonsoft.Json.JsonException||error is OverflowException||error is FormatException||error is ArgumentException){throw new InvalidDataException("Invalid Tensor metadata",error);}
        }
        public void Validate(ScalarImageTile tile){if(Width!=tile.Width||Height!=tile.Height)throw new InvalidDataException("Tensor scalar resource differs from metadata");}
        public JObject Controls()
        {
            var selection=(JObject)Selection.DeepClone();selection.Remove("source_width");selection.Remove("source_height");
            return new JObject{["selection"]=selection,["colormap"]=Raw["colormap"]!.DeepClone(),["gamma"]=Gamma,["filter"]=Raw["filter"]!.DeepClone(),["value_range"]=Raw["value_range_override"]?.DeepClone()??JValue.CreateNull()};
        }
    }
}
