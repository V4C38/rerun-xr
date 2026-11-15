using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

namespace RerunXR.Presentation
{
    /// <summary>Browser identities come from the unfiltered render inputs, including panel contributors.</summary>
    public sealed class ActionableEntityDescriptor
    {
        public PresentationKey Key;
        public string Path;
        public bool Spatial, Image, Chart;
        static readonly HashSet<string> spatial=new HashSet<string>{"points","mesh","lines","boxes","arrows","volume","depth","urdf","skeleton","instances","labels","voxel_grid","grid_map","splats"};
        static readonly HashSet<string> images=new HashSet<string>{"image","depth","video","tensor_panel","depth_panel","image_overlay_panel","image_overlay"};
        static readonly HashSet<string> charts=new HashSet<string>{"series","plot","graph","bars","states","bar_chart","state_timeline"};
        static readonly HashSet<string> panels=new HashSet<string>{"geo","table","text_log","text_document","panel_diagnostic","audio"};
        static bool Actionable(SceneEntity entity)=>spatial.Contains(entity.kind)||images.Contains(entity.kind)||charts.Contains(entity.kind)||panels.Contains(entity.kind);
        public static IEnumerable<uint> SourceIds(SceneEntity entity)
        {
            var ids=new HashSet<uint>();
            void Add(JToken value){if(value?.Type==JTokenType.Integer&&uint.TryParse(value.ToString(),out var id))ids.Add(id);}
            void Rows(JToken rows){if(rows is JArray array)foreach(var row in array.OfType<JObject>())Add(row["entity_idx"]);}
            // Transform ancestry and component provenance describe placement/data origin,
            // not independent drawable contributors. Never walk arbitrary parameter trees.
            switch(entity.kind){
                case "image":
                case "image_overlay_panel":
                    if(entity.kind=="image"&&entity.Parameters["overlay_only"]?.Value<bool>()!=true)ids.Add(entity.entity_idx);
                    Rows(entity.Parameters["overlay_layers"]);
                    break;
                case "series":
                    Rows(entity.Parameters["channels"]);Rows(entity.Parameters["series"]);
                    break;
                case "graph":
                    Rows(entity.Parameters["graph"]?["nodes"]);Rows(entity.Parameters["graph"]?["edges"]);
                    break;
                case "states":Rows(entity.Parameters["categorical"]?["groups"]);break;
                case "bars":Rows(entity.Parameters["categorical"]?["charts"]);break;
                case "table":
                    if(entity.Parameters["table"]?["source_ids"] is JArray sources)foreach(var source in sources)Add(source);
                    break;
                case "geo":
                    if(entity.Parameters["member_ids"] is JArray members)foreach(var member in members)Add(member);
                    break;
                default:ids.Add(entity.entity_idx);break;
            }
            // Empty/legacy descriptors still belong to their declared source.
            if(ids.Count==0)ids.Add(entity.entity_idx);
            return ids;
        }
        public static bool Contributes(SceneEntity entity,uint id)=>SourceIds(entity).Contains(id);
        public static SceneEntity ProjectImageVisibility(SceneEntity entity,Func<uint,bool> visible)
        {
            if(visible==null||(entity.kind!="image"&&entity.kind!="image_overlay_panel"))return entity;
            var overlays=entity.Parameters["overlay_layers"] as JArray;
            var shown=overlays?.OfType<JObject>().Where(layer=>visible((uint)layer["entity_idx"])).ToArray();
            bool hideRaster=entity.kind=="image"&&!visible(entity.entity_idx);
            if(!hideRaster&&(overlays==null||shown.Length==overlays.Count))return entity;
            var parameters=(JObject)entity.Parameters.DeepClone();
            if(overlays!=null)parameters["overlay_layers"]=new JArray(shown.Select(layer=>layer.DeepClone()));
            if(hideRaster){parameters["overlay_only"]=true;parameters.Remove("image_layers");}
            return new SceneEntity{entity_idx=entity.entity_idx,view_id=entity.view_id,kind=hideRaster?"image_overlay_panel":entity.kind,
                blob_ids=hideRaster?Array.Empty<ulong>():entity.blob_ids,resource_blob_ids=hideRaster?Array.Empty<ulong>():entity.resource_blob_ids,
                labels=entity.labels,pos=entity.pos,quat=entity.quat,scale=entity.scale,rate=entity.rate,density=entity.density,Parameters=parameters};
        }

        public static ActionableEntityDescriptor[] Build(IEnumerable<SceneEntity> unfiltered,JObject recording)
        {
            var paths=new Dictionary<uint,string>();
            if(recording?["entities"] is JArray entities)foreach(var entity in entities.OfType<JObject>())if(entity["entity_idx"]!=null)paths[(uint)entity["entity_idx"]]=(string)entity["path"]??"/";
            var result=new Dictionary<uint,ActionableEntityDescriptor>();
            foreach(var entity in unfiltered.Where(Actionable))foreach(var id in SourceIds(entity)){
                if(!result.TryGetValue(id,out var descriptor)){
                    descriptor=new ActionableEntityDescriptor{Key=new PresentationKey(entity.view_id,id),Path=paths.TryGetValue(id,out var path)?path:(string)entity.Parameters["entity_path"]??id.ToString()};
                    result.Add(id,descriptor);
                }
                descriptor.Spatial|=spatial.Contains(entity.kind);descriptor.Image|=images.Contains(entity.kind);descriptor.Chart|=charts.Contains(entity.kind);
            }
            return result.Values.OrderBy(value=>value.Path,StringComparer.Ordinal).ToArray();
        }
        public static string FriendlyName(string path)
        {
            var name=(path??"").TrimEnd('/');int slash=name.LastIndexOf('/');if(slash>=0)name=name.Substring(slash+1);
            name=name.Replace('_',' ').Replace('-',' ');if(name.Length==0)return "Recording";
            return char.ToUpperInvariant(name[0])+name.Substring(1);
        }
    }
}
