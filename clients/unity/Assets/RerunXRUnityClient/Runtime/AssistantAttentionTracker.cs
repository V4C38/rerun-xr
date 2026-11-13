using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Transient measured attention, independently sampled modalities and frozen spoken references.</summary>
    internal sealed class AssistantAttentionTracker:IDisposable
    {
        sealed class AttentionSample {public Ray WorldRay,RegionWorldRay;public AssistantFocus Target;public AssistantRecordingFacts Facts,RegionFacts;public AssistantFocus[] Regions=Array.Empty<AssistantFocus>();public double NextRegionTest;}
        readonly AttentionSample gazeSample=new AttentionSample(),pointSample=new AttentionSample();AttentionSample pendingSample;
        readonly AttentionHistory attention=new AttentionHistory(1024,30);
        readonly WorkspacePresenter owner;readonly NarratorCoordinator narrator;readonly AssistantCoordinator coordinator;
        readonly IReadOnlyDictionary<string,AssistantBoundSource> sources;readonly AssistantPresentationAdapter presentation;
        PickPass picker;ulong attentionRequest;bool preferPoint;double nextAttention,nextCurrentAttention;
        public AssistantAttentionTracker(WorkspacePresenter owner,NarratorCoordinator narrator,IReadOnlyDictionary<string,AssistantBoundSource> sources,AssistantPresentationAdapter presentation)
        {this.owner=owner;this.narrator=narrator;coordinator=narrator.Coordinator;this.sources=sources;this.presentation=presentation;owner.PickResolved+=SelectionHit;}
        public void Reset()
        {attention.Clear();gazeSample.Target=null;pointSample.Target=null;gazeSample.Regions=Array.Empty<AssistantFocus>();pointSample.Regions=Array.Empty<AssistantFocus>();gazeSample.NextRegionTest=pointSample.NextRegionTest=0;pendingSample=null;nextAttention=nextCurrentAttention=0;}
        public void Update(AssistantRecordingFacts facts)
        {
            if(facts==null||owner.view==null)return;
            if(picker!=owner.picking){if(picker!=null)picker.HoverCompleted-=AttentionHit;picker=owner.picking;if(picker!=null)picker.HoverCompleted+=AttentionHit;}
            var input=owner.GetComponent<TimelinePointerInput>();double now=Time.realtimeSinceStartupAsDouble;
            Ray gaze=default,point=default;
            bool pointing=input!=null&&now-input.LastRayTime<.25&&(input.LastSource==1||input.LastSource==2||input.LastSource==4);
            bool gazing=input!=null&&input.EyeRay(out gaze);if(pointing)point=input.LastRay;
            if(!pointing&&input!=null)pointing=input.TryAssistantPointingRay(out point);
            if(narrator.Hovered){attention.Observe(now,coordinator.Stamp.SourceGeneration,facts,null,AttentionModality.AssistantUi,false);PublishCurrentAttention(now,facts);return;}
            SampleAttention(now,facts,gazeSample,gaze,AttentionModality.Gaze,gazing);
            SampleAttention(now,facts,pointSample,point,AttentionModality.Pointing,pointing);
            PublishCurrentAttention(now,facts);
            if(picker==null||picker.Busy||now<nextAttention||!owner.Ready||owner.TimelineSeekPending)return;
            preferPoint=!preferPoint;bool usePoint=pointing&&(preferPoint||!gazing);if(!usePoint&&!gazing)return;
            var sample=usePoint?pointSample:gazeSample;Ray ray=usePoint?point:gaze;
            nextAttention=now+.1;uint view=owner.points.SpatialViews?.HeroView??0;sample.WorldRay=ray;
            if(owner.points.SpatialViews!=null&&owner.points.SpatialViews.TryPickRay(ray,out var mappedView,out var mapped)){view=mappedView;ray=mapped;}
            var representation=owner.Session.Scene.Representations.FirstOrDefault(e=>e.view_id==view);if(representation==null)return;
            var viewContext=ViewContext.Read(representation.Parameters);var capturedSession=owner.Session;var capturedSource=coordinator.Stamp.SourceGeneration;sample.Facts=facts;pendingSample=sample;
            attentionRequest=picker.RequestHover(view,viewContext.Origin,RoboticsMeshRenderer.Matrix(viewContext.ViewFromRoot),ray,facts.Cursor,()=>owner.Session==capturedSession&&coordinator.Stamp.SourceGeneration==capturedSource&&!owner.TimelineSeekPending);
        }
        void SampleAttention(double now,AssistantRecordingFacts facts,AttentionSample sample,Ray ray,AttentionModality modality,bool valid)
        {
            if(valid&&now>=sample.NextRegionTest)
            {
                sample.NextRegionTest=now+.1;sample.RegionWorldRay=ray;sample.RegionFacts=facts;
                sample.Regions=owner.AssistantRegionsAlongRay(ray).Select(reference=>new AssistantFocus(reference,presentation.RegionLabel(reference),AssistantTargetKind.Region,evidenceId:reference)).Take(6).ToArray();
            }
            bool regionAligned=valid&&sample.Regions.Length>0&&Vector3.Angle(ray.direction,sample.RegionWorldRay.direction)<=1.5f&&Vector3.Distance(ray.origin,sample.RegionWorldRay.origin)<.02f;
            if(regionAligned){attention.ObserveCandidates(now,coordinator.Stamp.SourceGeneration,sample.RegionFacts,sample.Regions,modality);return;}
            bool aligned=valid&&sample.Target!=null&&Vector3.Angle(ray.direction,sample.WorldRay.direction)<=1.5f&&Vector3.Distance(ray.origin,sample.WorldRay.origin)<.02f;
            attention.Observe(now,coordinator.Stamp.SourceGeneration,aligned?sample.Facts:facts,aligned?sample.Target:null,modality,aligned);
            if(!aligned)sample.Target=null;
        }
        void PublishCurrentAttention(double now,AssistantRecordingFacts facts)
        {
            if(now<nextCurrentAttention)return;nextCurrentAttention=now+.2;
            coordinator.TryUpdateAttention(coordinator.Stamp,attention.LockReference(now,coordinator.Stamp.SourceGeneration,facts,maximumAgeSeconds:.12));
        }
        void SelectionHit(PickResult hit)
        {
            var facts=coordinator.State.Recording;if(facts==null)return;
            string reference=sources.FirstOrDefault(pair=>pair.Value.Entity==hit.Key.EntityIndex).Key;
            var target=new AssistantFocus(reference??("source:"+hit.Key.EntityIndex),hit.EntityPath,AssistantTargetKind.Entity,evidenceId:reference);
            uint entity=hit.Key.EntityIndex;
            var lastAnchor=owner.TryAssistantSourceBounds(entity,out var initialBounds)?initialBounds.center:narrator.SpherePosition;
            narrator.SetAnchor(target.Id,()=>{if(owner.TryAssistantSourceBounds(entity,out var bounds))lastAnchor=bounds.center;return lastAnchor;});
            narrator.SetProtectedSubject(target.Id,()=>owner.TryAssistantSourceBounds(entity,out var bounds)?bounds:new Bounds());
            narrator.UserInteraction(target);
            attention.Observe(Time.realtimeSinceStartupAsDouble,coordinator.Stamp.SourceGeneration,facts,target,AttentionModality.Selection);
        }
        public void ResolveWordReference(AssistantStamp stamp)
        {
            var timing=narrator.LastTranscriptTiming;var facts=coordinator.State.Recording;
            if(timing==null||facts==null||timing.UncertaintySeconds>.1||timing.TokenStarts==null||timing.Tokens==null||timing.TokenStarts.Length!=timing.Tokens.Length)return;
            var observed=attention.Snapshot();if(observed.Count==0)return;
            for(int i=0;i<timing.Tokens.Length;i++)
            {
                string word=timing.Tokens[i].Trim().Trim('▁','Ġ').ToLowerInvariant();
                if(word!="this"&&word!="that"&&word!="it"&&word!="there"&&word!="these"&&word!="those"&&word!="looking"&&word!="look"&&word!="pointing"&&word!="point"&&!word.Contains("这个")&&!word.Contains("那个")&&!word.Contains("这些")&&!word.Contains("那里")&&word!="这"&&word!="那"&&word!="看"&&word!="指"&&word!="它")continue;
                double time=timing.TokenStarts[i];
                if(double.IsNaN(time)||double.IsInfinity(time)||time<observed.Min(value=>value.StartedAt)||time>Time.realtimeSinceStartupAsDouble)continue;
                AttentionModality? preferred=word=="looking"||word=="look"||word=="看"?AttentionModality.Gaze:word=="pointing"||word=="point"||word=="指"?AttentionModality.Pointing:(AttentionModality?)null;
                var reference=attention.LockReference(time,stamp.SourceGeneration,facts,preferred,maximumAgeSeconds:1.5).WithAlignment(AttentionReferenceAlignment.RecognizedWordTimestamp);
                if(reference.Candidates.Count>0)coordinator.TryResolveUtterance(stamp,reference);
                return;
            }
        }
        void AttentionHit(PickResult hit)
        {
            if(hit.RequestId!=attentionRequest||pendingSample?.Facts==null)return;
            string reference=sources.FirstOrDefault(pair=>pair.Value.Entity==hit.Key.EntityIndex).Key;
            pendingSample.Target=new AssistantFocus(reference??("source:"+hit.Key.EntityIndex),hit.EntityPath,AssistantTargetKind.Entity,evidenceId:reference);
        }
        public UtteranceReference CaptureReference()
        {
            var facts=coordinator.State.Recording;return facts==null?null:attention.LockReference(Time.realtimeSinceStartupAsDouble,coordinator.Stamp.SourceGeneration,facts,maximumAgeSeconds:5).WithAlignment(AttentionReferenceAlignment.ActivationLockedWithoutWordTimestamps);
        }
        public void Dispose(){if(picker!=null)picker.HoverCompleted-=AttentionHit;if(owner!=null)owner.PickResolved-=SelectionHit;}
    }
}
