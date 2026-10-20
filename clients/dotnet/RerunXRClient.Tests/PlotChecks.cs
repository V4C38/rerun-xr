using RerunXR.Client;
static class PlotChecks
{
    public static void Run()
    {
        static void Check(bool condition) { if (!condition) throw new Exception("plot precision/window assertion failed"); }
        const long t = 1_800_000_000_000_000_000;
        var window = new PlotWindow(t,t+10);
        Check(window.Fraction(t+1)==.1);
        window.Zoom(.5); Check(window.Start==t+2 && window.End==t+7);
        window.Pan(-.5); Check(window.Start==t && window.End==t+5);
        var extremes = new PlotWindow(long.MinValue,long.MaxValue);
        Check(extremes.Fraction(0) > .49 && extremes.Fraction(0) < .51);
        extremes.Pan(1); Check(extremes.Start==long.MinValue && extremes.End==long.MaxValue);
        byte[] payload = {9,0,0,0,1,0,0,0,7,0,0,0,2,0,0,0,2,0,0,0,10,0,0,0,0,0,0,0,20,0,0,0,0,0,0,0,0,0,128,63,0,0,0,64,0,0,64,64,0,0,128,64,1,0};
        var frame = new byte[24+payload.Length]; System.Text.Encoding.ASCII.GetBytes("SERS").CopyTo(frame,0);
        frame[4]=1; BitConverter.GetBytes((uint)payload.Length).CopyTo(frame,20); payload.CopyTo(frame,24);
        var tile = new SeriesTile(frame); Check(tile.Series[0].Breaks!.SequenceEqual(new[]{true,false}));
        frame[4]=0; bool rejected=false; try { _=new SeriesTile(frame); } catch(System.IO.InvalidDataException) {rejected=true;} Check(rejected);
        frame[4]=1; frame[76]=2; rejected=false; try { _=new SeriesTile(frame); } catch(System.IO.InvalidDataException) {rejected=true;} Check(rejected);
        Console.WriteLine("PASS: exact plot windows, zoom/pan and full i64 limits");
    }
}
