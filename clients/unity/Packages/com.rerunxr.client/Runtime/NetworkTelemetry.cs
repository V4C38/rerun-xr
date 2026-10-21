#nullable enable
using System;
using System.IO;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client {
 /// <summary>Actual framed egress counters on the server's monotonic clock.
 /// These measure WebSocket output and exclude TLS/TCP/IP or physical Wi-Fi rates.</summary>
 public readonly struct NetworkCancellation {
  public readonly ulong TransferId;public readonly bool Started;public readonly ulong? BlobId;
  public NetworkCancellation(JObject message){TransferId=StrictJson.Unsigned64(message["transfer_id"]);if(TransferId==0||message["started"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid network cancellation identity/state");Started=(bool)message["started"]!;var blob=message["blob_id"];BlobId=blob==null||blob.Type==JTokenType.Null?(ulong?)null:StrictJson.Unsigned64(blob);}
 }
 public sealed class NetworkTelemetry {
  public readonly ulong WireBytes,Messages,Segments,QueuedBytes,PeakQueueBytes;
  public readonly double ElapsedSeconds;
  public NetworkTelemetry(JObject message){
   WireBytes=StrictJson.Unsigned64(message["wire_bytes"]);Messages=StrictJson.Unsigned64(message["messages"]);Segments=StrictJson.Unsigned64(message["segments"]);QueuedBytes=StrictJson.Unsigned64(message["queued_bytes"]);PeakQueueBytes=StrictJson.Unsigned64(message["peak_queue_bytes"]);
   var elapsed=message["elapsed_seconds"];if(elapsed?.Type!=JTokenType.Float&&elapsed?.Type!=JTokenType.Integer)throw new InvalidDataException("Network clock is missing");ElapsedSeconds=(double)elapsed!;
   if(double.IsNaN(ElapsedSeconds)||double.IsInfinity(ElapsedSeconds)||ElapsedSeconds<0||Segments>Messages||QueuedBytes>PeakQueueBytes||PeakQueueBytes>136UL*1024*1024+65536)throw new InvalidDataException("Network counters exceed transport bounds");
   if(message["budget"]?.Type!=JTokenType.Object)throw new InvalidDataException("Network budget summary missing");
   var budget=(JObject)message["budget"]!;if(budget["enabled"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Network budget state missing");
   bool enabled=(bool)budget["enabled"]!;var cap=budget["max_bitrate_mbps"];if(cap==null||enabled&&(cap.Type!=JTokenType.Integer&&cap.Type!=JTokenType.Float)||!enabled&&cap.Type!=JTokenType.Null)throw new InvalidDataException("Invalid network cap state");
   if(enabled){double limit=(double)cap;if(double.IsNaN(limit)||double.IsInfinity(limit)||limit<1||limit>1024)throw new InvalidDataException("Invalid network cap");}
   foreach(var key in new[]{"forecast_bps","protocol_bps","native_bps"}){var value=budget[key];if(value==null||value.Type!=JTokenType.Null&&value.Type!=JTokenType.Integer)throw new InvalidDataException("Invalid network forecast");if(value.Type==JTokenType.Integer)_ = StrictJson.Unsigned64(value);}
   var request=budget["request_id"];if(request!=null&&request.Type!=JTokenType.Null&&(request.Type!=JTokenType.Integer||StrictJson.Unsigned64(request)==0))throw new InvalidDataException("Invalid network request identity");
  }
 }
 public sealed class NetworkRateWindow {
  NetworkTelemetry? previous;ulong bytes;double time;bool initialized;
  public double? MegabitsPerSecond{get;private set;}
  public void Apply(NetworkTelemetry next){
   if(previous!=null&&(next.ElapsedSeconds<previous.ElapsedSeconds||next.WireBytes<previous.WireBytes||next.Messages<previous.Messages||next.Segments<previous.Segments||next.PeakQueueBytes<previous.PeakQueueBytes))throw new InvalidDataException("Network counters moved backwards");
   if(!initialized){bytes=next.WireBytes;time=next.ElapsedSeconds;initialized=true;}
   else if(next.ElapsedSeconds-time>=.5){MegabitsPerSecond=(next.WireBytes-bytes)*8.0/1000000/(next.ElapsedSeconds-time);bytes=next.WireBytes;time=next.ElapsedSeconds;}
   previous=next;
  }
 }
}
