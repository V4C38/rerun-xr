#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
namespace RerunXR.Client
{
    public interface IPresentationPreferenceStore { float GetFloat(string key,float fallback);void SetFloat(string key,float value); }
    public interface IWorkspacePreferenceProvider { WorkspacePreferences Preferences {get;} }
    /// <summary>Application-scoped presentation values. No source URLs or session credentials.</summary>
    public sealed class PresentationPreferences
    {
        readonly IPresentationPreferenceStore store;
        readonly string prefix,application;
        readonly WorkspacePreferences? preferences;
        public PresentationPreferences(IPresentationPreferenceStore store,string applicationId)
        {
            this.store=store??throw new ArgumentNullException(nameof(store));
            if(string.IsNullOrEmpty(applicationId)||applicationId.Length>8192||Encoding.UTF8.GetByteCount(applicationId)>32768)throw new ArgumentException("Invalid application identity",nameof(applicationId));
            application=applicationId;preferences=(store as IWorkspacePreferenceProvider)?.Preferences;
            using var sha=SHA256.Create();var hash=sha.ComputeHash(Encoding.UTF8.GetBytes(applicationId));
            var text=new StringBuilder(64);foreach(var value in hash)text.Append(value.ToString("x2",System.Globalization.CultureInfo.InvariantCulture));
            prefix="rerunxr.app."+text+".";
        }
        static bool Positive(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value)&&value>0;
        public float MapScale(float fallback)=>MapScale(fallback,float.Epsilon,1);
        public float MapScale(float fallback,float minimum,float maximum)
        {
            if(!Positive(fallback)||!Positive(minimum)||!Positive(maximum)||minimum>maximum)throw new ArgumentOutOfRangeException(nameof(fallback));
            float value;
            if(preferences!=null)
            {
                if(!preferences.TryMapScale(application,out value))
                {
                    value=preferences.CanMigrateLegacy(application)?store.GetFloat(prefix+"mapScale",float.NaN):float.NaN;
                    if(Positive(value)&&value<=1000)preferences.SaveMapScale(application,value);
                }
            }
            else value=store.GetFloat(prefix+"mapScale",float.NaN);
            if(!Positive(value)||value>1000)value=fallback;
            return Math.Max(minimum,Math.Min(maximum,value));
        }
        public void SaveMapScale(float value)
        {
            if(!Positive(value)||value>1000)throw new ArgumentOutOfRangeException(nameof(value));
            if(preferences!=null)preferences.SaveMapScale(application,value);else store.SetFloat(prefix+"mapScale",value);
        }
        public float PlaybackSpeed(float fallback=1)
        {
            if(!PlaybackRates.IsSupported(fallback))throw new ArgumentOutOfRangeException(nameof(fallback));float value;
            if(preferences!=null)
            {
                if(!preferences.TryPlaybackSpeed(application,out value))
                {
                    value=preferences.CanMigrateLegacy(application)?store.GetFloat(prefix+"playbackSpeed",float.NaN):float.NaN;
                    if(PlaybackRates.IsSupported(value))preferences.SavePlaybackSpeed(application,value);
                }
            }
            else value=store.GetFloat(prefix+"playbackSpeed",float.NaN);
            return PlaybackRates.IsSupported(value)?value:fallback;
        }
        public void SavePlaybackSpeed(float value)
        {
            if(!PlaybackRates.IsSupported(value))throw new ArgumentOutOfRangeException(nameof(value));
            if(preferences!=null)preferences.SavePlaybackSpeed(application,value);else store.SetFloat(prefix+"playbackSpeed",value);
        }
    }
}
