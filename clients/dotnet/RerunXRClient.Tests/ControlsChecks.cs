using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class LinkControlChecks
{
 public static async Task Run()
 {
static JObject Frame(ulong revision,string? mode="follow_live",double speed=.5)=>new JObject{{"group","shared"},{"store_id","Recording:original:uuid"},{"timeline","log_time"},{"time",9007199254740993L},{"revision",revision},{"playback",mode==null?JValue.CreateNull():new JObject{{"mode",mode},{"speed",speed}}}};
static void Check(bool value){if(!value)throw new Exception("Linked playback invariant failed");}
static void Reject(JObject value){try{LinkedClock.Parse(value);}catch(InvalidDataException){return;}throw new Exception("Malformed clock accepted");}
var state=new LinkedPlayback();state.SetSource("Recording:original:uuid","log_time");Check(state.Join(Frame(9007199254740993UL)));Check(state.Current!.Value.Time==9007199254740993L);Check(state.Join(Frame(9007199254740993UL)));Check(!state.Join(Frame(9007199254740993UL,"paused")));
foreach(var mode in new[]{"playing","paused","follow_live"})foreach(var speed in new[]{.5,1.0,2.0,3.0,5.0,10.0}){var frame=Frame(state.Current!.Value.Revision+1,mode,speed);Check(state.Import(frame));Check(state.Current!.Value.Speed==speed);Check(!state.Import(frame));}
var previous=state.Current!.Value.Revision;
Check(state.Import(Frame(previous+1,null)));Check(state.Current!.Value.Mode==null);
var wrong=Frame(previous+2);wrong["store_id"]="other";Check(!state.Import(wrong));Check(state.Current!.Value.Revision==previous+1);
state.Leave();Check(!state.Import(Frame(previous+2)));Check(!state.Join(Frame(previous)));Check(!state.Join(Frame(previous+1)));Check(state.Join(Frame(previous+2)));
state.SetSource("other","log_time");Check(state.Current==null);Check(!state.Join(Frame(ulong.MaxValue)));
foreach(var key in new[]{"time","revision"}){var bad=Frame(1);bad[key]=1.5;Reject(bad);bad=Frame(1);bad[key]="1";Reject(bad);}
var invalid=Frame(1);invalid["time"]=long.MinValue;Reject(invalid);Reject(Frame(1,"bogus"));Reject(Frame(1,"playing",1.25));
var maximum=Frame(ulong.MaxValue);maximum["time"]=long.MaxValue;Check(LinkedClock.Parse(maximum).Revision==ulong.MaxValue);
Console.WriteLine("PASS exact i64/u64 clocks, all eighteen mode/speed changes, desktop cursor-only, stale/no-echo, source/leave revocation and malformed controls");

// A receive can precede the sender's queued completion on the owner context.
var heldSend=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var rapidFrames=new List<JObject>();
using(var rapid=new LinkCommands((frame,_)=>{rapidFrames.Add((JObject)frame);return rapidFrames.Count==1?heldSend.Task:Task.CompletedTask;})){
 rapid.Configure(JObject.Parse("{\"available\":true}"));rapid.SetSource("Recording:original:uuid","log_time");
 var joining=rapid.JoinAsync("shared",false,false,default);
 rapid.ReceiveResult(new JObject{{"request_id",rapidFrames[0]["request_id"]!.DeepClone()},{"ok",true},{"linked",true},{"update",Frame(1,"paused",1)}});
 var leaving=rapid.LeaveAsync(default);
 Check(rapidFrames.Count==2&&!leaving.IsCompleted);
 heldSend.SetResult();await joining;
 rapid.ReceiveResult(new JObject{{"request_id",rapidFrames[1]["request_id"]!.DeepClone()},{"ok",true},{"linked",false}});
 await leaving.WaitAsync(TimeSpan.FromSeconds(2));Check(!rapid.Current.HasValue);
}
Console.WriteLine("PASS acknowledged join immediately admits leave; old sender completion preserves the newer transaction");

var frames=new List<JObject>();
using var controls=new LinkCommands((frame,cancellation)=>{frames.Add((JObject)frame);return Task.CompletedTask;});
controls.Configure(JObject.Parse("{\"available\":true,\"desktop_available\":false}"));
controls.SetSource("Recording:source:exact-id","timestamp");
var joined=controls.JoinAsync("production",false,false,default);
var id=StrictJson.Unsigned64(frames[0]["request_id"]);
controls.ReceiveResult(JObject.Parse("{\"request_id\":"+id+",\"ok\":true,\"linked\":true,\"update\":{\"group\":\"production\",\"revision\":1000,\"store_id\":\"Recording:source:exact-id\",\"timeline\":\"timestamp\",\"time\":9007199254740993,\"playback\":{\"mode\":\"playing\",\"speed\":0.5}}}"));
await joined;
if(controls.Current?.Time!=9007199254740993||frames.Count!=1)throw new Exception("Typed explicit join failed");
Check(controls.ReceiveUpdate(JObject.Parse("{\"group\":\"production\",\"revision\":1001,\"store_id\":\"Recording:source:exact-id\",\"timeline\":\"timestamp\",\"time\":9007199254740994,\"playback\":{\"mode\":\"follow_live\",\"speed\":2}}")));
Check(!controls.ReceiveUpdate(JObject.Parse("{\"group\":\"production\",\"revision\":1001,\"store_id\":\"Recording:source:exact-id\",\"timeline\":\"timestamp\",\"time\":9007199254740994,\"playback\":{\"mode\":\"follow_live\",\"speed\":2}}")));
if(frames.Count!=1||controls.Current?.Mode!=LinkedPlaybackMode.FollowLive)throw new Exception("Import echoed a request");
var issuerUpdate=JObject.Parse("{\"group\":\"production\",\"revision\":1002,\"store_id\":\"Recording:source:exact-id\",\"timeline\":\"timestamp\",\"time\":9007199254740995,\"playback\":{\"mode\":\"playing\",\"speed\":0.5}}");
Check(!controls.ReceiveFrame(new JObject{{"type","link_update"},{"local_commit",true},{"update",issuerUpdate}}));
Check(controls.Current?.Speed==.5&&controls.Current?.Revision==1002&&frames.Count==1);
var peerUpdate=(JObject)issuerUpdate.DeepClone();peerUpdate["revision"]=1003;
Check(controls.ReceiveFrame(new JObject{{"type","link_update"},{"update",peerUpdate}}));
Check(!controls.ReceiveFrame(new JObject{{"type","link_update"},{"local_commit",true},{"update",issuerUpdate}}));
try{controls.ReceiveFrame(new JObject{{"local_commit","true"},{"update",peerUpdate}});throw new Exception("Malformed local_commit accepted");}catch(InvalidDataException){}
Console.WriteLine("M6_ISSUER_COMMIT_METADATA_NO_NAVIGATION_PASS");
controls.SetSource("other","timestamp");if(controls.Current.HasValue)throw new Exception("Source change retained link");
Console.WriteLine("M6_TYPED_LINK_NO_ECHO_SOURCE_RESET_PASS");
 }
}

