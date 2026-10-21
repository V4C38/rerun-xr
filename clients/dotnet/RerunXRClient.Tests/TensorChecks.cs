using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class TensorChecks
{
    static void Need(bool value,string message){if(!value)throw new Exception(message);}
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Malformed scalar tensor accepted");}
    public static void Run()
    {
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/tensors/scalar-image.json"));var frame=Convert.FromHexString((string)fixture["frame_hex"]!);var tile=new ScalarImageTile(frame);
        Need(tile.Header.BlobId==ulong.MaxValue&&tile.Width==2&&tile.Height==2,"Scalar IMG identity/dimensions");for(int p=0;p<4;p++)Need(BitConverter.SingleToUInt32Bits(tile.Scalar(p))==(uint)fixture["bits"]![p]!,"Scalar sample bits changed");
        for(int n=0;n<frame.Length;n++)Reject(()=>new ScalarImageTile(frame[..n]));foreach(int offset in new[]{4,28,29,30,31}){var bad=(byte[])frame.Clone();bad[offset]^=1;Reject(()=>new ScalarImageTile(bad));}Reject(()=>new ImageTile(frame));
        var parameters=JObject.FromObject(new{dimensions=new[]{new{size=2,name="height"},new{size=2,name="width"},new{size=8,name="slice"}},selection=new{width=new{dimension=1,invert=false},height=new{dimension=0,invert=false},indices=new Dictionary<string,long>{{"2",4}},sliders=new[]{2},source_width=2,source_height=2},width=2,height=2,value_range=new[]{0.0,1.0},gamma=1,colormap="Viridis",filter="Linear",static_data=false});
        var metadata=new TensorParameters(parameters);metadata.Validate(tile);Need(metadata.Colormap==6&&metadata.Filter==2,"Pinned Tensor style mapping");var controls=metadata.Controls();Need(controls["selection"]!["source_width"]==null&&controls["selection"]!["indices"]!["2"]!.Value<int>()==4,"Tensor control request shape");Need(controls["value_range"]!.Type==JTokenType.Null,"Style controls froze automatic source range");
        var cache=new BlobCache(1024);cache.Add(tile.Header.BlobId,frame);var entity=new SceneEntity{view_id=9,entity_idx=17,kind="tensor_panel",blob_ids=new[]{tile.Header.BlobId},Parameters=parameters};var scene=new SceneState();scene.Apply(new SceneSnapshot{entities=new[]{entity}},cache);var accepted=scene.Representations;
        foreach(var field in new[]{"gamma","value_range","dimensions","selection","colormap","filter","width"}){var bad=(JObject)parameters.DeepClone();bad[field]=field=="gamma"?0:field=="width"?3:JValue.CreateNull();entity.Parameters=bad;Reject(()=>scene.Apply(new SceneSnapshot{entities=new[]{entity}},cache));Need(ReferenceEquals(accepted,scene.Representations),"Bad Tensor metadata changed accepted scene");}
        var invalid=(JObject)parameters.DeepClone();invalid["selection"]!["indices"]!["2"]=8;Reject(()=>new TensorParameters(invalid));invalid=(JObject)parameters.DeepClone();invalid["selection"]!["sliders"]=new JArray(2,2);Reject(()=>new TensorParameters(invalid));
        tile.ReleaseEncodedInput();Need(tile.Frame.Length==0,"Scalar encoded input retained after upload");Console.WriteLine("PASS: independent scalar IMG bits/minor/layout and atomic Tensor selection/style/resource validation");
    }
}
