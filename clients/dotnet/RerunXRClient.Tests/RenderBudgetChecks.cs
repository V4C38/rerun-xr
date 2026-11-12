using RerunXR.Client;
static class RenderBudgetChecks
{
    public static void Run()
    {
        static void Need(bool value,string why){if(!value)throw new Exception(why);}
        var p=new RenderBudgetPolicy(1000000);
        Need(p.Points==750000,"Headset default");
        for(double t=0;t<=1.5;t+=.5)p.Observe(t,2,15,90,true);
        Need(p.Points==750000,"Transient load reduced detail");
        p.Observe(2,2,15,90,true);Need(p.Points==600000,"Sustained load did not reduce");
        for(double t=2.5;t<30;t+=.5)p.Observe(t,2,15,90,true);
        Need(p.Points==250000,"Budget floor");
        for(double t=30;t<50;t+=.5)p.Observe(t,1,0,90,true);
        Need(p.Points==250000&&p.HasTiming,"Missing GPU timing restored detail");
        for(double t=50;t<=59.5;t+=.5)p.Observe(t,1,2,90,true);
        Need(p.Points==250000,"Restoration lacked sustained headroom");
        p.Observe(60,1,2,90,true);Need(p.Points==300000,"Headroom restoration");
        p.Reset();Need(p.Points==750000&&!p.Reduced&&!p.HasTiming,"Source reset");
        for(double t=0;t<20;t+=.5)p.Observe(t,1,20,90,false);
        Need(p.Points==750000,"Unfocused load reduced detail");
        for(double t=20;t<=22;t+=.5)p.Observe(t,20,2,90,true);
        Need(p.Points==600000,"CPU work ignored");
        var small=new RenderBudgetPolicy(1000);for(double t=0;t<40;t+=.5)small.Observe(t,1,20,90,true);
        Need(small.Points==1000,"Raised explicitly small budget");
        p.Reset();p.Observe(0,2,20,90,true);p.Observe(10,2,20,90,true);Need(p.Points==750000,"Stale gap treated as continuous pressure");
        p.Observe(10.5,2,double.NaN,90,true);Need(p.HasTiming,"Valid CPU timing was lost with unavailable GPU timing");
        p.Reset();for(double t=0;t<=2;t+=.5)p.Observe(t,2,0,90,true,22.2);
        Need(p.Points==600000,"Missing GPU counter disabled measured cadence protection");
        p.Reset();for(double t=0;t<20;t+=.5)p.Observe(t,2,0,90,true,1000d/90);
        Need(p.Points==750000,"Normal display pacing reduced quality");
        Need(p.ResolutionScale==.9f,"Balanced resolution default");
        Console.WriteLine("PASS headset render budget: defaults, hysteresis, floor, ceiling, CPU/GPU, unavailable timing, focus and reset");
    }
}
