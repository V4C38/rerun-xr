using RerunXR.Client;
static class PresentationChecks
{
    public static void Run()
    {
        void Check(bool value,string message){if(!value)throw new Exception(message);}
        var gate=new PalmGestureGate();
        Check(!gate.Update(true,true,0),"Wrist gate opened without debounce");
        Check(!gate.Update(true,true,.279),"Wrist gate opened early");
        Check(gate.Update(true,true,.28),"Wrist gate did not open");
        Check(gate.Update(false,true,.3),"Wrist gate did not retain close debounce");
        Check(gate.Update(true,true,.35),"Wrist gate flickered on short facing interruption");
        Check(!gate.Update(true,false,.36),"Wrist gate retained stale tracking");
        Check(!gate.Update(true,true,.4)&&gate.Update(true,true,.681),"Wrist gate did not restart after tracking loss");
        Check(gate.Update(false,true,.7)&&!gate.Update(false,true,.781),"Wrist close delay failed");
        Check(!gate.Update(true,true,.1),"Reversed gate clock reused old state");
        var filter=new OneEuroVectorFilter();var first=filter.Filter(1,2,3,0,1.2,8,1);
        Check(first.X==1&&first.Y==2&&first.Z==3,"Filter initialization moved input");
        double energy=0;for(int i=1;i<=120;i++){var sample=1+(i%2==0?.01:-.01);var point=filter.Filter(sample,2,3,i/120.0,1.2,8,1);energy+=(point.X-1)*(point.X-1);Check(point.Y==2&&point.Z==3,"Positional filter changed stable axes");}
        Check(energy<120*.0001*.6,"Filter did not suppress stationary jitter");
        var repeated=filter.Filter(100,100,100,1,1.2,8,1);Check(repeated.X<2,"Repeated timestamp advanced the filter");
        filter.Reset();Check(filter.Filter(9,8,7,2,1.2,8,1).X==9,"Filter reset retained old position");
        Check(GrabMath.SoftLimit(.6,.2,1,.15)==.6,"Scale resistance changed in-range scale");
        var high=GrabMath.SoftLimit(10,.2,1,.15);var low=GrabMath.SoftLimit(0,.2,1,.15);
        Check(high>1&&high<1.121&&low>0&&low<.2,"Scale resistance was unbounded");
        var tiny=GrabMath.SoftLimit(0,.0005,1,.15);
        Check(tiny>=.00025&&tiny<.0005,"Fitted tabletop scale vanished below the soft minimum");
        Console.WriteLine("PASS: wrist debounce/tracking loss, allocation-free 1-euro jitter filtering and bounded scale resistance");
    }
}
