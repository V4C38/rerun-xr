using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class ClassRateChecks
{
    static void Check(bool condition,string reason) {if(!condition)throw new Exception(reason);}
    static SceneSnapshot Read(string json) => JsonConvert.DeserializeObject<SceneSnapshot>(json)!;
    public static void Run()
    {
        // Handwritten JSON is independent of the server serializer and client field defaults.
        const string golden="{\"type\":\"scene\",\"min_rate\":1,\"class_rates\":{\"points\":9,\"images\":10,\"depth\":5,\"meshes\":2},\"entities\":[{\"entity_idx\":7,\"view_id\":3,\"kind\":\"points\"}]}";
        var scene=new SceneState();scene.Apply(Read(golden));
        Check(scene.ClassRates.Count==4&&scene.ClassRates["points"]==9&&scene.ClassRates["images"]==10&&scene.ClassRates["depth"]==5&&scene.ClassRates["meshes"]==2&&scene.MinimumRate==1,"Independent class cap golden mismatch");
        var caps=scene.ClassRates;var entities=scene.Entities;var representations=scene.Representations;
        void Reject(SceneSnapshot invalid)
        {
            var rejected=false;try{scene.Apply(invalid);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"Malformed class caps accepted or wrong exception type");
            Check(ReferenceEquals(caps,scene.ClassRates)&&ReferenceEquals(entities,scene.Entities)&&ReferenceEquals(representations,scene.Representations)&&scene.MinimumRate==1,"Failed cap transaction changed live state");
        }
        foreach(var raw in new[]{"9.0","9.5","\"9\"","true","null","[]","{}","-1","0","11","2147483648","9223372036854775808","999999999999999999999999999999999999999999999999999999999"})
        {var invalid=JObject.Parse(golden);invalid["class_rates"]!["points"]=JToken.Parse(raw);Reject(invalid.ToObject<SceneSnapshot>()!);}
        foreach(var pair in new[]{("images",11),("depth",11),("meshes",3)})
        {var invalid=JObject.Parse(golden);invalid["class_rates"]![pair.Item1]=pair.Item2;Reject(invalid.ToObject<SceneSnapshot>()!);}
        foreach(var floor in new[]{double.NaN,double.NegativeInfinity,double.PositiveInfinity,0.0,0.99,2.01,3.0})
        {var invalid=Read(golden);invalid.min_rate=floor;Reject(invalid);}
        var belowFloor=Read(golden);belowFloor.min_rate=1.5;belowFloor.class_rates["images"]=1;Reject(belowFloor);
        var nullCaps=Read(golden);nullCaps.class_rates=null!;Reject(nullCaps);
        // Caps are staged before representations; a later representation error must roll both back.
        var duplicate=Read(golden);duplicate.class_rates["points"]=8;duplicate.entities=new[]{new SceneEntity{entity_idx=1},new SceneEntity{entity_idx=1}};Reject(duplicate);
        var minimum=Read("{\"min_rate\":2,\"class_rates\":{\"points\":2,\"images\":2,\"depth\":2,\"meshes\":2}}");scene.Apply(minimum);
        Check(scene.MinimumRate==2&&scene.ClassRates.Values.All(rate=>rate==2),"Valid common floor rejected");
        scene.Apply(Read("{\"entities\":[{\"entity_idx\":8}]}"));
        Check(scene.ClassRates.Count==0&&scene.MinimumRate==1&&scene.Entities.ContainsKey(new PresentationKey(0,8)),"Legacy scene retained stale caps or failed default floor");
        scene.Apply(Read("{\"class_rates\":{\"images\":9,\"future_class\":77}}"));
        Check(scene.ClassRates.Count==1&&scene.ClassRates["images"]==9,"Optional and future class metadata compatibility failed");
        var offline=Read("{\"class_rates\":{\"depth\":10}}");
        var restored=Read(JsonConvert.SerializeObject(offline));scene.Apply(restored);
        Check(scene.ClassRates["depth"]==10,"10 Hz offline depth cap failed scene serialization/admission");
        Console.WriteLine("PASS: independent scene class cap goldens, legacy omission, numeric bounds and transactional entity/cap rollback");
    }
}
