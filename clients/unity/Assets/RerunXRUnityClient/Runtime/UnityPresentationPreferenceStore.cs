using System;
using System.IO;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class UnityPresentationPreferenceStore:IPresentationPreferenceStore,IWorkspacePreferenceProvider
    {
        public WorkspacePreferences Preferences=>UnityWorkspacePreferences.Current;
        public float GetFloat(string key,float fallback)=>PlayerPrefs.GetFloat(key,fallback);
        public void SetFloat(string key,float value)=>PlayerPrefs.SetFloat(key,value);
    }
    public sealed class UnityWorkspacePreferenceStore:IWorkspacePreferenceStore
    {
        readonly string prefix;
        public UnityWorkspacePreferenceStore(string prefix=""){this.prefix=prefix??throw new ArgumentNullException(nameof(prefix));}
        public string Read(string key){try{return PlayerPrefs.HasKey(prefix+key)?PlayerPrefs.GetString(prefix+key):null;}catch(PlayerPrefsException error){throw new IOException("Saved settings could not be read",error);}}
        public void Write(string key,string value){try{PlayerPrefs.SetString(prefix+key,value);}catch(PlayerPrefsException error){throw new IOException("Settings storage is unavailable",error);}}
        public void Flush(){try{PlayerPrefs.Save();}catch(PlayerPrefsException error){throw new IOException("Settings could not be saved",error);}}
    }
    public static class UnityWorkspacePreferences
    {
        static WorkspacePreferences current;
        // Lazy: Unity APIs are called only from the runtime composition root, never a MonoBehaviour initializer.
        public static WorkspacePreferences Current=>current??(current=new WorkspacePreferences(new UnityWorkspacePreferenceStore()));
#if UNITY_EDITOR
        public static IDisposable OverrideForVerification(WorkspacePreferences value){var previous=current;current=value??throw new ArgumentNullException(nameof(value));return new Restore(()=>current=previous);}
        sealed class Restore:IDisposable{Action restore;public Restore(Action action){restore=action;}public void Dispose(){var action=restore;restore=null;action?.Invoke();}}
#endif
    }
}
