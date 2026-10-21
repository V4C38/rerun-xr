using Newtonsoft.Json.Linq;
using RerunXR.Client;
using System.Text;
static class RecordedPanelChecks
{
    static void Check(bool condition,string text){if(!condition)throw new Exception(text);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid recorded panel input accepted");}
    static byte[] Frame(byte[] payload,ushort minor=1){using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);writer.Write(Encoding.ASCII.GetBytes("SERS"));writer.Write(minor);writer.Write((ushort)0);writer.Write(17UL);writer.Write(7u);writer.Write((uint)payload.Length);writer.Write(payload);return bytes.ToArray();}
    public static void Run()
    {
        var golden=JObject.Parse(File.ReadAllText("tests/fixtures/panels/golden.json"));
        foreach(var valid in golden["valid"]!) {
            int flags=(int)valid["flags"]!;var payload=Convert.FromHexString((string)valid["hex"]!);var frame=Frame(payload);var series=new SeriesTile(frame).Series.Single();
            Check(series.Times.SequenceEqual(golden["times"]!.Values<long>())&&series.Min.SequenceEqual(new[]{1f,5f})&&series.Max.SequenceEqual(new[]{9f,13f}),"SERS independent golden precision/envelope failed");
            Check((series.Values!=null)==((flags&4)!=0)&&(series.BandLow!=null)==((flags&1)!=0)&&(series.Breaks!=null)==((flags&2)!=0),"SERS optional flag sections failed");
            if(series.Values!=null)Check(series.Values.SequenceEqual(new[]{4f,8f}),"Trace must be independent from envelope midpoint");
            if((flags&6)!=0)Reject(()=>new SeriesTile(Frame(payload,0)));else _=new SeriesTile(Frame(payload,0));
            for(int n=0;n<payload.Length;n++){var truncated=payload[..n];Reject(()=>new SeriesTile(Frame(truncated)));}
        }
        var malformed=Convert.FromHexString((string)golden["valid"]![7]!["hex"]!);BitConverter.GetBytes(8u).CopyTo(malformed,16);Reject(()=>new SeriesTile(Frame(malformed)));
        var rows=new RecycledRows(14);rows.SetCount(8192);for(int i=0;i<1000;i++)rows.Scroll(100);Check(rows.First==8178&&rows.SourceIndex(13)==8191,"Recycled document rows escaped bound");rows.SetCount(2);Check(rows.First==0&&rows.SourceIndex(2)==-1,"Recycled rows retained stale documents");
        var markdown=DocumentLines.Build("# Header\n- **bold** and `code`\n<color=red>literal</color>\n```\n**literal**\n```",true);
        Check(markdown[0]=="<b>Header</b>"&&markdown[1].Contains("• <b>bold</b>")&&markdown[2].StartsWith("<noparse><</noparse>color=red>")&&markdown[4]=="**literal**","Safe Markdown subset or source tag escaping failed");
        Reject(()=>DocumentLines.Build(new string('x',256*1024+1),true));
        var cursor=new JObject{["t"]=1800000000000000001L,["row_id"]="row_00112233445566778899aabbccddeeff",["entity_idx"]=7};
        var logRow=(JObject)cursor.DeepClone();logRow["entity_path"]="/logs/source";logRow["text"]="<source text>";logRow["level"]="ERROR";logRow["rgba"]=JValue.CreateNull();logRow["truncated"]=false;
        var log=new JObject{["view_id"]=9,["request_id"]=ulong.MaxValue,["has_before"]=false,["has_after"]=true,["rows"]=new JArray(logRow)};
        var page=RecordedLogPage.Read(log);Check(page.RequestId==ulong.MaxValue&&page.Rows[0].Time==1800000000000000001L&&page.Rows[0].Text=="<source text>","Log source provenance or exact paging lost");
        foreach(var badId in new[]{"row_0011","chunk_00112233445566778899aabbccddeeff","row_00112233445566778899aabbccddeefg"}){var invalid=(JObject)log.DeepClone();invalid["rows"]![0]!["row_id"]=badId;Reject(()=>RecordedLogPage.Read(invalid));}
        foreach(var bad in new[]{"-1","1.5","18446744073709551616","\"1\""}){var copy=(JObject)log.DeepClone();copy["request_id"]=JToken.Parse(bad);Reject(()=>RecordedLogPage.Read(copy));}
        var duplicate=(JObject)log.DeepClone();((JArray)duplicate["rows"]!).Add(duplicate["rows"]![0]!.DeepClone());Reject(()=>RecordedLogPage.Read(duplicate));
        var channel=JObject.Parse("{\"series_idx\":37,\"entity_idx\":7,\"column\":0,\"entity_path\":\"/signals/pressure\",\"style\":{\"name\":\"pressure\",\"unit\":\"Pa\",\"rgba\":[1,2,3,255],\"width\":2,\"marker_size\":3,\"visible\":true,\"points\":false,\"interpolation\":1,\"marker\":1,\"aggregation\":2}}");
        Check(PlotChannelStyle.Read(new JArray(channel))[0].Unit=="Pa","Recorded plot style/unit lost");
        foreach(var field in new[]{"width","marker_size"})foreach(var malformedValue in new[]{"-1","\"2\"","null","1e400"}){var copy=(JObject)channel.DeepClone();copy["style"]![field]=JToken.Parse(malformedValue);Reject(()=>PlotChannelStyle.Read(new JArray(copy)));}
        foreach(var field in new[]{"marker","interpolation","aggregation"}){var copy=(JObject)channel.DeepClone();copy["style"]![field]=0;Reject(()=>PlotChannelStyle.Read(new JArray(copy)));}
        Reject(()=>PlotChannelStyle.Read(new JArray(channel,channel.DeepClone())));
        var state=new SceneState();var document=JObject.Parse("{\"entity_idx\":7,\"entity_path\":\"/documents/a\",\"text\":\"source **text**\",\"media_type\":\"text/markdown\",\"truncated\":false}");
        state.Apply(new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=7,kind="text_document",Parameters=new JObject{["document"]=document}}}});
        var wrong=(JObject)document.DeepClone();wrong["entity_idx"]=9;
        Reject(()=>state.Apply(new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=9,kind="text_document",Parameters=new JObject{["document"]=document}}}}));
        Check(state.Entities.ContainsKey(new PresentationKey(0,7)),"Invalid document scene partially published");
        Console.WriteLine("PASS: rich SERS independent trace/band/envelope goldens, legacy layouts, malformed sections, bounded recycled rows, safe Markdown and source log paging");
    }
}
