using System;
using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Persistent narrator body and audio emitter. Placement owns travel; the visual owns its bounded geometry.</summary>
    public sealed class NarratorOrbPresenter : IDisposable
    {
        public const float ShellDiameter=.11f;
        public const float MaximumVisualRadius=.0665f;
        public const float DecorativeMotionRadius=.0125f;
        readonly NarratorOrbVisual visual;
        readonly NarratorPlacement placement=new NarratorPlacement();
        double fixtureSeconds;
        float scaleVelocity,interiorPhase,activity,visualEnvelope,hoverWeight;
        Vector3 decorativeOffset;
        public float InteriorActivity=>activity;
        public float InteriorPhase=>interiorPhase;
        public AudioSource AudioOutput{get;}
        public Vector3 Position=>visual.Root.position;
        public float Scale{get;private set;}=1;
        public float EntranceScale{get;set;}=1;
        public float VisualRadius=>MaximumVisualRadius*Scale*placement.SafetyScale*EntranceScale;
        public float ClearanceRadius=>(MaximumVisualRadius+DecorativeMotionRadius)*Scale*placement.SafetyScale;
        public bool RenderingReady=>visual.RenderingReady;
        public int TriangleCount=>visual.TriangleCount;
        public bool PlacementClear=>placement.LastPlacementClear;
        public bool AtResolvedTarget=>placement.AtResolvedTarget;
        public NarratorOrbPresenter(Transform parent)
        {
            visual=new NarratorOrbVisual(parent);AudioOutput=visual.Root.gameObject.AddComponent<AudioSource>();
        }
        public void Advance(Camera camera,Vector3? target,float deltaTime,float envelope,bool reducedMotion,bool selected,bool hovered,bool preferExactSubject=false,long targetRevision=0)
        {
            if(camera==null)return;float dt=Mathf.Max(0,deltaTime);
            fixtureSeconds+=dt;double clock=Application.isPlaying?PresentationTime.Seconds:fixtureSeconds;
            float phase=reducedMotion?0:(float)(clock%(Math.PI*200));envelope=Mathf.Clamp01(envelope);
            activity=Mathf.Lerp(activity,selected?1:hovered?.35f:0,1-Mathf.Exp(-dt/.32f));
            hoverWeight=Mathf.Lerp(hoverWeight,hovered?1:0,1-Mathf.Exp(-dt/.15f));
            visualEnvelope=Mathf.Lerp(visualEnvelope,envelope,1-Mathf.Exp(-dt/.085f));
            // Integrate speed rather than multiplying absolute time, so activity never resets the currents' phase.
            if(!reducedMotion)interiorPhase+=Mathf.Min(dt,.1f)*(1+activity*2.6f+visualEnvelope*.7f);
            float desiredScale=(selected?1.35f:1)+(hovered?.08f:0);
            if(!reducedMotion)desiredScale+=.015f*activity*Mathf.Sin(interiorPhase*1.4f);
            if(!reducedMotion)desiredScale+=.08f*envelope*(.65f+.35f*Mathf.Sin(phase*8));
            if(reducedMotion){Scale=desiredScale;scaleVelocity=0;}
            else for(float remaining=Mathf.Min(dt,.08f);remaining>0;){
                float step=Mathf.Min(remaining,1f/120);remaining-=step;
                // A lightly underdamped spring gives transitions a small, soft overshoot.
                scaleVelocity+=((desiredScale-Scale)*64-scaleVelocity*11.2f)*step;
                Scale=Mathf.Clamp(Scale+scaleVelocity*step,.95f,1.55f);
            }
            var position=placement.Resolve(camera,target,dt,preferExactSubject,targetRevision);
            decorativeOffset=Vector3.zero;
            if(!reducedMotion&&!placement.ManuallyPlaced)
                decorativeOffset=(preferExactSubject?
                    Vector3.up*(.003f*Mathf.Sin(phase*2.1f)+envelope*.008f*Mathf.Sin(phase*18))+Vector3.right*(.0015f*Mathf.Sin(phase*1.3f)):
                    Vector3.up*(.0012f*Mathf.Sin(phase*.7f)+envelope*.0025f*Mathf.Sin(phase*5))+Vector3.right*(.0006f*Mathf.Sin(phase*.5f)))*(Scale*placement.SafetyScale);
            position+=decorativeOffset;
            visual.Root.position=position;
            visual.SetWorldDiameter(ShellDiameter*Scale*placement.SafetyScale*Mathf.Clamp01(EntranceScale));
            visual.Advance(phase,reducedMotion?0:visualEnvelope,reducedMotion?0:1,activity,reducedMotion?0:interiorPhase,hoverWeight);
        }
        public void Recompose(Vector3? target,bool exact,long identity)=>visual.Root.position=placement.Recompose(target,exact,identity)+decorativeOffset;
        public void BeginManualPlacement(){placement.BeginManualPlacement();placement.MoveManualPlacement(visual.Root.position);decorativeOffset=Vector3.zero;}
        public void MoveManualPlacement(Vector3 world){placement.MoveManualPlacement(world-decorativeOffset);visual.Root.position=world;}
        public void EndManualPlacement(){placement.EndManualPlacement();}
        public bool Raycast(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(!RenderingReady)return false;float lengthSquared=ray.direction.sqrMagnitude;if(lengthSquared<.000001f)return false;
            var direction=ray.direction/Mathf.Sqrt(lengthSquared);var offset=ray.origin-Position;float radius=VisualRadius;
            float b=Vector3.Dot(offset,direction),c=offset.sqrMagnitude-radius*radius,discriminant=b*b-c;if(discriminant<0)return false;
            float root=Mathf.Sqrt(discriminant),near=-b-root,far=-b+root;if(far<0)return false;distance=near>=0?near:far;return true;
        }
        public void Dispose()=>visual.Dispose();
    }
}
