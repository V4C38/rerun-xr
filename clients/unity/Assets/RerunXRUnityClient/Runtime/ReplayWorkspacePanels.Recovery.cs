using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    /// <summary>Memory-only UI intent, matched to one original recording and semantic view identities.</summary>
    public sealed class RecoveryPanelState
    {
        internal string Store;
        internal readonly Dictionary<uint,bool> Visibility=new Dictionary<uint,bool>();
        internal readonly Dictionary<uint,string> Views=new Dictionary<uint,string>();
        internal readonly Dictionary<uint,int> Tabs=new Dictionary<uint,int>();
        internal readonly Dictionary<uint,string> Containers=new Dictionary<uint,string>();
        internal string[] HiddenSources=Array.Empty<string>();
        public int HiddenSourceCount=>HiddenSources.Length;
        public int VisibilityCount=>Visibility.Count;
    }
    public sealed partial class ReplayWorkspacePanels
    {
        static string ContainerRecoveryIdentity(JObject container)
        {
            return new JObject{["source_uuid"]=container["source_uuid"]?.DeepClone(),["kind"]=container["kind"]?.DeepClone(),["children"]=container["children"]?.DeepClone()}.ToString(Formatting.None);
        }
        public RecoveryPanelState CaptureRecoveryState()
        {
            var result=new RecoveryPanelState{Store=(string)recording?["store_id"]};
            if(visibilityOverrides.Count>65536||activeTabs.Count>256||hiddenSources.Count>65536)throw new InvalidOperationException("Recovery panel state exceeds catalog bounds");
            var effective=parsedLayout==null?new Dictionary<uint,bool>():RecoveryViewVisibility.Capture(parsedLayout,visibilityOverrides,hiddenViews);
            if(blueprint?["views"]is JArray views)foreach(var view in views.OfType<JObject>()){
                var id=(uint)view["view_id"];if(!effective.TryGetValue(id,out var visible))continue;
                result.Visibility[id]=visible;result.Views[id]=PanelPreferenceIdentity.ForView(view);
            }
            if(blueprint?["containers"]is JArray containers)foreach(var container in containers.OfType<JObject>()){
                var id=(uint)container["container_id"];if(!activeTabs.TryGetValue(id,out var tab))continue;
                result.Tabs[id]=tab;result.Containers[id]=ContainerRecoveryIdentity(container);
            }
            result.HiddenSources=source.Where(row=>hiddenSources.Contains(row.Id)).Select(row=>row.Path).Distinct(StringComparer.Ordinal).ToArray();
            return result;
        }
        /// <returns>Count of original choices that no longer have matching source/view identity.</returns>
        public int RestoreRecoveryState(RecoveryPanelState value)
        {
            if(value==null||value.Store!=(string)recording?["store_id"])throw new InvalidOperationException("Recovery state belongs to another original recording");
            var nextVisible=new Dictionary<uint,bool>();var nextTabs=new Dictionary<uint,int>();int skipped=0;
            var viewDefinitions=(blueprint?["views"]as JArray)?.OfType<JObject>().ToDictionary(view=>(uint)view["view_id"])??new Dictionary<uint,JObject>();
            foreach(var pair in value.Visibility){if(viewDefinitions.TryGetValue(pair.Key,out var view)&&value.Views[pair.Key]==PanelPreferenceIdentity.ForView(view))nextVisible[pair.Key]=pair.Value;else skipped++;}
            var containerDefinitions=(blueprint?["containers"]as JArray)?.OfType<JObject>().ToDictionary(container=>(uint)container["container_id"])??new Dictionary<uint,JObject>();
            foreach(var pair in value.Tabs){if(containerDefinitions.TryGetValue(pair.Key,out var container)&&value.Containers[pair.Key]==ContainerRecoveryIdentity(container))nextTabs[pair.Key]=pair.Value;else skipped++;}
            // Validate the complete intended layout, then publish one membership change; no intermediate subscriptions.
            parsedLayout?.Resolve(nextTabs,nextVisible);
            activeTabs.Clear();foreach(var pair in nextTabs)activeTabs[pair.Key]=pair.Value;
            visibilityOverrides.Clear();hiddenViews.Clear();foreach(var pair in nextVisible){visibilityOverrides[pair.Key]=pair.Value;if(!pair.Value)hiddenViews.Add(pair.Key);}
            hiddenSources.Clear();var paths=new HashSet<string>(value.HiddenSources,StringComparer.Ordinal);
            foreach(var row in source)if(paths.Remove(row.Path))hiddenSources.Add(row.Id);
            skipped+=paths.Count;
            Apply(blueprint,recording,representations);VisibilityChanged?.Invoke();return skipped;
        }
    }
}
