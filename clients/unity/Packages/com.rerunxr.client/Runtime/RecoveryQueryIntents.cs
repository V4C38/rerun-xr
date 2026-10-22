#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Explicit user query choices only. Never stores credentials, command/offer IDs or delivered scene state.</summary>
    public sealed class RecoveryQueryIntents
    {
        public sealed class Intent
        {
            public string Kind { get; }
            public string SourcePath { get; }
            public string ViewIdentity { get; }
            readonly JObject controls;
            public JObject Controls=>(JObject)controls.DeepClone();
            internal Intent(string kind,string path,string view,JObject controls){Kind=kind;SourcePath=path;ViewIdentity=view;this.controls=(JObject)controls.DeepClone();}
        }
        readonly Dictionary<string,Intent> intents=new Dictionary<string,Intent>(StringComparer.Ordinal);
        string? store;
        public int Count=>intents.Count;
        public void Clear(){store=null;intents.Clear();}
        public void Set(string storeId,string kind,string sourcePath,string viewIdentity,JObject controls)
        {
            if(kind!="class_rate"&&kind!="entity_rate"&&kind!="tensor"&&kind!="map")throw new ArgumentException("Only allowlisted read/query choices can resume");
            foreach(var text in new[]{storeId,sourcePath,viewIdentity})if(text==null||text.Length>4096||text.Any(char.IsControl))throw new ArgumentException("Invalid recovery identity");
            if(string.IsNullOrEmpty(storeId)||controls==null||controls.ToString(Formatting.None).Length>16384||controls.Descendants().Count()>4096)throw new InvalidDataException("Recovery query exceeds bounded control size");
            if(store!=storeId){Clear();store=storeId;}
            var rateClass=kind=="class_rate"?(string?)controls["name"]:kind=="entity_rate"?(string?)controls["class"]:"";
            if(rateClass==null||rateClass.Length>64||rateClass.Any(char.IsControl))throw new ArgumentException("Invalid explicit rate class");
            var key=kind+"\n"+sourcePath+"\n"+viewIdentity+"\n"+rateClass;
            if(!intents.ContainsKey(key)&&intents.Count>=128)throw new InvalidOperationException("At most128 explicit query choices can be retained");
            intents[key]=new Intent(kind,sourcePath,viewIdentity,controls);
        }
        public IReadOnlyList<Intent> ForStore(string storeId)=>store==storeId?intents.Values.ToArray():Array.Empty<Intent>();
    }
}
