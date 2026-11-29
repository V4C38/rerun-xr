using UnityEngine;
namespace RerunXR.Presentation {
 public sealed class PreviewRotation {
  public bool Captured {get;private set;}
  public bool AutoRotate {get;set;}=true;
  public float Yaw {get;private set;}=145;
  public float HoverScale {get;private set;}=1;
  float targetYaw=145,velocity,autoSpeed=8,idle,hoverWeight;bool previousHeld,aggregateHover;Plane dragPlane;Vector3 dragStart,dragRight;float initialYaw,width;
  public bool Pointer(Ray ray,bool held,Bounds bounds,Transform head){
   bool hit=bounds.IntersectRay(ray,out var distance);return Pointer(ray,held,hit,distance,bounds.size.magnitude*.6f,head);
  }
  public bool Pointer(Ray ray,bool held,bool hit,float distance,float dragWidth,Transform head){
   if(!aggregateHover)hoverWeight=hit||Captured?1:0;
   if(held&&!previousHeld&&hit){Captured=true;dragPlane=new Plane(head.forward,ray.GetPoint(distance));dragStart=ray.GetPoint(distance);dragRight=Vector3.ProjectOnPlane(head.right,Vector3.up).normalized;initialYaw=targetYaw;width=Mathf.Max(.1f,dragWidth);}
   if(Captured&&held&&dragPlane.Raycast(ray,out var d))targetYaw=initialYaw-Vector3.Dot(ray.GetPoint(d)-dragStart,dragRight)/width*180;
   bool consumed=Captured||hit;if(!held)Captured=false;previousHeld=held;return consumed;
  }
  public float HoverStrength=>Captured?1:hoverWeight;
  public void SetHoverStrength(float strength){aggregateHover=true;hoverWeight=Mathf.Clamp01(strength);}
  public void Advance(float dt){float weight=HoverStrength;bool hovered=weight>0;idle=hovered?0:idle+dt;autoSpeed=Mathf.MoveTowards(autoSpeed,Captured||!AutoRotate?0:8,dt*40);targetYaw+=autoSpeed*dt;Yaw=Mathf.SmoothDampAngle(Yaw,targetYaw,ref velocity,.18f,180,dt);HoverScale=Mathf.MoveTowards(HoverScale,1+.03f*weight,dt*.03f/(hovered?.18f:.25f));}
  public void Reset(float initialYaw=145){Cancel();Yaw=targetYaw=initialYaw;velocity=0;autoSpeed=AutoRotate?8:0;HoverScale=1;}
  public void Cancel(){Captured=previousHeld=aggregateHover=false;hoverWeight=idle=0;}
 }
}
