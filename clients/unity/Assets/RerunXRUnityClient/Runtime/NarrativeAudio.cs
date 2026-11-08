using UnityEngine;
namespace RerunXR.Presentation {
 public sealed class NarrativeAudio:MonoBehaviour {
  AudioSource source;AudioClip clip;
  public bool Requested {get;set;}
  void Awake(){source=gameObject.AddComponent<AudioSource>();source.playOnAwake=false;source.loop=true;source.spatialBlend=0;source.volume=0;
   const int rate=48000;var samples=new float[rate*8];for(int i=0;i<samples.Length;i++){float t=i/(float)rate;float envelope=Mathf.Pow(Mathf.Sin(Mathf.PI*t/8),2);samples[i]=envelope*.055f*(Mathf.Sin(2*Mathf.PI*98*t)+.35f*Mathf.Sin(2*Mathf.PI*147*t)+.2f*Mathf.Sin(2*Mathf.PI*196*t));}clip=AudioClip.Create("Narrative atmosphere",samples.Length,1,rate,false);clip.SetData(samples,0);source.clip=clip;}
  void Update(){source.volume=Mathf.MoveTowards(source.volume,Requested?.55f:0,PresentationTime.DeltaTime*.55f);if(Requested&&!source.isPlaying)source.Play();if(!Requested&&source.volume==0)source.Stop();}
  void OnApplicationPause(bool paused){if(paused)source.Pause();else if(Requested)source.UnPause();}
  void OnDisable(){if(source!=null)source.Stop();}
  void OnDestroy(){if(clip!=null)Destroy(clip);}
 }
}
