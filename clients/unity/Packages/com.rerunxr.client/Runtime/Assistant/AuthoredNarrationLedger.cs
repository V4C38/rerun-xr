using System;
using System.Collections.Generic;
namespace RerunXR.Client.Assistant
{
    public enum AuthoredNarrationState { Preparing, Started, Paused, Completed, Retired }
    /// <summary>Logical UI narration belongs to a presentation session, not a recording source stamp.</summary>
    public sealed class AuthoredNarrationLedger
    {
        readonly Dictionary<string,AuthoredNarrationState> states=new Dictionary<string,AuthoredNarrationState>(StringComparer.Ordinal);
        public bool CanStart(string id)=>!states.ContainsKey(id);
        public bool IsInFlight(string id)=>states.TryGetValue(id,out var state)&&(state==AuthoredNarrationState.Preparing||state==AuthoredNarrationState.Started||state==AuthoredNarrationState.Paused);
        public bool Completed(string id)=>states.TryGetValue(id,out var state)&&state==AuthoredNarrationState.Completed;
        public bool Finished(string id)=>states.TryGetValue(id,out var state)&&(state==AuthoredNarrationState.Completed||state==AuthoredNarrationState.Retired);
        public bool Prepare(string id){if(!CanStart(id))return false;states.Add(id,AuthoredNarrationState.Preparing);return true;}
        public void Started(string id){if(IsInFlight(id))states[id]=AuthoredNarrationState.Started;}
        public void Paused(string id){if(IsInFlight(id))states[id]=AuthoredNarrationState.Paused;}
        public void Complete(string id){if(IsInFlight(id))states[id]=AuthoredNarrationState.Completed;}
        public void Retire(string id){if(!Completed(id))states[id]=AuthoredNarrationState.Retired;}
        public void Reset()=>states.Clear();
    }
}