static class WritebackControlChecks
{
 public static async Task Run()
 {
static void Assert(bool ok,string message){if(!ok)throw new Exception(message);}
var sent=new List<JObject>();
using var controls=new WritebackCommands((frame,_)=>{sent.Add((JObject)frame);return Task.CompletedTask;});
controls.Configure(JObject.Parse("{\"available\":true,\"kinds\":[\"twist\",\"click\",\"stop\",\"heartbeat\"]}"));
var motion=controls.TwistAsync(new[]{.5,0d,0},new[]{0d,0,.8},default);
Assert(!motion.IsCompleted&&controls.PendingCount==1,"Queue admission claimed delivery");
var id=sent[0]["request_id"]!.Value<ulong>();
controls.Receive(new JObject{{"request_id",id+1},{"kind","twist"},{"ok",true}});
controls.Receive(new JObject{{"request_id",id},{"kind","stop"},{"ok",true}});
Assert(!motion.IsCompleted,"Wrong ID/kind completed movement");
for(var i=0;i<1000;i++){try{await controls.TwistAsync(new[]{.1,0d,0},new double[3],default);throw new Exception("Unbounded admission");}catch(InvalidOperationException){}}
Assert(sent.Count==1&&controls.PendingCount==1,"Pressure queued movement");
var stop=controls.StopAsync(default);var coalescedStop=controls.StopAsync(default);Assert(sent.Count==2,"Repeated Stop grew the priority queue");Assert(sent.Count==2&&controls.PendingCount==2,"Priority Stop blocked behind motion");
controls.Receive(new JObject{{"request_id",sent[1]["request_id"]!.Value<ulong>()},{"kind","stop"},{"ok",true}});await stop;await coalescedStop;
controls.Receive(new JObject{{"request_id",id},{"kind","twist"},{"ok",false},{"reason","Invalidated by Stop"}});
try{await motion;throw new Exception("Failed delivery reported success");}catch(InvalidOperationException){}
Assert(controls.PendingCount==0,"Pending requests leaked");
var click=controls.ClickAsync(9007199254740993,ulong.MaxValue,default);
var frame=sent[^1];Assert(frame["selection_request_id"]!.Value<ulong>()==9007199254740993&&frame["offer_id"]!.Value<ulong>()==ulong.MaxValue,"Exact credential lost");Assert(frame["pos"]==null&&frame["entity_path"]==null,"Client substituted hit coordinates");
controls.Receive(new JObject{{"request_id",frame["request_id"]!.Value<ulong>()},{"kind","click"},{"ok",true}});await click;
var sourceMotion=controls.TwistAsync(new[]{.4,0d,0},new double[3],default);
var sourceRevision=controls.SourceRevision;
controls.SourceChanged();
try{await sourceMotion;throw new Exception("Recording switch retained motion acknowledgment");}catch(InvalidOperationException){}
Assert(controls.SourceRevision==sourceRevision+1&&controls.Supports("twist")&&controls.PendingCount==0,"Recording switch must advance capture epoch and preserve negotiated capability");
controls.SourceChanged();Assert(controls.SourceRevision==sourceRevision+2,"Repeated source switch lost epoch");
var heartbeat=controls.HeartbeatAsync(default);controls.Reset("Source changed");
try{await heartbeat;throw new Exception("Source reset retained pending command");}catch(InvalidOperationException){}
Assert(controls.PendingCount==0&&!controls.Available,"Source reset leaked state");
try{await controls.TwistAsync(new[]{double.NaN,0d,0},new double[3],default);throw new Exception("NaN accepted");}catch(ArgumentException){}
Console.WriteLine("Writeback delivery correlation, priority Stop, pressure bounds, exact hit credentials and source reset PASS");
 }
}

