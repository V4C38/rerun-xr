#nullable enable
using System;
namespace RerunXR.Client
{
    /// <summary>Tap classifier independent of input devices and display placement.</summary>
    public sealed class TapGesture
    {
        bool active,moved;int source;double started,x,y,z;
        public void Begin(double now,int input,double px,double py,double pz){Cancel();if(!Finite(now)||!Finite(px)||!Finite(py)||!Finite(pz))return;active=true;source=input;started=now;x=px;y=py;z=pz;}
        public void Move(double now,int input,double px,double py,double pz){if(!active)return;if(input!=source||!Finite(now)||!Finite(px)||!Finite(py)||!Finite(pz)||now<started){Cancel();return;}double dx=px-x,dy=py-y,dz=pz-z;if(dx*dx+dy*dy+dz*dz>=.0001)moved=true;}
        public bool Release(double now,int input,double px,double py,double pz){Move(now,input,px,py,pz);bool result=active&&!moved&&now-started<=.2;Cancel();return result;}
        public void Cancel(){active=false;moved=false;}
        static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
    }
}
