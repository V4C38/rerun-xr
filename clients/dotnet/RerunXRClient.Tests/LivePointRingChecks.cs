using RerunXR.Client;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Collections.Generic;
static class LivePointRingChecks
{
public static void Run()
{
static void Need(bool value,string message){if(!value)throw new Exception(message);}
static void Reject(Action a){try{a();}catch(InvalidOperationException){return;}throw new Exception("Impossible allocation was accepted");}
static int Upload(PointSlotPolicy policy,ulong id,ISet<int>? gpu=null){Need(policy.TryReserve(id,gpu??new HashSet<int>(),out var write),"Expected free upload slot");Need(!policy.TrySlot(id,out _),"Unfinished upload became drawable");policy.Complete(write);Need(policy.TrySlot(id,out var slot)&&slot==write.Slot,"Completed upload slot mismatch");return slot;}
var p=new PointSlotPolicy(6);p.Begin(new ulong[]{100,101,1,2},new ulong[]{1,2},2);
Need(Upload(p,100)==2&&Upload(p,101)==3&&Upload(p,1)==0&&Upload(p,2)==1,"Default ring/static partition differs from independent expected slots");
p.Begin(new ulong[]{100,101,2,3},new ulong[]{2,3},2);
Need(!p.TryReserve(3,new HashSet<int>{0},out _)&&p.TrySlot(1,out var previous)&&previous==0,"Unsatisfied GPU fence overwrote prior scan");
Need(Upload(p,3)==0&&!p.TrySlot(1,out _)&&p.TrySlot(2,out var second)&&second==1,"Round-robin replaced a visible accumulation scan");
p.Begin(new ulong[]{100,101,2,3,4},new ulong[]{2,3,4},2);Need(p.LiveSlots==3&&Upload(p,4)==4,"Visible accumulation did not grow bounded region");
var slots=new Dictionary<ulong,int>();foreach(var id in p.ResidentIds){p.TrySlot(id,out var slot);slots[id]=slot;}
Reject(()=>p.Begin(new ulong[]{100,101,2,3,4,5,6},new ulong[]{2,3,4,5,6},2));foreach(var value in slots)Need(p.TrySlot(value.Key,out var slot)&&slot==value.Value,"Impossible partition was not atomic");
// Mode/rate reclassification migrates region membership, never immutable bytes.
p.Begin(new ulong[]{100,101,2,3,4},new ulong[]{100,3},2);foreach(var value in slots)Need(p.TrySlot(value.Key,out var slot)&&slot==value.Value,"Region migration moved bytes or required cache copies");Need(p.IsLiveSlot(slots[100])&&p.IsLiveSlot(slots[3])&&!p.IsLiveSlot(slots[2]),"Reclassification partition incorrect");
p.Begin(new ulong[]{100,101,2,3,4},Array.Empty<ulong>(),2);Need(p.LiveSlots==0,"Paused source kept stale live classification");
// Missing blobs and no upload credit do not reserve/evict anything: Begin only.
long evicted=p.Evictions;p.Begin(new ulong[]{100,101,2,3,4,9},new ulong[]{9},2);Need(p.ResidentCount==5&&p.Evictions==evicted,"Missing blob wait evicted resident points");
Need(p.TryReserve(9,new HashSet<int>(),out var pending),"Free reservation unavailable");Reject(()=>p.TryReserve(9,new HashSet<int>(),out _));Reject(()=>p.Begin(new ulong[]{9},new ulong[]{9},2));Need(!p.TrySlot(9,out _),"Pending upload is visible");p.Abort(pending);Need(p.UploadingCount==0&&!p.TrySlot(9,out _),"Cancelled upload leaked ownership");
// Independent static LRU expectation: touching id100 makes id101 the oldest.
var lru=new PointSlotPolicy(3);lru.Begin(new ulong[]{100,101},Array.Empty<ulong>(),1);Upload(lru,100);Upload(lru,101);lru.Begin(new ulong[]{100,102},Array.Empty<ulong>(),1);Upload(lru,102);lru.Begin(new ulong[]{100,103},Array.Empty<ulong>(),1);Need(Upload(lru,103)==1&&!lru.TrySlot(101,out _),"Static LRU evicted visible/static presence");
SceneEntity Part(uint id,double source,double delivered,string cls="points")=>new SceneEntity{entity_idx=id,kind="points",blob_ids=new[]{(ulong)id},rate=new Rate{source_hz=source,delivered_hz=delivered},Parameters=new JObject{{"rate_class",cls}}};
var parts=new[]{Part(1,0,10),Part(2,10,1),Part(3,10,2),Part(4,10,10,"meshes"),Part(5,double.NaN,10)};
Need(LivePointClassification.Collect(parts,false).Count==0&&LivePointClassification.Collect(parts,true).SetEquals(new ulong[]{3}),"Live mode/rate/source-class threshold fabricated scan activity");
var defaults=new PointSlotPolicy(64);defaults.Begin(new ulong[]{1000,1},new ulong[]{1});Need(defaults.LiveSlots==32,"Default live region is not32slots");Upload(defaults,1000);Upload(defaults,1);
var many=Enumerable.Range(1,33).Select(v=>(ulong)v).ToArray();defaults.Begin(many.Append(1000UL),many);Need(defaults.LiveSlots==33,"More than32 visible live tiles were silently evicted");foreach(var id in many)if(!defaults.TrySlot(id,out _))Upload(defaults,id);Need(defaults.ResidentCount==34&&defaults.TrySlot(1000,out _),"Expanded live accumulation displaced static presence");
// Clearing source ownership does not retire physical GPU reads. Submission alone
// is also insufficient: a replacement may reuse the slot only after that fence passes.
var reopened=new PointSlotPolicy(1);reopened.Begin(new ulong[]{500},Array.Empty<ulong>(),1);var oldSlot=Upload(reopened,500);
var gpuReads=new HashSet<int>{oldSlot};reopened.Clear();reopened.Begin(new ulong[]{501},Array.Empty<ulong>(),1);
Need(!reopened.TryReserve(501,gpuReads,out _),"Source reset overwrote a queued GPU draw");
bool submitted=false;Need(!submitted&&!reopened.TryReserve(501,gpuReads,out _),"An unsubmitted fence allowed slot reuse");
submitted=true;Need(submitted&&!reopened.TryReserve(501,gpuReads,out _),"Submission was mistaken for GPU completion");
gpuReads.Remove(oldSlot);Need(Upload(reopened,501,gpuReads)==oldSlot,"Passed fence did not release physical slot after source reset");
Console.WriteLine("PASS: bounded live ring, static LRU, actual-rate/follow classification, exact round-robin, complete accumulation, atomic partition/migration, GPU-read and upload pins, missing-blob waits and cancellation");

}
}
