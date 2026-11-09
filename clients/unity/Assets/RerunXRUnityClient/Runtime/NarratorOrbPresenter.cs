using System;
using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Owns the persistent orb mesh, playback emitter and safe visual placement.</summary>
    public sealed class NarratorOrbPresenter : IDisposable
    {
        readonly Transform body;
        readonly MeshRenderer renderer;
        readonly Material material;
        readonly NarratorPlacement placement=new NarratorPlacement();
        float opacity=1;
        public AudioSource AudioOutput{get;}
        public Vector3 Position=>body.position;
        public float Scale{get;private set;}=1;
        public bool PlacementClear=>placement.LastPlacementClear;
        public NarratorOrbPresenter(Transform parent)
        {
            var node=GameObject.CreatePrimitive(PrimitiveType.Sphere);node.name="Assistant narrator";node.transform.SetParent(parent,false);body=node.transform;
            var collider=node.GetComponent<Collider>();if(Application.isPlaying)UnityEngine.Object.Destroy(collider);else UnityEngine.Object.DestroyImmediate(collider);
            var shader=Resources.Load<Shader>("AssistantOrb");if(shader==null)throw new InvalidOperationException("Assistant sphere shader is missing");material=new Material(shader);renderer=node.GetComponent<MeshRenderer>();renderer.sharedMaterial=material;AudioOutput=node.AddComponent<AudioSource>();
        }
        public void Advance(Camera camera,Vector3? target,Bounds? inspected,IReadOnlyList<RectTransform> protectedUi,float deltaTime,float envelope,bool reducedMotion,bool selected,bool hovered,bool captured)
        {
            Scale=Mathf.Lerp(Scale,selected?1.35f:hovered?1.15f:1,1-Mathf.Exp(-Mathf.Max(0,deltaTime)*16));
            var position=placement.Resolve(camera,target,protectedUi,.045f,hovered||captured,deltaTime,inspected);
            envelope=Mathf.Clamp01(envelope);if(!reducedMotion)position+=camera.transform.up*(envelope*.0015f);
            if(placement.Relocated)opacity=0;opacity=Mathf.MoveTowards(opacity,placement.LastPlacementClear?1:0,Mathf.Max(0,deltaTime)*5);renderer.enabled=placement.LastPlacementClear&&opacity>.001f;
            body.position=position;body.localScale=Vector3.one*(.052f*Scale*placement.SafetyScale);material.SetFloat("_Visibility",opacity);material.SetFloat("_Envelope",reducedMotion?0:envelope);material.SetFloat("_Motion",reducedMotion?0:1);material.SetFloat("_Activity",selected?1:0);
        }
        public bool Raycast(Ray ray,out float distance)
        {
            distance=float.PositiveInfinity;if(body==null||!renderer.enabled||opacity<.5f)return false;
            var offset=ray.origin-body.position;float radius=.038f*placement.SafetyScale;float b=Vector3.Dot(offset,ray.direction),c=offset.sqrMagnitude-radius*radius;float d=b*b-c;if(d<0)return false;float hit=-b-Mathf.Sqrt(d);if(hit<0)return false;distance=hit;return true;
        }
        public void Dispose()
        {
            if(Application.isPlaying){if(material!=null)UnityEngine.Object.Destroy(material);if(body!=null)UnityEngine.Object.Destroy(body.gameObject);}
            else{if(material!=null)UnityEngine.Object.DestroyImmediate(material);if(body!=null)UnityEngine.Object.DestroyImmediate(body.gameObject);}
        }
    }
}