static class TeleopControlChecks
{
 public static async Task Run()
 {
static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
var first=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var wire=new List<TeleopCommands.Command>();var errors=new List<Exception>();
var driver=new TeleopCommands(async (command,cancellation)=>{wire.Add(command);if(wire.Count==1){entered.SetResult();await first.Task.WaitAsync(cancellation);}},errors.Add);
driver.SetConnected(true);driver.Twist(new[]{1d,0d,0d},new double[3]);
var pump=driver.PumpAsync(default);await entered.Task;
for(var i=0;i<100000;i++)driver.Twist(new[]{(double)i,0d,0d},new double[3]);
Require(driver.PendingCount==1,"Velocity pressure grew a request queue");
Require(ReferenceEquals(pump,driver.PumpAsync(default)),"Pump calls created competing send loops");
driver.Stop();Require(driver.PendingCount==1,"Stop did not clear queued velocity");
first.SetResult();await pump;
Require(wire.Count==2&&wire[1].Stop,"Stale movement followed Stop");
Require(driver.PendingCount==0&&errors.Count==0,"Completed pump leaked state");
driver.Twist(new[]{2d,0d,0d},new double[3]);driver.SetConnected(false);
await driver.PumpAsync(default);Require(wire.Count==2,"Unavailable adapter received motion");
driver.SetConnected(true);await driver.PumpAsync(default);
Require(wire.Count==3&&wire[2].Stop,"Reconnect replayed velocity instead of Stop");
try{driver.Twist(new[]{double.NaN,0d,0d},new double[3]);throw new Exception("Nonfinite velocity accepted");}catch(ArgumentException){}
var failures=0;var stopped=false;
var fail=new TeleopCommands((command,_)=>{if(command.Stop){stopped=true;return Task.CompletedTask;}throw new IOException("mock send failure");},_=>failures++);
fail.SetConnected(true);fail.Twist(new double[3],new double[3]);await fail.PumpAsync(default);
Require(failures==1&&stopped&&fail.PendingCount==0,"Delivery failure did not attempt Stop");
Console.WriteLine("TELEOP_COMMAND_PRESSURE_STOP_RECONNECT_PASS");

var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var priorityWire=new List<bool>();
var priority=new TeleopCommands(async(command,_)=>{priorityWire.Add(command.Stop);if(!command.Stop)await blocked.Task;},error=>throw error);
priority.SetConnected(true);priority.Twist(new double[3],new double[3]);var oldDelivery=priority.PumpAsync(default);
priority.Stop();await priority.PumpAsync(default);
Require(priorityWire.Count==2&&priorityWire[1]&&!oldDelivery.IsCompleted,"Release Stop waited for the old delivery acknowledgment");
blocked.SetResult();await oldDelivery;
Require(priorityWire.Count==2,"Old delivery replayed movement after priority Stop");
Console.WriteLine("TELEOP_PRIORITY_STOP_BEFORE_OLD_ACK_PASS");
 }
}
