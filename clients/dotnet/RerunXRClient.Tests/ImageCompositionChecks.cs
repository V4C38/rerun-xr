using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class ImageCompositionChecks
{
    static void Check(bool value,string detail){if(!value)throw new Exception(detail);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed image composition accepted");}
    static JObject Base()=>JObject.Parse("{\"source_kind\":\"Image\",\"source_resolution\":[64,48],\"opacity\":0.5,\"filter\":3,\"draw_order\":-10,\"image_from_pixel\":[0,1,-1,0,3,5],\"image_layers\":[{\"source_kind\":\"SegmentationImage\",\"blob_id\":18446744073709551615,\"source_resolution\":[64,48],\"opacity\":0.25,\"filter\":1,\"draw_order\":0}],\"overlay_layers\":[{\"entity_idx\":7,\"entity_path\":\"/camera/points\",\"source_kind\":\"Points2D\",\"source_primitives\":1,\"draw_order\":30,\"primitives\":[{\"kind\":\"point\",\"positions\":[[8,9]],\"rgba\":[255,0,0,128],\"radius\":-2,\"closed\":false,\"source_instance\":0,\"label\":\"<b>literal</b>\"}]}]}");
    public static void Run()
    {
        var p=Base();var composition=ImageComposition.Read(p,new[]{1ul},new[]{ulong.MaxValue});
        Check(composition.Rasters.Length==2&&composition.RequiredIds.SequenceEqual(new[]{1ul,ulong.MaxValue}),"Image layer resources lost full uint64 identity");
        Check(composition.Rasters[0].Filter==3&&composition.Rasters[1].MinFilter==1&&composition.Rasters[0].MinFilter==2,"Image filtering semantics changed");
        Check(composition.OverlayVertices==48&&composition.Overlays[0].Primitives[0].Radius==-2&&composition.Overlays[0].Primitives[0].Label=="<b>literal</b>","Overlay source semantics lost");
        Reject(()=>ImageComposition.Read(p,new[]{1ul},Array.Empty<ulong>()));
        foreach(var field in new[]{"opacity","filter","draw_order"})foreach(var value in new[]{"\"1\"","null","1e100"}){var bad=(JObject)p.DeepClone();bad[field]=JToken.Parse(value);Reject(()=>ImageComposition.Read(bad,new[]{1ul},new[]{ulong.MaxValue}));}
        foreach(var value in new[]{"0","4","1.5","\"2\""}){var bad=(JObject)p.DeepClone();bad["filter"]=JToken.Parse(value);Reject(()=>ImageComposition.Read(bad,new[]{1ul},new[]{ulong.MaxValue}));}
        var duplicate=(JObject)p.DeepClone();((JArray)duplicate["image_layers"]!).Add(duplicate["image_layers"]![0]!.DeepClone());Reject(()=>ImageComposition.Read(duplicate,new[]{1ul},new[]{ulong.MaxValue}));
        var unknown=(JObject)p.DeepClone();unknown["image_layers"]![0]!["source_kind"]="Unsupported";Reject(()=>ImageComposition.Read(unknown,new[]{1ul},new[]{ulong.MaxValue}));
        foreach(var member in new[]{"radius","closed","source_instance"}){var bad=(JObject)p.DeepClone();bad["overlay_layers"]![0]!["primitives"]![0]![member]="bad";Reject(()=>ImageComposition.Read(bad,new[]{1ul},new[]{ulong.MaxValue}));}
        var geometry=(JObject)p.DeepClone();var primitives=(JArray)geometry["overlay_layers"]![0]!["primitives"]!;var primitive=primitives[0]!.DeepClone();primitive["label"]=null;primitives.Clear();for(int i=0;i<1251;i++)primitives.Add(primitive.DeepClone());geometry["overlay_layers"]![0]!["source_primitives"]=1251;Reject(()=>ImageComposition.Read(geometry,new[]{1ul},new[]{ulong.MaxValue}));
        var canvas=Base();canvas["overlay_only"]=true;canvas["image_layers"]=new JArray();var overlay=ImageComposition.Read(canvas,Array.Empty<ulong>(),Array.Empty<ulong>());Check(overlay.OverlayOnly&&overlay.RequiredIds.Length==0&&overlay.Overlays.Length==1,"Overlay-only canvas fabricated raster");
        Reject(()=>ImageComposition.Read(canvas,new[]{1ul},Array.Empty<ulong>()));
        var flag=Base();flag["overlay_only"]="true";Reject(()=>ImageComposition.Read(flag,new[]{1ul},new[]{ulong.MaxValue}));
        var anchor=Base();anchor["overlay_layers"]![0]!["primitives"]![0]!["label_position"]=new JArray(12,8);Check(ImageComposition.Read(anchor,new[]{1ul},new[]{ulong.MaxValue}).Overlays[0].Primitives[0].LabelPosition!.SequenceEqual(new[]{12f,8f}),"Shared label anchor changed");anchor["overlay_layers"]![0]!["primitives"]![0]!["label_position"]=new JArray(1);Reject(()=>ImageComposition.Read(anchor,new[]{1ul},new[]{ulong.MaxValue}));
        var singular=Base();singular["image_from_pixel"]=new JArray(0,0,0,0,3,5);Check(ImageComposition.Read(singular,new[]{1ul},new[]{ulong.MaxValue}).Rasters.Length==2,"Valid collapsed image transform rejected");
    }
}
