#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class AssistantMemoryItem
    {
        public AssistantFocus Target { get; }
        public int Number { get; }
        public string? ColorName { get; }
        public AssistantMemoryItem(AssistantFocus target,int number,string? colorName=null)
        {Target=target??throw new ArgumentNullException(nameof(target));if(number<1||number>32)throw new ArgumentOutOfRangeException(nameof(number));Number=number;ColorName=colorName==null?null:AssistantValidation.Text(colorName,64,nameof(colorName));}
    }

    /// <summary>Application-owned per-recording context. Only acknowledged groups become visual referents.</summary>
    public sealed class AssistantMemory
    {
        readonly Dictionary<string,(string Summary,string[] Evidence)> turns=new Dictionary<string,(string,string[])>(StringComparer.Ordinal);
        readonly Dictionary<string,string> evidence=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly Dictionary<string,AssistantMemoryItem[]> groups=new Dictionary<string,AssistantMemoryItem[]>(StringComparer.Ordinal);
        readonly Queue<string> turnOrder=new Queue<string>();readonly Queue<string> groupOrder=new Queue<string>();
        AssistantRecordingFacts? recording;string? currentGroup;
        public string Summary { get; private set; }="";
        public int TurnCount=>turns.Count;
        public int EvidenceCount=>evidence.Count;
        public void OpenRecording(AssistantRecordingFacts? value)
        {
            if(recording!=null&&value!=null&&recording.SameRecording(value)){recording=value;return;}
            recording=value;turns.Clear();evidence.Clear();groups.Clear();turnOrder.Clear();groupOrder.Clear();currentGroup=null;Summary="";
        }
        public void RememberEvidence(AssistantRecordingFacts source,string id,string description)
        {
            if(recording==null||!recording.SameRecording(source))throw new ArgumentException("Evidence belongs to another recording");
            AssistantValidation.Text(id,256,nameof(id));AssistantValidation.Text(description,4096,nameof(description));
            if(!evidence.ContainsKey(id)&&evidence.Count>=128)
            {
                var pinned=new HashSet<string>(turns.Values.SelectMany(turn=>turn.Evidence),StringComparer.Ordinal);
                var obsolete=evidence.Keys.FirstOrDefault(key=>!pinned.Contains(key));
                if(obsolete==null)throw new InvalidOperationException("Assistant evidence memory is full");evidence.Remove(obsolete);
            }
            evidence[id]=description;
        }
        public void RememberTurn(string id,string description,IEnumerable<string> evidenceIds)
        {
            if(recording==null)throw new InvalidOperationException("No memory recording");
            AssistantValidation.Text(id,256,nameof(id));AssistantValidation.Text(description,4096,nameof(description));
            var ids=evidenceIds?.Distinct(StringComparer.Ordinal).ToArray()??throw new ArgumentNullException(nameof(evidenceIds));
            if(ids.Length>32||ids.Any(value=>!evidence.ContainsKey(value)))throw new ArgumentException("Turn references unregistered evidence");
            if(!turns.ContainsKey(id)){if(turns.Count>=16)turns.Remove(turnOrder.Dequeue());turnOrder.Enqueue(id);}
            turns[id]=(description,ids);
        }
        public void SetSummary(string summary)
        {
            if(summary==null||summary.Length>8192)throw new ArgumentException("Assistant summary exceeds bound");
            Summary=summary;
        }
        public bool RememberPresentedGroup(AssistantSnapshot state,string actionId,string id,IEnumerable<AssistantMemoryItem> items)
        {
            if(recording==null||state.Recording==null||!recording.SameRecording(state.Recording)||!state.Actions.TryGetValue(actionId,out var receipt)||!receipt.Stamp.Equals(state.Stamp)||receipt.Status!=PresentationStatus.Presented)return false;
            AssistantValidation.Text(id,256,nameof(id));var owned=items?.ToArray()??throw new ArgumentNullException(nameof(items));
            if(owned.Length==0||owned.Length>8||owned.Any(v=>v==null)||owned.Select(v=>v.Number).Distinct().Count()!=owned.Length||owned.Select(v=>v.Target.Id).Distinct(StringComparer.Ordinal).Count()!=owned.Length)throw new ArgumentException("Invalid presented referent group");
            if(!groups.ContainsKey(id)){if(groups.Count>=16)groups.Remove(groupOrder.Dequeue());groupOrder.Enqueue(id);}
            groups[id]=owned;currentGroup=id;return true;
        }
        public void RemoveGroup(string id)
        {
            groups.Remove(id);var retained=groupOrder.Where(value=>value!=id).ToArray();groupOrder.Clear();foreach(var value in retained)groupOrder.Enqueue(value);
            if(currentGroup==id)currentGroup=null;
        }
        public void InvalidateCurrentGroup(string? expectedId=null)
        {if(expectedId==null||currentGroup==expectedId)currentGroup=null;}
        public AssistantFocus? ResolveCurrentGroup(string alias)
        {
            if(currentGroup==null||!groups.TryGetValue(currentGroup,out var group)||string.IsNullOrWhiteSpace(alias))return null;
            alias=alias.Trim();
            switch(alias.TrimEnd('色')){case "蓝":alias="blue";break;case "橙":alias="orange";break;case "绿":alias="green";break;case "红":alias="red";break;case "紫":alias="purple";break;case "青":alias="teal";break;}
            if(alias.StartsWith("第",StringComparison.Ordinal))alias=alias.Substring(1).TrimEnd('个');
            switch(alias){case "一":alias="1";break;case "二":alias="2";break;case "三":alias="3";break;case "四":alias="4";break;case "五":alias="5";break;case "六":alias="6";break;}
            var matches=group.Where(item=>string.Equals(item.Target.Id,alias,StringComparison.Ordinal)||string.Equals(item.Target.Label,alias,StringComparison.OrdinalIgnoreCase)||string.Equals(item.ColorName,alias,StringComparison.OrdinalIgnoreCase)||item.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)==alias).ToArray();
            return matches.Length==1?matches[0].Target:null;
        }
        public JObject ToJson()=>new JObject{["recording"]=recording?.ToJson(),["summary"]=Summary,["current_group"]=currentGroup,
            ["evidence"]=new JArray(evidence.Select(pair=>new JObject{["id"]=pair.Key,["description"]=pair.Value})),
            ["turns"]=new JArray(turnOrder.Where(turns.ContainsKey).Select(id=>new JObject{["id"]=id,["summary"]=turns[id].Summary,["evidence_ids"]=new JArray(turns[id].Evidence)})),
            ["groups"]=new JArray(groups.Select(pair=>new JObject{["id"]=pair.Key,["current_presentation"]=pair.Key==currentGroup,["items"]=new JArray(pair.Value.Select(item=>new JObject{["target"]=item.Target.ToJson(),["number"]=item.Number,["color"]=item.ColorName}))}))};
    }
}
