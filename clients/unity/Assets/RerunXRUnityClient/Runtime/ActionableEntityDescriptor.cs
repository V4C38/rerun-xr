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
        static readonly HashSet<string> images=new HashSet<string>{"image","depth","video","tensor_panel","depth_panel","image_overlay_panel"};
        static readonly HashSet<string> charts=new HashSet<string>{"series","plot","graph","bars","states","bar_chart","state_timeline"};
        static readonly HashSet<string> panels=new HashSet<string>{"geo","table","text_log","text_document","panel_diagnostic","audio"};
        static bool Actionable(SceneEntity entity)=>spatial.Contains(entity.kind)||images.Contains(entity.kind)||charts.Contains(entity.kind)||panels.Contains(entity.kind);
        public static IEnumerable<uint> SourceIds(SceneEntity entity)
        {
            var ids=new HashSet<uint>();
            void Read(JToken value){
                if(value is JObject obj)foreach(var property in obj.Properties()){
                    if(property.Name=="entity_idx"&&property.Value.Type==JTokenType.Integer){long id=(long)property.Value;if(id>=0&&id<=uint.MaxValue)ids.Add((uint)id);}
                    else if(property.Name=="member_ids"&&property.Value is JArray members)foreach(var member in members){if(member.Type!=JTokenType.Integer)continue;long id=(long)member;if(id>=0&&id<=uint.MaxValue)ids.Add((uint)id);}
                    else Read(property.Value);
                }
                else if(value is JArray array)foreach(var item in array)Read(item);
            }
            Read(entity.Parameters);
            if(ids.Count==0)ids.Add(entity.entity_idx);
            return ids;
        }
        public static bool Contributes(SceneEntity entity,uint id)=>SourceIds(entity).Contains(id);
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
