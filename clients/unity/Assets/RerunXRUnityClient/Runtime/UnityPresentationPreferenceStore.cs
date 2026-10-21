using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class UnityPresentationPreferenceStore:IPresentationPreferenceStore
    {
        public float GetFloat(string key,float fallback)=>PlayerPrefs.GetFloat(key,fallback);
        public void SetFloat(string key,float value)=>PlayerPrefs.SetFloat(key,value);
    }
}
