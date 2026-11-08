using UnityEngine;
namespace RerunXR.Presentation {
 public static class UiSound {
  static double lastClick=-1000;static AudioSource source;static AudioClip click,reveal;
  static AudioClip Tone(string name,float duration,float hz){int n=(int)(48000*duration);var samples=new float[n];for(int i=0;i<n;i++){float t=i/48000f;float envelope=Mathf.Sin(Mathf.PI*t/duration)*Mathf.Exp(-t*8);samples[i]=.12f*envelope*(Mathf.Sin(2*Mathf.PI*hz*t)+.15f*Mathf.Sin(4*Mathf.PI*hz*t));}var clip=AudioClip.Create(name,n,1,48000,false);clip.SetData(samples,0);return clip;}
  public static void PlayScale(){Play(true);if(source!=null)source.volume=.2f;}
  public static void Play(bool transition=false){if(!Application.isPlaying)return;double now=PresentationTime.Seconds;if(!transition){if(now>=lastClick&&now-lastClick<.04)return;lastClick=now;}if(source==null){var go=new GameObject("Interface sound");source=go.AddComponent<AudioSource>();source.spatialBlend=0;source.playOnAwake=false;source.volume=.4f;click=Tone("Interface activation",.10f,150);reveal=Tone("Narrative arrival",.42f,110);}source.volume=.4f;source.PlayOneShot(transition?reveal:click);}
 }
}
