#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Derived presentation intervals. Source snapshots and measurements are never mutated.</summary>
    public sealed class PresentationMotion
    {
        public sealed class Interval
        {
            public readonly long Start,End;
            public readonly bool Placement;
            public readonly float[][] Poses,Vertices;
            public int Count=>Vertices.Length;
            internal Interval(JToken row,long gap){
                Placement=(bool?)row["placement"]??false;Start=Tick(row["start"]);End=Tick(row["end"]);
                if(End<=Start||(decimal)End-Start>gap)throw new InvalidDataException("Motion interval gap exceeds bound");
                Poses=Vectors(row["poses"],20,4096);Vertices=Vectors(row["vertices"],4,16384);
                if(Placement&&(Poses.Length!=1||Vertices.Length!=1))throw new InvalidDataException("Invalid placement interval");
                if(Poses.Length==0||Vertices.Length==0)throw new InvalidDataException("Empty motion interval");
                foreach(var p in Poses)for(int offset=0;offset<=10;offset+=10){double norm=0;for(int j=3;j<7;j++)norm+=(double)p[offset+j]*p[offset+j];if(Math.Abs(norm-1)>.001)throw new InvalidDataException("Invalid motion quaternion");for(int j=7;j<10;j++)if(p[offset+j]<=0)throw new InvalidDataException("Invalid motion scale");}
                foreach(var v in Vertices)if(v[0]!=(int)v[0]||v[0]<0||v[0]>=Poses.Length)throw new InvalidDataException("Motion identity map escapes poses");
            }
            public float Fraction(decimal tick)=>(float)Math.Clamp((double)(((decimal)tick-Start)/((decimal)End-Start)),0,1);
            static Vector3 V(float[] p,int i)=>new Vector3(p[i],p[i+1],p[i+2]);
            static Quaternion Q(float[] p,int i)=>new Quaternion(p[i],p[i+1],p[i+2],p[i+3]);
            static Matrix4x4 Matrix(float[] p,float fraction)=>Matrix4x4.CreateScale(Vector3.Lerp(V(p,7),V(p,17),fraction))*Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(Q(p,3),Q(p,13),fraction))*Matrix4x4.CreateTranslation(Vector3.Lerp(V(p,0),V(p,10),fraction));
            public Matrix4x4 PlacementAt(decimal tick)=>Matrix(Poses[0],Fraction(tick));
            public Vector3 Offset(int vertex,decimal tick){var v=Vertices[vertex];var p=Poses[(int)v[0]];var local=V(v,1);return Vector3.Transform(local,Matrix(p,Fraction(tick)))-Vector3.Transform(local,Matrix(p,0));}
            public Matrix4x4 Delta(int vertex,decimal tick){var p=Poses[(int)Vertices[vertex][0]];if(!Matrix4x4.Invert(Matrix(p,0),out var inverse))throw new InvalidDataException("Singular source motion pose");return inverse*Matrix(p,Fraction(tick));}
        }
        readonly Dictionary<(uint,uint,string,ulong),Interval[]> intervals;
        public string Timeline{get;}
        public long RetainedBytes=>intervals.Values.Sum(rows=>rows.Sum(row=>128L+row.Poses.Sum(p=>24L+p.Length*4L)+row.Vertices.Sum(v=>24L+v.Length*4L)));
        public int IntervalCount=>intervals.Values.Sum(rows=>rows.Length);
        public PresentationMotion(JObject value,string source,string manifest,string store){
            var b=value["binding"];
            if((string?)value["format"]!="rerun-xr-motion/1"||(string?)b?["source_sha256"]!=source||(string?)b?["replay_manifest_sha256"]!=manifest||(string?)b?["store_id"]!=store)throw new InvalidDataException("Motion source/package/store binding differs");
            Timeline=(string?)value["timeline"]??throw new InvalidDataException("Missing motion timeline");
            long gap=Timeline=="frame_index"?6:Timeline=="timestamp"?1000000000:throw new InvalidDataException("Unqualified motion timeline");
            if(value["intervals"] is not JArray rows||rows.Count>16384)throw new InvalidDataException("Motion intervals exceed bound");
            var result=new Dictionary<(uint,uint,string,ulong),List<Interval>>();int vertices=0;
            foreach(var row in rows){string kind=(string?)row["kind"]??"";if(kind!="points"&&kind!="lines"&&kind!="instances")throw new InvalidDataException("Unqualified motion representation");
                var key=(row["view"]!.Value<uint>(),row["entity"]!.Value<uint>(),kind,ulong.Parse((string)row["blob"]!,CultureInfo.InvariantCulture));
                var interval=new Interval(row,gap);vertices=checked(vertices+interval.Count);if(vertices>2000000)throw new InvalidDataException("Motion vertex total exceeds bound");
                if(!result.TryGetValue(key,out var list))result[key]=list=new List<Interval>();if(list.Count>0&&list[list.Count-1].End>interval.Start)throw new InvalidDataException("Overlapping motion intervals");list.Add(interval);
            }
            intervals=result.ToDictionary(pair=>pair.Key,pair=>pair.Value.ToArray());
        }
        public Interval? Find(SceneEntity entity,ulong blob,long tick){
            if(!intervals.TryGetValue((entity.view_id,entity.entity_idx,entity.kind,blob),out var rows))return null;
            int lo=0,hi=rows.Length;while(lo<hi){int mid=(lo+hi)/2;if(rows[mid].Start<=tick)lo=mid+1;else hi=mid;}
            return lo>0&&tick<rows[lo-1].End?rows[lo-1]:null;
        }
        static long Tick(JToken? token)=>token?.Type==JTokenType.String&&long.TryParse((string?)token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var tick)?tick:throw new InvalidDataException("Exact motion timestamp required");
        static float[][] Vectors(JToken? token,int width,int maximum){if(token is not JArray rows||rows.Count>maximum)throw new InvalidDataException("Motion vectors exceed bound");return rows.Select(row=>{if(row is not JArray a||a.Count!=width)throw new InvalidDataException("Invalid motion vector width");return a.Select(v=>{if(v.Type!=JTokenType.Float&&v.Type!=JTokenType.Integer)throw new InvalidDataException("Non-numeric motion value");double x=v.Value<double>();if(double.IsNaN(x)||double.IsInfinity(x)||Math.Abs(x)>float.MaxValue)throw new InvalidDataException("Non-finite motion value");return(float)x;}).ToArray();}).ToArray();}
    }
}
