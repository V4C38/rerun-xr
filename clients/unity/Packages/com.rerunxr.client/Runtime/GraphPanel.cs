#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Bounded graph snapshots. Source node names are scoped by original entity ID.</summary>
    public sealed class GraphPanel
    {
        public const int MaxNodes=2048,MaxEdges=1536,MaxTextBytes=256*1024;
        public sealed class Node
        {
            public uint EntityIndex,Instance;public string Id=string.Empty;public string? Label;public byte[] Color=Array.Empty<byte>();public float X,Y,Radius;public bool Fixed,Implicit;public bool Interactive=true;
        }
        public sealed class Edge{public uint EntityIndex,Instance;public int Source,Target;public bool Directed;}
        public IReadOnlyDictionary<uint,long?> SampleTimes{get;private set;}=new Dictionary<uint,long?>();
        public byte[]? Background;public float[]? Bounds;
        public uint ViewId,Owner,Revision;public bool Settled;public Node[] Nodes=Array.Empty<Node>();public Edge[] Edges=Array.Empty<Edge>();
        static uint UInt(JToken? value,string name){if(value?.Type!=JTokenType.Integer||!uint.TryParse(value.ToString(),out var n))throw new InvalidDataException("Invalid graph "+name);return n;}
        static float Number(JToken? value,string name,float limit=1e12f){if(value==null||(value.Type!=JTokenType.Integer&&value.Type!=JTokenType.Float)||!double.TryParse(Convert.ToString(((JValue)value!).Value,System.Globalization.CultureInfo.InvariantCulture),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var d)||double.IsNaN(d)||double.IsInfinity(d)||Math.Abs(d)>limit)throw new InvalidDataException("Invalid graph "+name);return(float)d;}
        static bool Bool(JToken? value,string name){if(value?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid graph "+name);return(bool)value;}
        static string Text(JToken? value,int limit,string name){if(value?.Type!=JTokenType.String)throw new InvalidDataException("Invalid graph "+name);var s=(string?)value??throw new InvalidDataException("Missing graph text");if(System.Text.Encoding.UTF8.GetByteCount(s)>limit)throw new InvalidDataException("Graph "+name+" exceeds bound");return s;}
        public GraphPanel VisibleSources(Func<uint,bool> visible)
        {
            if(Nodes.All(n=>visible(n.EntityIndex)))return this;var map=new int[Nodes.Length];var nodes=new List<Node>();for(int i=0;i<Nodes.Length;i++){map[i]=-1;if(visible(Nodes[i].EntityIndex)){map[i]=nodes.Count;nodes.Add(Nodes[i]);}}
            var edges=Edges.Where(e=>map[e.Source]>=0&&map[e.Target]>=0).Select(e=>new Edge{EntityIndex=e.EntityIndex,Instance=e.Instance,Source=map[e.Source],Target=map[e.Target],Directed=e.Directed}).ToArray();
            return new GraphPanel{ViewId=ViewId,Owner=Owner,Revision=Revision,Settled=Settled,Nodes=nodes.ToArray(),Edges=edges,SampleTimes=SampleTimes,Background=Background,Bounds=Bounds};
        }
        public static GraphPanel Parse(uint viewId,uint owner,JObject? value)
        {
            if(value==null||UInt(value["version"],"version")!=1)throw new InvalidDataException("Unsupported graph version");
            if(!(value["nodes"] is JArray nodes)||nodes.Count>MaxNodes||!(value["edges"] is JArray edges)||edges.Count>MaxEdges)throw new InvalidDataException("Graph allocation bound exceeded");
            var result=new GraphPanel{ViewId=viewId,Owner=owner,Revision=UInt(value["revision"],"revision"),Settled=Bool(value["settled"],"settled"),Nodes=new Node[nodes.Count],Edges=new Edge[edges.Count]};
            if(value["background"]!=null&&value["background"]!.Type!=JTokenType.Null){if(!(value["background"] is JArray color)||color.Count!=4)throw new InvalidDataException("Invalid graph background");result.Background=new byte[4];for(int channel=0;channel<4;channel++){uint n=UInt(color[channel],"background");if(n>255)throw new InvalidDataException("Invalid graph background");result.Background[channel]=(byte)n;}}
            if(value["visual_bounds"]!=null&&value["visual_bounds"]!.Type!=JTokenType.Null){if(!(value["visual_bounds"] is JArray bounds)||bounds.Count!=4)throw new InvalidDataException("Invalid graph visual bounds");result.Bounds=bounds.Select(v=>Number(v,"visual bounds")).ToArray();if(result.Bounds[0]>=result.Bounds[1]||result.Bounds[2]>=result.Bounds[3])throw new InvalidDataException("Empty graph visual bounds");}
            if(!(value["sample_times"] is JObject times)||times.Count>4096)throw new InvalidDataException("Invalid graph source clocks");var clocks=new Dictionary<uint,long?>();foreach(var item in times){if(!uint.TryParse(item.Key,out var id)||id.ToString(System.Globalization.CultureInfo.InvariantCulture)!=item.Key)throw new InvalidDataException("Invalid graph clock source");if(item.Value?.Type==JTokenType.Null)clocks.Add(id,null);else{if(item.Value?.Type!=JTokenType.Integer||!long.TryParse(item.Value.ToString(),out var time))throw new InvalidDataException("Graph source clock must be exact i64");clocks.Add(id,time);}}result.SampleTimes=clocks;
            var identities=new HashSet<string>();int textBytes=0;
            for(int i=0;i<nodes.Count;i++){
                var row=nodes[i];if(!(row["position"] is JArray p)||p.Count!=2||!(row["rgba"] is JArray rgba)||rgba.Count!=4)throw new InvalidDataException("Invalid graph vector");
                var node=new Node{EntityIndex=UInt(row["entity_idx"],"source"),Instance=UInt(row["instance"],"instance"),Id=Text(row["id"],1024,"ID"),Label=row["label"]?.Type==JTokenType.Null?null:Text(row["label"],4096,"label"),Color=new byte[4],X=Number(p[0],"x"),Y=Number(p[1],"y"),Radius=Number(row["radius"],"radius",1e6f),Fixed=Bool(row["fixed"],"fixed"),Implicit=Bool(row["implicit"],"implicit"),Interactive=row["interactive"]==null||Bool(row["interactive"],"interactive")};
                if(node.Id.Length==0||node.Radius<0||!identities.Add(node.EntityIndex+":"+node.Id))throw new InvalidDataException("Invalid or duplicate graph identity");
                for(int c=0;c<4;c++){var n=UInt(rgba[c],"color");if(n>255)throw new InvalidDataException("Invalid graph color");node.Color[c]=(byte)n;}
                textBytes+=System.Text.Encoding.UTF8.GetByteCount(node.Id)+System.Text.Encoding.UTF8.GetByteCount(node.Label??"");if(textBytes>MaxTextBytes)throw new InvalidDataException("Graph text allocation bound exceeded");result.Nodes[i]=node;
            }
            for(int i=0;i<edges.Count;i++){
                var row=edges[i];uint a=UInt(row["source"],"edge source"),b=UInt(row["target"],"edge target");if(a>=nodes.Count||b>=nodes.Count)throw new InvalidDataException("Graph edge endpoint missing");
                var e=new Edge{EntityIndex=UInt(row["entity_idx"],"edge entity"),Instance=UInt(row["instance"],"edge instance"),Source=(int)a,Target=(int)b,Directed=Bool(row["directed"],"directed")};
                if(result.Nodes[e.Source].EntityIndex!=e.EntityIndex||result.Nodes[e.Target].EntityIndex!=e.EntityIndex)throw new InvalidDataException("Graph edge crosses source scope");result.Edges[i]=e;
            }
            return result;
        }
    }
}
