#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
namespace RerunXR.Client
{
    public interface IPresentationPreferenceStore { float GetFloat(string key,float fallback);void SetFloat(string key,float value); }
    /// <summary>Only presentation values, scoped by application identity; never source URLs or session tokens.</summary>
    public sealed class PresentationPreferences
    {
        readonly IPresentationPreferenceStore store;
        readonly string prefix;
        public PresentationPreferences(IPresentationPreferenceStore store,string applicationId)
        {
            this.store=store??throw new ArgumentNullException(nameof(store));
            if(string.IsNullOrEmpty(applicationId)||Encoding.UTF8.GetByteCount(applicationId)>512)throw new ArgumentException("Invalid application identity",nameof(applicationId));
            using var sha=SHA256.Create();var hash=sha.ComputeHash(Encoding.UTF8.GetBytes(applicationId));
            var text=new StringBuilder(64);foreach(var value in hash)text.Append(value.ToString("x2",System.Globalization.CultureInfo.InvariantCulture));
            prefix="rerunxr.app."+text+".";
        }
        static bool Positive(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value)&&value>0;
        public float MapScale(float fallback){if(!Positive(fallback))throw new ArgumentOutOfRangeException(nameof(fallback));var value=store.GetFloat(prefix+"mapScale",fallback);return Positive(value)?value:fallback;}
        public void SaveMapScale(float value){if(!Positive(value))throw new ArgumentOutOfRangeException(nameof(value));store.SetFloat(prefix+"mapScale",value);}
        public float PlaybackSpeed(float fallback=1){if(!Positive(fallback)||fallback>16)throw new ArgumentOutOfRangeException(nameof(fallback));var value=store.GetFloat(prefix+"playbackSpeed",fallback);return Positive(value)&&value<=16?value:fallback;}
        public void SavePlaybackSpeed(float value){if(!Positive(value)||value>16)throw new ArgumentOutOfRangeException(nameof(value));store.SetFloat(prefix+"playbackSpeed",value);}
    }
}
