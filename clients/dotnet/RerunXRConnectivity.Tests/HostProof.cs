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
  var html=await local.GetStringAsync(status);var csrf=System.Text.RegularExpressions.Regex.Match(html,"const proof='([a-f0-9]{64})'").Groups[1].Value;Need(csrf.Length==64,"Loopback status proof");Need(!html.Contains("innerHTML"),"Status paths must never use innerHTML");
  var initial=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/status")));string code=null;using var pairing=new PairClient(origin);var pending=pairing.PairAsync((string)initial["pin"],"Production host proof",prompt=>code=prompt.Comparison,timeout.Token);
  while(code==null){if(pending.IsCompleted)await pending;await Task.Delay(10,timeout.Token);}
  Need(!pending.IsCompleted,"Credentials precede host approval");var approvalState=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/status")));var challenge=approvalState["pending"].First();Need((string)challenge["comparison"]==code,"Independent host comparison");
  using(var request=new HttpRequestMessage(HttpMethod.Post,new Uri(status,"api/pair/"+(string)challenge["id"]+"/approve"))){request.Headers.Add("X-Rerun-Status",csrf);request.Content=new StringContent(new JObject{{"comparison",code}}.ToString(),System.Text.Encoding.UTF8,"application/json");using var reply=await local.SendAsync(request);reply.EnsureSuccessStatusCode();}
  var credentials=await pending;
  var svg=System.Xml.Linq.XElement.Parse(await local.GetStringAsync(new Uri(status,"api/qr.svg")));int qrWidth=(int)svg.Attribute("width"),qrHeight=(int)svg.Attribute("height");Need(qrWidth<=1024&&qrHeight<=1024,"Bounded server QR");var qrPixels=new byte[qrWidth*qrHeight];Array.Fill(qrPixels,(byte)255);var path=svg.Elements().First(e=>e.Name.LocalName=="path").Attribute("d").Value;
  foreach(System.Text.RegularExpressions.Match rectangle in System.Text.RegularExpressions.Regex.Matches(path,@"M(\d+) (\d+)h(\d+)v(\d+)H(\d+)V(\d+)")){int x=int.Parse(rectangle.Groups[1].Value),y=int.Parse(rectangle.Groups[2].Value),w=int.Parse(rectangle.Groups[3].Value),h=int.Parse(rectangle.Groups[4].Value);for(int yy=y;yy<y+h;yy++)for(int xx=x;xx<x+w;xx++)qrPixels[yy*qrWidth+xx]=0;}
  var scanned=new QrFrameDecoder().Decode(qrPixels,qrWidth,qrHeight);Need(scanned?.BootstrapCode!=null,"Actual host SVG did not decode compact QR");var qrCredentials=await scanned.ResolveBootstrapAsync(timeout.Token);Need(qrCredentials.Token==credentials.Token&&qrCredentials.ServerId==credentials.ServerId&&qrCredentials.SourceId==credentials.SourceId,"Pinned QR bootstrap differs from PIN source binding");
  var wrongQr=ConnectionCredentials.Parse("rerun-xr://"+origin.Authority+"/q?c="+scanned.BootstrapCode+"&fp="+new string('0',64));try{await wrongQr.ResolveBootstrapAsync(timeout.Token);throw new Exception("Wrong QR fingerprint accepted");}catch(HttpRequestException){}

  using(var rejected=new RerunXRSession())
  {
   var wrong=new ConnectionCredentials(credentials.Endpoint,credentials.Token,credentials.ServerId,credentials.SourceId,new string('0',64));
   try{await rejected.ConnectAsync(wrong,timeout.Token);throw new Exception("Incorrect TLS leaf accepted");}catch(System.Net.WebSockets.WebSocketException){}
   Need(rejected.Hello==null,"Rejected certificate published hello");
  }
  foreach(var wrong in new[]{new ConnectionCredentials(credentials.Endpoint,new string('x',64),credentials.ServerId,credentials.SourceId,credentials.CertificateSha256),new ConnectionCredentials(credentials.Endpoint,credentials.Token,credentials.ServerId,new string('0',64),credentials.CertificateSha256)})
  {
   using var rejected=new RerunXRSession();await rejected.ConnectAsync(wrong,timeout.Token);
   try{await rejected.ReceiveAsync(timeout.Token);throw new Exception("Rejected token/source published authenticated state");}catch(InvalidDataException error){Need(error.Message.StartsWith("unauthorized:",StringComparison.Ordinal),"Unexpected rejection diagnostic");}
   Need(rejected.Hello==null,"Rejected token/source published hello");
  }
  using var session=new RerunXRSession{MaxPoints=32768,ClientDevice="Production host proof"};await session.ConnectAsync(credentials,timeout.Token);Need(await session.ReceiveAsync(timeout.Token)=="hello","Pinned production host hello");
  long scenes=0;while(scenes==0){var type=await session.ReceiveAsync(timeout.Token);if(type=="recordings"&&session.Recordings.Count>1)await session.SendAsync(new{type="recording_request",store_id=(string)session.Recordings[0]["store_id"]},timeout.Token);if(type=="scene")scenes++;}
  var liveAdvances=0;
  if(args.Length==4){var control=Path.GetFullPath(args[3]);var builds=Path.GetFullPath(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??throw new Exception("External build directory required"));Need(control.StartsWith(builds+Path.DirectorySeparatorChar,StringComparison.Ordinal),"Live control must stay under external builds");var firstTime=session.Timeline.Current.t;if(File.ReadAllText(Path.Combine(control,"published")).Trim()=="static"){Need(session.ActiveTimeline.IsNavigation,"Synthetic startup already invented a recorded clock");File.WriteAllText(Path.Combine(control,"command"),"native");while(session.ActiveTimeline==null||session.ActiveTimeline.IsNavigation||!session.Scene.MatchesCursor("recording",1792330155551222001L)){if(await session.ReceiveAsync(timeout.Token)=="scene")liveAdvances++;}Need(session.Timeline.Current.t==1792330155551222001L,"Startup clock promotion did not preserve exact source nanoseconds");}else{await session.SetFollowLiveAsync(true,timeout.Token);File.WriteAllText(Path.Combine(control,"command"),"1");while(liveAdvances<2||session.Timeline.Current.t<=firstTime){if(await session.ReceiveAsync(timeout.Token)=="scene")liveAdvances++;}}}
  Need(session.Scene.Representations.Any(),"Actual source scene is empty");var entityCount=session.Scene.Representations.Count();await Task.Delay(600,timeout.Token);var state=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/status")));var client=state["summary"]["clients"].First(value=>(string)value["name"]=="Production host proof");Need((bool)client["authenticated"]&&(int)client["scene_bytes"]>0,"Authenticated scene absent from status");Need((int)state["summary"]["sources"][0]["store_count"]>0,"Status omitted real store catalog");
  var rates=JObject.Parse(await local.GetStringAsync(new Uri(status,"api/clients/"+(string)client["id"]+"/rates?offset=0&limit=128")));Need((int)rates["total"]>0,"Per-entity rates absent");Need(((JArray)rates["rows"]).Count<=128,"Rate page exceeds bound");foreach(var row in rates["rows"]){Need(row["sample_time"].Type==JTokenType.Null||row["sample_time"].Type==JTokenType.String,"Browser source clock lost exact i64");Need((double)row["source_hz"]>=0&&(double)row["delivered_hz"]>=0,"Invalid source rates");}
  var memory=state["summary"]["memory"];if((long)memory["limit_bytes"]>0){Need((long)memory["charged_bytes"]>=96L*1024*1024,"TLS/status reserve not charged");Need((long)memory["charged_bytes"]<=(long)memory["limit_bytes"],"Shared source budget exceeded");}
  File.WriteAllText(args[2],new JObject{{"result","passed"},{"production_pairing",true},{"compact_qr_pixels_and_pinned_resolution",true},{"production_session",true},{"wrong_certificate_rejected",true},{"wrong_token_rejected",true},{"wrong_source_rejected",true},{"source_entities",entityCount},{"status_rate_rows",(int)rates["total"]},{"exact_clock_strings",true},{"live_scene_advances",liveAdvances},{"shared_memory",memory.DeepClone()},{"source_mode",state["summary"]["sources"][0]["mode"]},{"hardware_verified",false}}.ToString());Console.WriteLine("Production source → TLS → production C# Session + loopback status/rates passed.");
 }
}
