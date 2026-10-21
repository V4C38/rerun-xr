#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Derived UI identity only. Original recorded view/entity identities are untouched.</summary>
    public static class PanelPreferenceIdentity
    {
        public static string ForView(JObject view)
        {
            if(view==null)throw new ArgumentNullException(nameof(view));
            using var hash=SHA256.Create();using var crypto=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
            using(var text=new StreamWriter(crypto,new UTF8Encoding(false),1024,true))
            using(var writer=new JsonTextWriter(text){CloseOutput=false,Formatting=Formatting.None,Culture=CultureInfo.InvariantCulture})
            {
                writer.WriteStartObject();var uuid=view["source_uuid"]?.Type==JTokenType.String?view["source_uuid"]!.Value<string>():null;
                if(!string.IsNullOrEmpty(uuid)&&uuid!.Length<=128){writer.WritePropertyName("source_uuid");writer.WriteValue(uuid);}
                else foreach(var key in new[]{"class","name","space_origin","filter"}){writer.WritePropertyName(key);Canonical(writer,view[key],0);}
                writer.WriteEndObject();writer.Flush();text.Flush();
            }
            crypto.FlushFinalBlock();var result=new StringBuilder(64);foreach(var value in hash.Hash!)result.Append(value.ToString("x2",CultureInfo.InvariantCulture));return result.ToString();
        }
        static void Canonical(JsonWriter writer,JToken? value,int depth)
        {
            if(depth>32)throw new InvalidDataException("Panel identity nesting exceeds bound");
            if(value==null){writer.WriteNull();return;}
            if(value is JObject obj){writer.WriteStartObject();foreach(var property in obj.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal)){writer.WritePropertyName(property.Name);Canonical(writer,property.Value,depth+1);}writer.WriteEndObject();}
            else if(value is JArray array){writer.WriteStartArray();foreach(var item in array)Canonical(writer,item,depth+1);writer.WriteEndArray();}
            else value.WriteTo(writer);
        }
    }
}
