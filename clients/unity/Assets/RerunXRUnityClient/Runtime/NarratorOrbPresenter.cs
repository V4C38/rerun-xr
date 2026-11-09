using System;
using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Persistent narrator body and audio emitter. Placement owns travel; the visual owns its bounded geometry.</summary>
    public sealed class NarratorOrbPresenter : IDisposable
    {
        public const float ShellDiameter=.078f;
        public const float MaximumVisualRadius=.047f;
        public const float DecorativeMotionRadius=.0125f;
        readonly NarratorOrbVisual visual;
        readonly NarratorPlacement placement=new NarratorPlacement();
        double fixtureSeconds;
        public AudioSource AudioOutput{get;}
        public Vector3 Position=>visual.Root.position;
        public float Scale{get;private set;}=1;
        public float VisualRadius=>MaximumVisualRadius*Scale*placement.SafetyScale;
        public float ClearanceRadius=>(MaximumVisualRadius+DecorativeMotionRadius)*Scale*placement.SafetyScale;
        public bool RenderingReady=>visual.RenderingReady;
        public int TriangleCount=>visual.TriangleCount;
        public bool PlacementClear=>placement.LastPlacementClear;
        public bool AtResolvedTarget=>placement.AtResolvedTarget;
        public NarratorOrbPresenter(Transform parent)
        {
            visual=new NarratorOrbVisual(parent);AudioOutput=visual.Root.gameObject.AddComponent<AudioSource>();
        }
        public void Advance(Camera camera,Vector3? target,Bounds? inspected,IReadOnlyList<RectTransform> protectedUi,float deltaTime,float envelope,bool reducedMotion,bool selected,bool hovered,bool captured,bool preferExactSubject=false)
        {
            if(camera==null)return;float dt=Mathf.Max(0,deltaTime),desiredScale=selected?1.35f:hovered?1.15f:1;
            Scale=reducedMotion?desiredScale:Mathf.Lerp(Scale,desiredScale,1-Mathf.Exp(-dt*16));
            // The reservation encloses every wisp and the complete nod/hover envelope, including selected scale.
            float reservedRadius=(MaximumVisualRadius+DecorativeMotionRadius)*Scale;
            var position=placement.Resolve(camera,target,protectedUi,reservedRadius,hovered||captured,dt,inspected,preferExactSubject);
            fixtureSeconds+=dt;double clock=Application.isPlaying?PresentationTime.Seconds:fixtureSeconds;
            float phase=reducedMotion?0:(float)(clock%(Math.PI*200));envelope=Mathf.Clamp01(envelope);
            if(!reducedMotion)
                position+=(camera.transform.up*(.003f*Mathf.Sin(phase*2.1f)+envelope*.008f*Mathf.Sin(phase*18))+
                    camera.transform.right*(.0015f*Mathf.Sin(phase*1.3f)))*(Scale*placement.SafetyScale);
            visual.Root.position=position;
            visual.SetWorldDiameter(ShellDiameter*Scale*placement.SafetyScale);
            visual.Advance(phase,reducedMotion?0:envelope,reducedMotion?0:1,selected?1:hovered?.35f:0);
        }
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
