#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class SplatParameters
    {
        public float[][] world_from_splats=Array.Empty<float[]>();
        public long source_splats;public int delivered_splats,rendered_splats,source_degree,delivered_degree;
        public long sample_time;public long? source_sample_time;public double source_hz,delivered_hz;
        public bool static_data;public string density_method="";public string? reason;
        static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        static bool Numeric(JToken v)=>v.Type==JTokenType.Integer||v.Type==JTokenType.Float;
        public static SplatParameters Read(JObject raw)
        {
            try{
                foreach(var name in new[]{"source_splats","delivered_splats","rendered_splats","source_degree","delivered_degree","sample_time"})if(raw[name]?.Type!=JTokenType.Integer)throw new InvalidDataException("Missing integer splat metadata: "+name);
                if(!(raw["world_from_splats"] is JArray poses)||poses.Count<1||poses.Count>32768)throw new InvalidDataException("Missing splat affine copies");
                foreach(var pose in poses){if(!(pose is JArray m)||m.Count!=16||!m.All(Numeric))throw new InvalidDataException("Invalid splat matrix type");}
                foreach(var name in new[]{"source_hz","delivered_hz"})if(raw[name]!=null&&!Numeric(raw[name]!))throw new InvalidDataException("Invalid splat rate type");
                if(raw["source_sample_time"]!=null&&raw["source_sample_time"]!.Type!=JTokenType.Null&&raw["source_sample_time"]!.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid splat source time");
                if(raw["static_data"]!=null&&raw["static_data"]!.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid splat static flag");
                var p=raw.ToObject<SplatParameters>()??throw new InvalidDataException("Missing splat metadata");
                if(p.source_splats<1||p.delivered_splats<1||p.delivered_splats>p.source_splats||p.delivered_splats>1000000||p.rendered_splats!=checked(p.delivered_splats*p.world_from_splats.Length)||p.rendered_splats>1000000||p.source_degree<0||p.source_degree>3||p.delivered_degree<0||p.delivered_degree>p.source_degree||!Finite(p.source_hz)||!Finite(p.delivered_hz)||p.source_hz<0||p.delivered_hz<0)throw new InvalidDataException("Invalid splat counts, SH degree or rates");
                foreach(var m in p.world_from_splats){if(m.Length!=16||m.Any(v=>!Finite(v))||m[3]!=0||m[7]!=0||m[11]!=0||m[15]!=1)throw new InvalidDataException("Splat matrix is not a finite affine");double d=(double)m[0]*(m[5]*(double)m[10]-m[9]*(double)m[6])-(double)m[4]*(m[1]*(double)m[10]-m[9]*(double)m[2])+(double)m[8]*(m[1]*(double)m[6]-m[5]*(double)m[2]);if(!Finite(d)||(d==0&&p.delivered_degree>0))throw new InvalidDataException("Singular splat affine");}
                foreach(var prefix in new[]{"bounds","local_bounds","local_interest","fit_bounds"}){
                    string low=prefix=="bounds"?"bounds_min":prefix+"_min",high=prefix=="bounds"?"bounds_max":prefix+"_max";
                    if(raw[low]==null&&raw[high]==null)continue;
                    if(!(raw[low] is JArray lo)||!(raw[high] is JArray hi)||lo.Count!=3||hi.Count!=3||!lo.All(Numeric)||!hi.All(Numeric))throw new InvalidDataException("Invalid splat bounds");
                    for(int i=0;i<3;i++)if(!Finite(lo[i].Value<double>())||!Finite(hi[i].Value<double>())||lo[i].Value<double>()>hi[i].Value<double>()||!Finite(hi[i].Value<float>()-lo[i].Value<float>()))throw new InvalidDataException("Invalid splat bounds");
                }
                return p;
            }catch(Exception e)when(e is Newtonsoft.Json.JsonException||e is OverflowException||e is FormatException||e is ArgumentException){throw new InvalidDataException("Invalid splat metadata",e);}
        }
        public void Validate(SplatTile[] tiles){if(tiles.Length<1||tiles.Length>16||tiles.Sum(t=>t.Count)!=delivered_splats||tiles.Any(t=>t.Degree!=delivered_degree))throw new InvalidDataException("SPLT tiles disagree with scene admission");}
    }
}
