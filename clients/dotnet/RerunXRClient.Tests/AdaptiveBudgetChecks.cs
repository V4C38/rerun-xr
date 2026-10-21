using RerunXR.Client;
static class AdaptiveBudgetChecks
{
    static void Need(bool value,string text){if(!value)throw new Exception("Adaptive load: "+text);}
    static Dictionary<string,int> Caps()=>new(){{"points",10},{"meshes",2},{"images",10}};
    static void Ack(AdaptiveBudgetGovernor policy,Dictionary<string,int> caps)=>policy.Acknowledge(caps,1,new[]{"points","meshes"});
    public static void Run()
    {
        var policy=new AdaptiveBudgetGovernor();var caps=Caps();Ack(policy,caps);
        Need(policy.Observe(0,20,20,10)==null&&policy.Observe(1,20,20,10)==null,"single slow frame changed rates");
        var down=policy.Observe(2,20,20,10)!;Need(down!=null&&!down.Restoring&&down.Rates["points"]==8&&down.Rates["meshes"]==1&&!down.Rates.ContainsKey("images"),"pressure did not reduce only active classes to legal floors");
        Need(policy.Pending&&!policy.Reduced,"request optimistically changed acknowledged rates");
        Need(policy.Observe(3,20,20,10)==null,"unacknowledged request flooded another request");
        caps["points"]=8;caps["meshes"]=1;Ack(policy,caps);Need(!policy.Pending&&policy.Reduced,"acknowledged reduction state lost");
        int restored=0;for(int time=4;time<=45;time++){
            var change=policy.Observe(time,3,3,10);if(change==null)continue;
            Need(change.Restoring,"headroom lowered rates");restored++;
            foreach(var entry in change.Rates){Need(entry.Value<=Caps()[entry.Key]&&entry.Value>=1,"recovery exceeded user cap/floor");caps[entry.Key]=entry.Value;}Ack(policy,caps);
        }
        Need(restored==2&&caps["points"]==10&&caps["meshes"]==2&&!policy.Reduced,"sustained headroom did not restore original caps");
        policy.SetDesired("points",4);caps["points"]=4;Ack(policy,caps);
        for(int time=46;time<80;time++){var change=policy.Observe(time,2,2,10);Need(change==null||!change.Rates.TryGetValue("points",out var next)||next<=4,"manual user cap was overridden");}
        var missing=new AdaptiveBudgetGovernor();Ack(missing,Caps());for(int time=0;time<30;time++)Need(missing.Observe(time,30,0,10)==null&&!missing.HasValidTelemetry,"missing GPU timings became invented headroom/pressure");
        var pending=new AdaptiveBudgetGovernor();Ack(pending,Caps());pending.Observe(0,20,20,10);pending.Observe(1,20,20,10);Need(pending.Observe(2,20,20,10)!=null,"pending test setup");
        for(int time=3;time<=9;time++)Need(pending.Observe(time,20,20,10)==null,"timeout/backoff emitted duplicate requests");
        Need(!pending.Pending&&!pending.Reduced,"timeout changed actual caps");Need(pending.Observe(10,20,20,10)!=null,"timed-out request was never retried");pending.Reject(10);
        for(int time=11;time<15;time++)Need(pending.Observe(time,20,20,10)==null,"rejected request ignored backoff");
        pending.Reset();Need(!pending.Pending&&!pending.Reduced&&!pending.HasValidTelemetry,"source reset retained load state");
        var stable=new AdaptiveBudgetGovernor();Ack(stable,Caps());for(int time=0;time<40;time++)Need(stable.Observe(time,time%2==0?10.5:9.5,10,10)==null,"near-budget jitter caused rate flapping");
        Console.WriteLine("PASS: measured load hysteresis, authoritative acknowledgements, pressure reduction/recovery, user caps, static exclusion, missing telemetry, request backoff and source reset");
    }
}
