using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Presentation
{
    public static class RecordedCameraFacts
    {
        public static string Describe(JToken recording,IEnumerable<JToken> cameras)
        {
            const string explanation="Colour images record the surroundings.";
            var camera=cameras?.FirstOrDefault();var resolution=camera?["projection"]?["resolution"] as JArray;
            if(resolution==null||resolution.Count!=2)return explanation;
            var details=resolution[0]+" × "+resolution[1]+" pixels";
            var path=(string)camera["entity_path"];
            var activity=(recording?["image_activity"] as JArray)?.FirstOrDefault(value=>(string)value["path"]==path);
            if(activity?["ranges"] is JArray ranges&&activity["sample_count"]!=null){decimal duration=0;foreach(var range in ranges.OfType<JArray>())if(range.Count==2)duration+=Math.Max(0,(decimal)range[1]-(decimal)range[0]);if(duration>0){decimal fps=(decimal)activity["sample_count"]*1000000000m/duration;details+=" · ~"+fps.ToString("0.#",CultureInfo.InvariantCulture)+" fps";}}
            return explanation+"\nRecorded: "+details;
        }
    }
}
