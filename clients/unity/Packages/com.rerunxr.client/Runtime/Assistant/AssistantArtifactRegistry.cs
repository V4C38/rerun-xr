#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>Bounded immutable trusted query artifacts. The provider gets handles and small previews, never mesh payloads.</summary>
    public sealed class AssistantArtifactRegistry
    {
        readonly Dictionary<string,JObject> artifacts=new Dictionary<string,JObject>(StringComparer.Ordinal);
        readonly Queue<string> order=new Queue<string>();
        public int Count=>artifacts.Count;
        public void Clear(){artifacts.Clear();order.Clear();}
        public bool TryGet(string reference,out JObject? result)
        {if(artifacts.TryGetValue(reference,out var value)){result=(JObject)value.DeepClone();return true;}result=null;return false;}
        public JToken Capture(string name,JToken result,AssistantRecordingFacts? recording)
        {
            if(result is not JObject data||recording==null)return result.DeepClone();
            bool suitable=name=="xr_query_measurements"&&data["rows"] is JArray||(name=="xr_trajectory_xy"||name=="xr_trajectory")&&data["vertices"] is JArray||name=="xr_region_geometry"&&data["geometry"] is JObject;
            if(!suitable)return data.DeepClone();AssistantServiceClient.ValidateBinding(data,recording);
            string id;using(var hash=SHA256.Create())id="artifact-"+string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(data.ToString(Formatting.None))).Select(value=>value.ToString("x2",CultureInfo.InvariantCulture)));
            if(!artifacts.ContainsKey(id)){if(artifacts.Count>=16)artifacts.Remove(order.Dequeue());order.Enqueue(id);artifacts.Add(id,(JObject)data.DeepClone());}
            var compact=(JObject)data.DeepClone();compact["artifact_ref"]=id;
            if(compact["geometry"] is JObject geometry){geometry["vertex_count"]=(geometry["vertices"] as JArray)?.Count??0;geometry["triangle_count"]=(geometry["triangles"] as JArray)?.Count??0;geometry.Remove("vertices");geometry.Remove("triangles");}
            foreach(string key in new[]{"vertices","rows","frame_provenance"})if(compact[key] is JArray rows){compact[key+"_count"]=rows.Count;compact[key]=new JArray(rows.Take(8));compact["preview_only"]=true;}
            return compact;
        }
    }
}
