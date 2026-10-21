using System;using System.Linq;using System.IO;using Newtonsoft.Json.Linq;using RerunXR.Client;
internal static class RasterCanvasSnapshotChecks {
 static void Need(bool v,string reason){if(!v)throw new Exception(reason);}
 static ImageComposition Read(ulong id,long time,int x=100,bool overlay=false,long? sourcePts=null){var p=JObject.Parse("{source_resolution:[1920,1200],image_from_pixel:[1,0,0,1,0,0],source_kind:'VideoTranscode'}");p["sample_time"]=time;p["source_pts"]=sourcePts??time;if(overlay)p["overlay_layers"]=JArray.Parse("[{entity_idx:9,entity_path:'/camera/point',source_kind:'Points2D',source_primitives:1,image_from_pixel:[1,0,0,1,64,48],primitives:[{kind:'point',positions:[["+x+",200]],rgba:[0,255,0,255],radius:40,closed:false,source_instance:0}]}]");return ImageComposition.Read(p,new[]{id},Array.Empty<ulong>());}
 public static void Run(){
  var cache=new RasterCanvasSnapshots();var key=new PresentationKey(7,4);const long pts=1_777_436_785_402_035_001;
  var old=Read(1,pts);var full=Read(1,pts,100,true);cache.Add(key,old,full);cache.Protect(new[]{(key,old)});
  var pending=Read(2,pts+1);cache.Add(key,pending,Read(2,pts+1,900,true));
  Need(cache.TryGet(key,old,out var presented)&&presented!.Overlays[0].Primitives[0].Positions[0][0]==100,"Future overlays leaked to held JPEG");
  Need(cache.TryGet(key,pending,out var ready)&&ready!.Overlays[0].Primitives[0].Positions[0][0]==900,"New complete raster lost its overlay epoch");
  Need(!cache.TryGet(key,Read(1,pts+1),out _),"Identical bytes with distinct nanosecond source PTS falsely matched");
  Need(!cache.TryGet(key,Read(1,pts,sourcePts:pts+1),out _),"Identical logging time/blob with distinct original PTS falsely matched");
  var bytes=cache.Bytes;var count=cache.Count;try{cache.Add(key,old,Read(99,pts));throw new Exception("Ownership accepted");}catch(InvalidDataException){}
  Need(cache.Bytes==bytes&&cache.Count==count&&cache.TryGet(key,old,out _),"Rejected epoch mutated published metadata");
  for(ulong n=3;n<100;n++)cache.Add(key,Read(n,pts+(long)n),Read(n,pts+(long)n,checked((int)n),true));
  Need(cache.Count<=8&&cache.Bytes<=RasterCanvasSnapshots.MaximumBytes&&cache.TryGet(key,old,out _),"Pending churn evicted protected held raster");
  Need(!cache.TryGet(key,pending,out _),"Obsolete unprotected epoch not evicted");cache.Remove(key);Need(cache.Count==0&&cache.Bytes==0,"Hide/cancel did not dispose metadata");
  cache.Add(key,old,full);cache.Clear();Need(cache.Count==0&&cache.Bytes==0&&!cache.TryGet(key,old,out _),"Reset retained source epochs");
  Console.WriteLine("PASS raster canvas original i64 PTS, held JPEG overlay epoch, rejection atomicity, bounded churn, cancellation/reset disposal");
 }
}
