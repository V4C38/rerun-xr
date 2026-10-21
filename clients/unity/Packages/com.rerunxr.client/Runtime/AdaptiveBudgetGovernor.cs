#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RerunXR.Client
{
    public sealed class LoadBudgetDecision
    {
        public IReadOnlyDictionary<string,int> Rates {get;}
        public bool Restoring {get;}
        public string Reason=>Restoring?"Restoring update rates after sustained headroom":"Reducing update rates for sustained frame pressure";
        internal LoadBudgetDecision(Dictionary<string,int> rates,bool restoring){Rates=rates;Restoring=restoring;}
    }
    /// <summary>Measured load feedback with hysteresis. A request never changes
    /// acknowledged rates; source scene metadata remains authoritative.</summary>
    public sealed class AdaptiveBudgetGovernor
    {
        sealed class Rate {public int Desired,Acknowledged;public int? Pending;public double Sent;}
        readonly Dictionary<string,Rate> rates=new Dictionary<string,Rate>();
        readonly HashSet<string> active=new HashSet<string>();
        double previous=double.NaN,ema,overSince=double.NaN,underSince=double.NaN,nextDecision;
        int minimum=1;
        public bool HasValidTelemetry {get;private set;}
        public bool Reduced=>rates.Values.Any(rate=>rate.Acknowledged<rate.Desired);
        public bool Pending=>rates.Values.Any(rate=>rate.Pending.HasValue);
        public double Pressure=>HasValidTelemetry?ema:double.NaN;
        public void Reset(){rates.Clear();active.Clear();previous=overSince=underSince=double.NaN;ema=nextDecision=0;minimum=1;HasValidTelemetry=false;}
        public void Acknowledge(IReadOnlyDictionary<string,int> acknowledged,double minimumRate,IEnumerable<string> dynamicClasses)
        {
            if(acknowledged.Count>32||!Finite(minimumRate)||minimumRate<1||minimumRate>30)throw new InvalidDataException("Invalid load governor minimum rate");
            int floor=(int)Math.Ceiling(minimumRate);
            foreach(var entry in acknowledged)if(string.IsNullOrEmpty(entry.Key)||entry.Key.Length>64||entry.Value<floor||entry.Value>30)throw new InvalidDataException("Invalid acknowledged class rate");
            var dynamic=dynamicClasses.ToArray();if(dynamic.Length>32||dynamic.Any(name=>name==null||name.Length>64))throw new InvalidDataException("Invalid active rate classes");
            minimum=floor;active.Clear();foreach(var name in dynamic)if(acknowledged.ContainsKey(name))active.Add(name);
            foreach(var name in rates.Keys.Where(name=>!acknowledged.ContainsKey(name)).ToArray())rates.Remove(name);
            foreach(var entry in acknowledged){if(!rates.TryGetValue(entry.Key,out var rate)){rate=new Rate{Desired=entry.Value};rates.Add(entry.Key,rate);}rate.Desired=Math.Max(minimum,rate.Desired);rate.Acknowledged=entry.Value;if(rate.Pending==entry.Value)rate.Pending=null;}
        }
        public void SetDesired(string name,int cap)
        {
            if(!rates.TryGetValue(name,out var rate)||cap<minimum||cap>30)throw new ArgumentOutOfRangeException(nameof(cap));
            rate.Desired=cap;rate.Pending=null;overSince=underSince=double.NaN;
        }
        public void Reject(double now)
        {
            if(!Finite(now))throw new ArgumentOutOfRangeException(nameof(now));
            foreach(var rate in rates.Values)rate.Pending=null;
            nextDecision=Math.Max(nextDecision,now+5);overSince=underSince=double.NaN;
        }
        public LoadBudgetDecision? Observe(double now,double cpuMs,double gpuMs,double frameBudgetMs)
        {
            if(!Finite(now)||now<0||!Finite(frameBudgetMs)||frameBudgetMs<=0)throw new ArgumentOutOfRangeException(nameof(now));
            if(!double.IsNaN(previous)&&now<previous)throw new InvalidOperationException("Load clock moved backwards");
            // Zero GPU time means unsupported/unavailable telemetry, not an idle GPU.
            if(!Finite(cpuMs)||!Finite(gpuMs)||cpuMs<=0||gpuMs<=0){HasValidTelemetry=false;previous=now;overSince=underSince=double.NaN;return null;}
            double elapsed=double.IsNaN(previous)?0:now-previous;
            if(elapsed<.5&&HasValidTelemetry)return null;
            double pressure=Math.Max(cpuMs,gpuMs)/frameBudgetMs;
            bool restart=!HasValidTelemetry||elapsed>2;
            ema=restart?pressure:ema+(pressure-ema)*(1-Math.Exp(-elapsed/1.5));previous=now;HasValidTelemetry=true;
            if(restart)overSince=underSince=double.NaN;
            if(ema>1.08){if(double.IsNaN(overSince))overSince=now;underSince=double.NaN;}
            else if(ema<.70){if(double.IsNaN(underSince))underSince=now;overSince=double.NaN;}
            else overSince=underSince=double.NaN;
            foreach(var rate in rates.Values)if(rate.Pending.HasValue&&now-rate.Sent>=5){rate.Pending=null;nextDecision=Math.Max(nextDecision,now+3);}
            if(now<nextDecision||Pending)return null;
            bool lower=!double.IsNaN(overSince)&&now-overSince>=2;
            bool restore=!double.IsNaN(underSince)&&now-underSince>=10;
            if(!lower&&!restore)return null;
            var changes=new Dictionary<string,int>();
            foreach(var name in active.OrderBy(name=>name,StringComparer.Ordinal)){
                var rate=rates[name];int target=lower?Math.Max(minimum,(int)Math.Floor(rate.Acknowledged*.8)):Math.Min(rate.Desired,rate.Acknowledged+1);
                if(lower)target=Math.Min(target,rate.Desired);
                if(target!=rate.Acknowledged)changes.Add(name,target);
            }
            nextDecision=now+3;overSince=underSince=double.NaN;
            if(changes.Count==0)return null;
            foreach(var change in changes){rates[change.Key].Pending=change.Value;rates[change.Key].Sent=now;}
            return new LoadBudgetDecision(changes,restore);
        }
        static bool Finite(double number)=>!double.IsNaN(number)&&!double.IsInfinity(number);
    }
}
