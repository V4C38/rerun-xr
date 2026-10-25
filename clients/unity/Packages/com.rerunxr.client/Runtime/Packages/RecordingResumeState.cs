#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    public sealed class RecordingResumeState
    {
        public string Timeline { get; }
        public long Cursor { get; }
        public double Speed { get; }
        public RecordingResumeState(string timeline,long cursor,double speed)
        {
            if(string.IsNullOrEmpty(timeline)||Encoding.UTF8.GetByteCount(timeline)>4096)throw new ArgumentException("Invalid resume timeline",nameof(timeline));
            if(!PlaybackRates.IsSupported(speed))throw new ArgumentOutOfRangeException(nameof(speed));
            Timeline=timeline;Cursor=cursor;Speed=speed;
        }
    }
    public sealed partial class RecordingLibrary
    {
        string ResumePath(string identity)
        { _=Destination(identity);return System.IO.Path.Combine(root,".resume-"+identity+".json"); }
        /// <summary>Small mutable preferences live outside the immutable installation. Cursor is decimal text.</summary>
        public void SaveResume(string identity,RecordingResumeState resume)
        {
            if(resume==null)throw new ArgumentNullException(nameof(resume));
            lock(leasesGate)
            {
                var manifest=ReadManifest(Destination(identity),identity);
                if(!manifest.Timelines.Contains(resume.Timeline))throw new ArgumentException("Resume timeline is not exported");
                string target=ResumePath(identity),temporary=target+".tmp";Safe(target);Safe(temporary);
                var json=new JObject{["schema"]=1,["identity"]=identity,["timeline"]=resume.Timeline,["cursor"]=resume.Cursor.ToString(CultureInfo.InvariantCulture),["speed"]=resume.Speed};
                byte[] bytes=Encoding.UTF8.GetBytes(json.ToString(Newtonsoft.Json.Formatting.None));
                if(bytes.Length>32768)throw new InvalidDataException("Resume state exceeds bound");
                try
                {
                    using(var stream=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None))
                    {stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
                    if(File.Exists(target))File.Replace(temporary,target,null);else File.Move(temporary,target);
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
        }
        /// <summary>Corrupt, obsolete or missing preferences never prevent opening the recording.</summary>
        public RecordingResumeState? ReadResume(string identity)
        {
            lock(leasesGate)
            {
                string path=ResumePath(identity);Safe(path);
                try
                {
                    if(!Directory.Exists(Destination(identity))||!File.Exists(path)||new FileInfo(path).Length>32768)return null;
                    var json=PackageManifest.ParseObject(File.ReadAllBytes(path));
                    if(PackageManifest.UInt(json["schema"])!=1||(string?)json["identity"]!=identity)return null;
                    string cursor=PackageManifest.Text(json["cursor"],21);
                    if(!long.TryParse(cursor,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value))return null;
                    var speed=json["speed"];
                    if(speed==null||(speed.Type!=JTokenType.Float&&speed.Type!=JTokenType.Integer))return null;
                    return new RecordingResumeState(PackageManifest.Text(json["timeline"],4096),value,(double)speed);
                }
                catch(InvalidDataException){return null;}
                catch(IOException){return null;}
                catch(ArgumentException){return null;}
                catch(FormatException){return null;}
                catch(InvalidCastException){return null;}
                catch(OverflowException){return null;}
            }
        }
    }
}
