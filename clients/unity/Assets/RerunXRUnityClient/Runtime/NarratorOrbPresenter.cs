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
        readonly NarratorUiAvoidance uiAvoidance=new NarratorUiAvoidance();
        readonly Transform owner;
        bool uiClear=true;
        RectTransform captionFrame,skipFrame;
        Vector2 captionReservation;bool reserveSkip;
        Vector3 safeTarget,routeTarget;
        double fixtureSeconds;
        float scaleVelocity,interiorPhase,activity,visualEnvelope,hoverWeight;
        public float InteriorActivity=>activity;
        public float InteriorPhase=>interiorPhase;
        public AudioSource AudioOutput{get;}
        public Vector3 Position=>visual.Root.position;
        public float Scale{get;private set;}=1;
        public float EntranceScale{get;set;}=1;
        public float VisualRadius=>MaximumVisualRadius*Scale*placement.SafetyScale*EntranceScale;
        public float ClearanceRadius=>(MaximumVisualRadius+DecorativeMotionRadius)*Scale*placement.SafetyScale;
        public const float ReservedClearanceRadius=(MaximumVisualRadius+DecorativeMotionRadius)*1.55f;
        public bool RenderingReady=>visual.RenderingReady;
        public int TriangleCount=>visual.TriangleCount;
        public bool PlacementClear=>placement.LastPlacementClear&&uiClear;
        public bool AtResolvedTarget=>placement.AtResolvedTarget;
        public NarratorOrbPresenter(Transform parent)
        {
            owner=parent;
            visual=new NarratorOrbVisual(parent);AudioOutput=visual.Root.gameObject.AddComponent<AudioSource>();
        }
        public void Advance(Camera camera,Vector3? target,float deltaTime,float envelope,bool reducedMotion,bool selected,bool hovered,bool preferExactSubject=false,long targetRevision=0)
            =>Advance(camera,target,deltaTime,envelope,reducedMotion,selected,hovered?1f:0f,preferExactSubject,targetRevision);
        public void Advance(Camera camera,Vector3? target,float deltaTime,float envelope,bool reducedMotion,bool selected,float hovered,bool preferExactSubject=false,long targetRevision=0)
        {
            if(camera==null)return;float dt=Mathf.Max(0,deltaTime);
            fixtureSeconds+=dt;double clock=Application.isPlaying?PresentationTime.Seconds:fixtureSeconds;
            float phase=reducedMotion?0:(float)(clock%(Math.PI*200));envelope=Mathf.Clamp01(envelope);
            activity=Mathf.Lerp(activity,selected?1:Mathf.Clamp01(hovered)*.35f,1-Mathf.Exp(-dt/.32f));
            hoverWeight=Mathf.Lerp(hoverWeight,Mathf.Clamp01(hovered),1-Mathf.Exp(-dt/.15f));
            visualEnvelope=Mathf.Lerp(visualEnvelope,envelope,1-Mathf.Exp(-dt/.085f));
            // Integrate speed rather than multiplying absolute time, so activity never resets the currents' phase.
            if(!reducedMotion)interiorPhase+=Mathf.Min(dt,.1f)*(1+activity*2.6f+visualEnvelope*.7f);
            float desiredScale=(selected?1.35f:1)+(Mathf.Clamp01(hovered)*.08f);
            if(!reducedMotion)desiredScale+=.015f*activity*Mathf.Sin(interiorPhase*1.4f);
            if(!reducedMotion)desiredScale+=.08f*envelope*(.65f+.35f*Mathf.Sin(phase*8));
            if(reducedMotion){Scale=desiredScale;scaleVelocity=0;}
            else for(float remaining=Mathf.Min(dt,.08f);remaining>0;){
                float step=Mathf.Min(remaining,1f/120);remaining-=step;
                // A lightly underdamped spring gives transitions a small, soft overshoot.
                scaleVelocity+=((desiredScale-Scale)*64-scaleVelocity*11.2f)*step;
                Scale=Mathf.Clamp(Scale+scaleVelocity*step,.95f,1.55f);
            }
            placement.Resolve(camera,target,0,preferExactSubject,targetRevision);
            RefreshUiSafety(captionFrame,skipFrame);
            var position=placement.Resolve(camera,target,dt,preferExactSubject,targetRevision,routeTarget);
            visual.Root.position=position;
            uiClear=uiAvoidance.IsClear(position,ReservedClearanceRadius);
            visual.SetWorldDiameter(ShellDiameter*Scale*placement.SafetyScale*Mathf.Clamp01(EntranceScale));
            visual.Advance(phase,reducedMotion?0:visualEnvelope,reducedMotion?0:1,activity,reducedMotion?0:interiorPhase,hoverWeight);
        }
        public void Recompose(Vector3? target,bool exact,long identity)=>placement.Recompose(target,exact,identity);
        public void RefreshUiSafety(RectTransform caption,RectTransform skip)
        {
            captionFrame=caption;skipFrame=skip;
            uiAvoidance.SetGroup(captionReservation,reserveSkip);
            uiAvoidance.Refresh(owner,caption,skip);
            safeTarget=uiAvoidance.Resolve(placement.DesiredTarget,ReservedClearanceRadius);
            routeTarget=uiAvoidance.Route(placement.CurrentPosition,safeTarget,ReservedClearanceRadius);
            uiClear=uiAvoidance.IsClear(Position,ReservedClearanceRadius);
        }
        public void ReserveUiSurface(Transform context,Rect bounds,Matrix4x4 world,bool intended)=>uiAvoidance.Reserve(context,bounds,world,intended);
        public bool UiSurfaceRevealReady(Transform context)=>uiAvoidance.RevealReady(context,Position,routeTarget,ReservedClearanceRadius);
        public void ConfigureUiGroup(Vector2 reservedCaption,bool skipVisible){captionReservation=reservedCaption;reserveSkip=skipVisible;uiAvoidance.SetGroup(reservedCaption,skipVisible);}
        public bool TryMenuAnchor(Transform menu,bool constrainLeft,out Vector3 anchor){uiAvoidance.Refresh(owner,captionFrame,skipFrame);if(!uiAvoidance.TryMenuAnchor(menu,out anchor,out var right,out var limit))return false;uiAvoidance.SetLeftBoundary(constrainLeft,menu.position,right,limit);return true;}
        public bool TryTextAnchor(Transform frame,Rect bounds,bool constrainLeft,out Vector3 anchor){uiAvoidance.Refresh(owner,captionFrame,skipFrame);if(!uiAvoidance.TryTextAnchor(frame,bounds,out anchor,out var right,out var limit))return false;uiAvoidance.SetLeftBoundary(constrainLeft,frame.position,right,limit);return true;}
        public bool TryRecordingAnchor(MotionSystem workspace,bool constrainRight,out Transform frame,out Vector3 anchor){uiAvoidance.Refresh(owner,captionFrame,skipFrame);if(!uiAvoidance.TryRecordingAnchor(workspace,out frame,out anchor,out var right,out var limit))return false;uiAvoidance.SetLeftBoundary(constrainRight,workspace.PanelOrigin,-right,-limit);return true;}
        public Vector3 StartupPosition(Camera camera){placement.Resolve(camera,null,0);return placement.InitialPosition;}
        public void ResetPlacementContext(){uiAvoidance.ResetContext();safeTarget=routeTarget=placement.DesiredTarget;}
        public void SetAuthoredText(Transform frame)=>uiAvoidance.SetAuthoredText(frame);
        public void ClearSeatBoundary()=>uiAvoidance.SetLeftBoundary(false);
        public void StopMenuFollow(){uiAvoidance.SetLeftBoundary(false);placement.HoldWorldPosition();}
        public void UseAutomaticPlacement()=>placement.UseAutomaticPlacement();
        public void BeginManualPlacement(){placement.BeginManualPlacement();placement.MoveManualPlacement(visual.Root.position);}
        public void MoveManualPlacement(Vector3 world){placement.MoveManualPlacement(world);}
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
