using System.Collections.Generic;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly AssistantLabelLayout assistantLabelLayout = new AssistantLabelLayout();
        Vector3 AssistantLabelOrigin(FeatureAnnotation annotation, Vector3 source, Vector2 pixels) =>
            assistantLabelLayout.Resolve(this, annotation, source, pixels);
    }

    /// <summary>Stable annotation slots share one collision owner; existing workspace panels never move.</summary>
    internal sealed class AssistantLabelLayout
    {
        readonly Dictionary<FeatureAnnotation, Rect> slots = new Dictionary<FeatureAnnotation, Rect>();
        readonly List<Rect> protectedUi = new List<Rect>();
        readonly Vector3[] corners = new Vector3[4];
        double nextCollection;
        public Vector3 Resolve(WorkspacePresenter owner, FeatureAnnotation annotation, Vector3 source, Vector2 pixels)
        {
            var camera = owner.view; var projected = camera.WorldToViewportPoint(source);
            float depth = Mathf.Clamp(projected.z, .8f, 1.5f);
            if (Time.realtimeSinceStartupAsDouble >= nextCollection)
            {
                nextCollection = Time.realtimeSinceStartupAsDouble + .3;
                protectedUi.Clear();
                foreach (var canvas in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                {
                    if (!canvas.enabled || !canvas.gameObject.activeInHierarchy || canvas.GetComponentInParent<FeatureAnnotation>() != null) continue;
                    var group=canvas.GetComponentInParent<CanvasGroup>();if(group!=null&&group.alpha<=.001f)continue;
                    var rect = canvas.transform as RectTransform; if (rect == null || rect.rect.width <= 0 || rect.rect.height <= 0) continue;
                    rect.GetWorldCorners(corners); float left=1,right=0,bottom=1,top=0; bool front=true;
                    foreach(var p in corners) { var v=camera.WorldToViewportPoint(p);if(v.z<=0){front=false;break;}left=Mathf.Min(left,v.x);right=Mathf.Max(right,v.x);bottom=Mathf.Min(bottom,v.y);top=Mathf.Max(top,v.y); }
                    if(front) protectedUi.Add(Rect.MinMaxRect(left-.012f,bottom-.012f,right+.012f,top+.012f));
                }
                var remove = new List<FeatureAnnotation>(); foreach(var entry in slots) if(entry.Key==null||!entry.Key.gameObject.activeInHierarchy)remove.Add(entry.Key);
                foreach(var entry in remove)slots.Remove(entry);
            }
            float scale=.001f*Mathf.Clamp(depth*1.25f,.6f,2)/1.25f;
            var center=camera.ViewportToWorldPoint(new Vector3(.5f,.5f,depth));
            var corner=camera.WorldToViewportPoint(center+camera.transform.right*pixels.x*scale+camera.transform.up*pixels.y*scale);
            var size=new Vector2(Mathf.Abs(corner.x-.5f)+.018f,Mathf.Abs(corner.y-.5f)+.018f);
            float Penalty(Rect candidate)
            {
                float penalty=0;
                foreach(var rect in protectedUi)if(candidate.Overlaps(rect))penalty+=100;
                foreach(var entry in slots)if(entry.Key!=annotation&&entry.Key!=null&&entry.Key.gameObject.activeInHierarchy&&candidate.Overlaps(entry.Value))penalty+=10000;
                return penalty;
            }
            if(slots.TryGetValue(annotation,out var previous))
            {
                previous.size=size;
                if(previous.xMax<.96f&&previous.yMax<.92f&&Penalty(previous)==0)
                {slots[annotation]=previous;return camera.ViewportToWorldPoint(new Vector3(previous.x,previous.y,depth));}
            }
            Rect best=default;float bestScore=float.PositiveInfinity;
            for(int column=0;column<2;column++)for(float y=.1f;y+size.y<.9f;y+=size.y+.035f)
            {
                var candidate=new Rect(column==0?.06f:.94f-size.x,y,size.x,size.y);
                float score=Penalty(candidate)+(candidate.center-new Vector2(projected.x,projected.y)).sqrMagnitude;
                if(score<bestScore){best=candidate;bestScore=score;}
            }
            slots[annotation]=best;
            return camera.ViewportToWorldPoint(new Vector3(best.x,best.y,depth));
        }
    }
}
