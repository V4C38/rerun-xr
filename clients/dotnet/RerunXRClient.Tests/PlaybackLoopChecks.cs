using RerunXR.Client;
static class PlaybackLoopChecks {
 public static void Run(){
  var loop=new PlaybackLoop();
  void Need(bool value){if(!value)throw new Exception("Playback loop regression");}
  Need(!loop.Observe(true,true,false,false,10,0,10));
  Need(!loop.Observe(true,true,false,true,9,0,10));
  Need(loop.Observe(true,true,false,false,10,0,10));
  Need(!loop.Observe(true,true,false,false,10,0,10));
  foreach(var reason in new[]{0,1,2,3}){
   loop.Observe(true,true,false,true,9,0,10);
   loop.Observe(reason!=0,reason!=1,reason==2,reason!=3,9,0,10);
   Need(!loop.Observe(true,true,false,false,10,0,10));
  }
  loop.Observe(true,true,false,true,9,0,10);loop.Reset();Need(!loop.Observe(true,true,false,false,10,0,10));
  Need(!loop.Observe(true,true,false,true,0,0,0));
  Console.WriteLine("PASS playback loop endpoint, pause, seek, disable, live/static eligibility and reset");
 }
}
