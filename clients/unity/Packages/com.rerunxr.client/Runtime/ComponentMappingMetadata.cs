#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client {
 public sealed class ComponentMappingSource {
  public string Target="",Origin="",StoreId="",EntityPath="",Component="",RowId="";public string? Selector;public long? Time;
 }
 public sealed class ComponentMappingDiagnostic {public uint EntityIndex;public string EntityPath="",InstructionId="",Message="";}
 internal static class ComponentMappingJson {
  internal static bool RequiresNegotiation(JToken? value){if(value==null)return false;if(value["mapping_diagnostics"]!=null)return true;foreach(string name in new[]{"groups","charts"})if(value[name] is JArray sources)foreach(var source in sources)if(source["instruction_id"]!=null||source["component_sources"]!=null||source["fallback_component_sources"]!=null)return true;return false;}

  internal static string Instruction(JToken? token)=>token==null||token.Type==JTokenType.Null?"":Nonempty(token,"instruction ID",128);
  internal static string Nonempty(JToken? token,string field,int bound){string value=CategoryJson.Text(token,field,bound);if(value.Length==0)throw new InvalidDataException("Empty "+field);return value;}
  internal static string? Row(JToken? token){if(token==null||token.Type==JTokenType.Null)return null;string value=CategoryJson.Text(token,"original row ID",36);if(value.Length!=36||!value.StartsWith("row_",StringComparison.Ordinal)||!value.Skip(4).All(Uri.IsHexDigit))throw new InvalidDataException("Invalid mapped original RowId");return value;}
  internal static ComponentMappingSource[] Sources(JToken? token,ref int text){if(token==null)return Array.Empty<ComponentMappingSource>();if(!(token is JObject obj)||obj.Count>64)throw new InvalidDataException("Mapping provenance bound");var result=new List<ComponentMappingSource>();foreach(var property in obj.Properties()) {if(!(property.Value is JObject p))throw new InvalidDataException("Mapping provenance source must be an object");var source=new ComponentMappingSource{Target=Nonempty(new JValue(property.Name),"mapping target",256),Origin=Nonempty(p["origin"],"mapping origin",32),StoreId=Nonempty(p["source_store_id"],"mapping store",1024),EntityPath=Nonempty(p["source_entity_path"],"mapping path",4096),Component=Nonempty(p["source_component"],"mapping component",4096),RowId=Row(p["source_row_id"])??throw new InvalidDataException("Missing mapped source row"),Time=p["source_time"]?.Type==JTokenType.Null?null:CategoryJson.I64(p["source_time"],"mapping source time"),Selector=p["selector"]==null||p["selector"]!.Type==JTokenType.Null?null:CategoryJson.Text(p["selector"],"mapping selector",4096)};if(!new[]{"recording","view_default","instruction_override","blueprint_fallback"}.Contains(source.Origin))throw new InvalidDataException("Unknown mapped value origin");text=checked(text+PanelJson.Utf8Size(source.Target)+PanelJson.Utf8Size(source.Origin)+PanelJson.Utf8Size(source.StoreId)+PanelJson.Utf8Size(source.EntityPath)+PanelJson.Utf8Size(source.Component)+PanelJson.Utf8Size(source.RowId)+PanelJson.Utf8Size(source.Selector??""));if(text>1024*1024)throw new InvalidDataException("Mapping aggregate provenance text bound");result.Add(source);}return result.ToArray();}
  internal static ComponentMappingDiagnostic[] Diagnostics(JToken? token){if(token==null)return Array.Empty<ComponentMappingDiagnostic>();var array=CategoryJson.Array(token,"mapping diagnostics",64);int bytes=0;var result=new List<ComponentMappingDiagnostic>();foreach(var value in array){if(!(value is JObject))throw new InvalidDataException("Mapping diagnostic must be an object");var d=new ComponentMappingDiagnostic{EntityIndex=CategoryJson.U32(value["entity_idx"],"mapping diagnostic entity"),EntityPath=Nonempty(value["entity_path"],"mapping diagnostic path",4096),InstructionId=Instruction(value["instruction_id"]),Message=Nonempty(value["message"],"mapping diagnostic",4096)};bytes=checked(bytes+PanelJson.Utf8Size(d.EntityPath)+PanelJson.Utf8Size(d.InstructionId)+PanelJson.Utf8Size(d.Message));if(bytes>65536)throw new InvalidDataException("Mapping diagnostic text bound");result.Add(d);}return result.ToArray();}
 }
}
