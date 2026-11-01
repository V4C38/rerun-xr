using RerunXR.Client;
internal static class ScaleDetentChecks
{
    public static void Run(){
        void Need(bool value,string message){if(!value)throw new Exception(message);}
        bool Near(float a,float b)=>Math.Abs(a-b)<.00001f;
        var gate=new ScaleDetent();gate.Reset(.8f,1);
        Need(Near(gate.Apply(.99f,1,.02f),.99f),"Early scale detent");
        Need(Near(gate.Apply(1.03f,1,.02f),1)&&gate.Holding,"Missing physical-size hold");
        Need(Near(gate.Apply(1.07f,1,.02f),1.02f),"Lost post-gate travel");
        gate.Apply(1.2f,1,.02f);
        Need(Near(gate.Apply(1.02f,1,.02f),1)&&gate.Holding,"Reverse crossing skipped detent");
        Need(Near(gate.Apply(.98f,1,.02f),.98f),"Reverse gate lost travel");
        gate.Reset(1,1);Need(Near(gate.Apply(1.03f,1,.02f),1.03f),"Stacked start-at-reference gate");
        gate.Reset(.8f,1);Need(Near(gate.Apply(1.4f,1,.02f),1.35f),"Fast input depends on frame count");
        gate.Reset(.8f,1);gate.Apply(1.02f,1,.02f);Need(Near(gate.Apply(.95f,1,.02f),.95f),"Reversing before unlock remained stuck");
        Console.WriteLine("PASS reversible true-size detent, exact hold, travel preservation and fast crossing");
    }
}
