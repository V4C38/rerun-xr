namespace RerunXR.Client {
 /// <summary>Restarts only after playback was observed before a finite endpoint.</summary>
 public sealed class PlaybackLoop {
  bool armed;
  public void Reset(){armed=false;}
  public bool Observe(bool enabled,bool eligible,bool seeking,bool playing,long cursor,long start,long end){
   if(!enabled||!eligible||seeking||end<=start){Reset();return false;}
   if(cursor<end){armed=playing;return false;}
   bool restart=armed;Reset();return restart;
  }
 }
}
