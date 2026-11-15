#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
static class HostProof
{
 static void Need(bool valid,string reason){if(!valid)throw new Exception(reason);}
 public static async Task Run(string[] args)
 {
  Need(args.Length==3||args.Length==4,"origin status output [owned synthetic live control directory]");var origin=new Uri(args[0]);var status=new Uri(args[1]);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));using var local=new HttpClient(new HttpClientHandler{UseProxy=false});
  var html=await local.GetStringAsync(status);Need(!html.Contains("innerHTML"),"Status paths must never use innerHTML");
  var svg=System.Xml.Linq.XElement.Parse(await local.GetStringAsync(new Uri(status,"api/qr.svg")));int qrWidth=(int)svg.Attribute("width"),qrHeight=(int)svg.Attribute("height");Need(qrWidth<=1024&&qrHeight<=1024,"Bounded server QR");var qrPixels=new byte[qrWidth*qrHeight];Array.Fill(qrPixels,(byte)255);var path=svg.Elements().First(e=>e.Name.LocalName=="path").Attribute("d").Value;
  foreach(System.Text.RegularExpressions.Match rectangle in System.Text.RegularExpressions.Regex.Matches(path,@"M(\d+) (\d+)h(\d+)v(\d+)H(\d+)V(\d+)")){int x=int.Parse(rectangle.Groups[1].Value),y=int.Parse(rectangle.Groups[2].Value),w=int.Parse(rectangle.Groups[3].Value),h=int.Parse(rectangle.Groups[4].Value);for(int yy=y;yy<y+h;yy++)for(int xx=x;xx<x+w;xx++)qrPixels[yy*qrWidth+xx]=0;}
  var target=new QrFrameDecoder().Decode(qrPixels,qrWidth,qrHeight);Need(target!=null,"Actual host SVG did not decode endpoint QR");
  Need(target.Endpoint==new UriBuilder("ws",origin.IdnHost,origin.Port,"/rerun-xr").Uri,"QR advertised a different endpoint");
  using var session=new RerunXRSession{MaxPoints=32768,ClientDevice="Production host proof"};await session.ConnectAsync(target,timeout.Token);Need(await session.ReceiveAsync(timeout.Token)=="hello","Plain production host hello");
  long scenes=0;while(scenes==0){var type=await session.ReceiveAsync(timeout.Token);if(type=="recordings"&&session.Recordings.Count>1)await session.SendAsync(new{type="recording_request",store_id=(string)session.Recordings[0]["store_id"]},timeout.Token);if(type=="scene")scenes++;}
  var liveAdvances=0;
  if(args.Length==4){var control=Path.GetFullPath(args[3]);var builds=Path.GetFullPath(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new Exception("External build directory required"));Need(control.StartsWith(builds+Path.DirectorySeparatorChar,StringComparison.Ordinal),"Live control must stay under external builds");var firstTime=session.Timeline.Current.t;if(File.ReadAllText(Path.Combine(control,"published")).Trim()=="static"){Need(session.ActiveTimeline.IsNavigation,"Synthetic startup already invented a recorded clock");File.WriteAllText(Path.Combine(control,"command"),"native");while(session.ActiveTimeline==null||session.ActiveTimeline.IsNavigation||!session.Scene.MatchesCursor("recording",1792330155551222001L)){if(await session.ReceiveAsync(timeout.Token)=="scene")liveAdvances++;}Need(session.Timeline.Current.t==1792330155551222001L,"Startup clock promotion did not preserve exact source nanoseconds");}else{await session.SetFollowLiveAsync(true,timeout.Token);File.WriteAllText(Path.Combine(control,"command"),"1");while(liveAdvances<2||session.Timeline.Current.t<=firstTime){if(await session.ReceiveAsync(timeout.Token)=="scene")liveAdvances++;}}}
  Need(session.Scene.Representations.Any(),"Actual source scene is empty");var entityCount=session.Scene.Representations.Count();await Task.Delay(600,timeout.Token);var state=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/status")));var client=state["summary"]["clients"].First(value=>(string)value["name"]=="Production host proof");Need((bool)client["connected"]&&(int)client["scene_bytes"]>0,"Connected scene absent from status");Need((int)state["summary"]["sources"][0]["store_count"]>0,"Status omitted real store catalog");
  var rates=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/clients/"+(string)client["id"]+"/rates?offset=0&limit=128")));Need((int)rates["total"]>0,"Per-entity rates absent");Need(((JArray)rates["rows"]).Count<=128,"Rate page exceeds bound");foreach(var row in rates["rows"]){Need(row["sample_time"].Type==JTokenType.Null||row["sample_time"].Type==JTokenType.String,"Browser source clock lost exact i64");Need((double)row["source_hz"]>=0&&(double)row["delivered_hz"]>=0,"Invalid source rates");}
  var memory=state["summary"]["memory"];if((long)memory["limit_bytes"]>0){Need((long)memory["charged_bytes"]<=(long)memory["limit_bytes"],"Shared source budget exceeded");}
  File.WriteAllText(args[2],new JObject{{"result","passed"},{"immediate_plain_connection",true},{"endpoint_qr_pixels",true},{"production_session",true},{"source_entities",entityCount},{"status_rate_rows",(int)rates["total"]},{"exact_clock_strings",true},{"live_scene_advances",liveAdvances},{"shared_memory",memory.DeepClone()},{"source_mode",state["summary"]["sources"][0]["mode"]},{"hardware_verified",false}}.ToString());Console.WriteLine("Production source → plain WebSocket → production C# Session + loopback status/rates passed.");
 }
}
