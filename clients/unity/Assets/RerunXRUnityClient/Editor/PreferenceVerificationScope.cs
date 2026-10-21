#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using RerunXR.Client;
using RerunXR.Presentation;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Other verification families keep deterministic histories without changing user preferences.</summary>
    sealed class PreferenceVerificationScope:IDisposable
    {
        sealed class MemoryStore:IWorkspacePreferenceStore
        {
            readonly Dictionary<string,string> values=new Dictionary<string,string>();
            public string Read(string key)=>values.TryGetValue(key,out var value)?value:null;
            public void Write(string key,string value)=>values[key]=value;
            public void Flush(){}
        }
        IDisposable owned;
        public PreferenceVerificationScope(){var preferences=new WorkspacePreferences(new MemoryStore());preferences.ResetPresentation();owned=UnityWorkspacePreferences.OverrideForVerification(preferences);}
        public void Dispose(){owned?.Dispose();owned=null;}
    }
}
#endif
