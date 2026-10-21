#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    /// <summary>Bounded ordered catalog transfer. The previously accepted recording/layout
    /// remains visible until every row arrives and ordinary typed validation succeeds.</summary>
    public sealed class MetadataTransfer
    {
        public const int MaximumRows=65536,MaximumBytes=16*1024*1024;
        JObject? header;JArray? rows;string? transfer,field;int expected;long bytes;
        public bool Pending=>header!=null;
        static int Number(JToken? value){if(value?.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid metadata row count");var number=StrictJson.Unsigned64(value);if(number>MaximumRows)throw new InvalidDataException("Metadata row count exceeds65536");return(int)number;}
        static string Id(JObject message){var value=(string?)message["transfer_id"];if(value==null||value.Length!=16||value.Any(c=>!((c>='0'&&c<='9')||(c>='a'&&c<='f'))))throw new InvalidDataException("Invalid metadata transfer identity");return value;}
        static long Size(JToken value)=>Encoding.UTF8.GetByteCount(value.ToString(Formatting.None));
        public void Clear(){header=null;rows=null;transfer=field=null;expected=0;bytes=0;}
        public JObject? Accept(JObject message)
        {
            var kind=(string?)message["type"];
            if(kind=="metadata_begin"){
                if(Pending)throw new InvalidDataException("Overlapping metadata transfers");var id=Id(message);var target=(string?)message["target"];var name=(string?)message["field"];
                if(!((target=="blueprint"&&name=="views")||(target=="recording"&&name=="entities"))||!(message["header"] is JObject value)||(string?)value["type"]!=target||value[name!]!=null)throw new InvalidDataException("Invalid metadata transfer header");
                var count=Number(message["count"]);var size=Size(value);if(size>MaximumBytes)throw new InvalidDataException("Metadata header exceeds aggregate bound");header=value;rows=new JArray();transfer=id;field=name;expected=count;bytes=size;return null;
            }
            if(kind=="metadata_rows"){
                if(!Pending||Id(message)!=transfer||Number(message["offset"])!=rows!.Count||!(message["rows"] is JArray page)||page.Count==0||page.Count>512||rows.Count+page.Count>expected)throw new InvalidDataException("Out-of-order metadata page");
                var size=Size(page);if(bytes+size>MaximumBytes)throw new InvalidDataException("Metadata exceeds16MiBaggregate admission");if(page.Any(row=>!(row is JObject)))throw new InvalidDataException("Invalid metadata row");foreach(var row in page)rows.Add(row);bytes+=size;return null;
            }
            if(kind=="metadata_end"){
                if(!Pending||Id(message)!=transfer||rows!.Count!=expected)throw new InvalidDataException("Incomplete metadata transfer");var complete=header!;complete[field!]=rows;Clear();return complete;
            }
            if(kind?.StartsWith("metadata_",StringComparison.Ordinal)==true)throw new InvalidDataException("Unknown metadata transfer message");
            if(Pending)throw new InvalidDataException("Catalog transfer interrupted before completion");return message;
        }
    }
}
