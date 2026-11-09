using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using RerunXR.Client.Assistant;

namespace RerunXR.Presentation
{
    /// <summary>Stream a pinned paired-host pack to app-private storage; never load model bytes on Unity's heap.</summary>
    public static class LocalSpeechPackInstaller
    {
        public const long MaximumAssetBytes=1024L*1024*1024;
        public const long MaximumPackBytes=2L*1024*1024*1024;
        public static string InstalledRoot()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using(var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer"))using(var activity=unity.GetStatic<AndroidJavaObject>("currentActivity"))using(var files=activity.Call<AndroidJavaObject>("getFilesDir"))return Path.Combine(files.Call<string>("getCanonicalPath"),"Speech");
#else
            throw new PlatformNotSupportedException("Local voice requires Android");
#endif
        }
        public static async Task<string> InstallFromPairedHostAsync(AssistantServiceClient service,string expectedManifestSha256,Action<string> status,CancellationToken cancellation)
        {
            string root=InstalledRoot();Directory.CreateDirectory(root);string manifestPath=Path.Combine(root,"manifest.json");
            byte[] manifest;
            if(await Matches(manifestPath,expectedManifestSha256,null,cancellation))manifest=await Task.Run(()=>File.ReadAllBytes(manifestPath),cancellation);
            else manifest=await service.GetSpeechManifestAsync(expectedManifestSha256,cancellation);
            var value=JObject.Parse(Encoding.UTF8.GetString(manifest));
            if((string)value["format"]!="rerun-xr-speech-pack/1"||!(value["files"] is JArray inventory)||inventory.Count==0||inventory.Count>1024)throw new InvalidDataException("Unsupported voice inventory");
            long total=0,done=0;
            foreach(var row in inventory){long bytes=(long)row["bytes"];total=checked(total+bytes);if(bytes<=0||bytes>MaximumAssetBytes||total>MaximumPackBytes)throw new InvalidDataException("Voice inventory exceeds bound");}
            foreach(var row in inventory){cancellation.ThrowIfCancellationRequested();string relative=(string)row["path"],sha=(string)row["sha256"];long bytes=(long)row["bytes"];
                if(string.IsNullOrEmpty(relative)||relative.Length>512||relative.Contains("\\")||relative.Contains(":")||Path.IsPathRooted(relative))throw new InvalidDataException("Unsafe voice asset");foreach(var part in relative.Split('/'))if(part.Length==0||part=="."||part=="..")throw new InvalidDataException("Unsafe voice asset segment");
                string destination=Path.Combine(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(destination));
                if(!await Matches(destination,sha,bytes,cancellation)){
                    string temporary=destination+".part";
                    try{using(var output=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None,65536,true)){
                        long offset=0;while(offset<bytes){cancellation.ThrowIfCancellationRequested();int count=(int)Math.Min(262144,bytes-offset);var block=await service.GetSpeechChunkAsync(relative,offset,count,cancellation);if(block.Length!=count)throw new InvalidDataException("Voice chunk length differs from pinned inventory");await output.WriteAsync(block,0,block.Length,cancellation);offset+=block.Length;status?.Invoke("Preparing local voice "+((done+offset)*100/total)+"%");}}
                        if(!await Matches(temporary,sha,bytes,cancellation))throw new InvalidDataException("Voice asset checksum mismatch");if(File.Exists(destination))File.Delete(destination);File.Move(temporary,destination);
                    }finally{if(File.Exists(temporary))File.Delete(temporary);}
                }
                done+=bytes;
            }
            // Publish the manifest last. No partial installation is ever announced as ready.
            string pending=manifestPath+".part";await Task.Run(()=>File.WriteAllBytes(pending,manifest),cancellation);cancellation.ThrowIfCancellationRequested();if(File.Exists(manifestPath))File.Delete(manifestPath);File.Move(pending,manifestPath);return root;
        }
        static Task<bool> Matches(string path,string expected,long? bytes,CancellationToken cancellation)=>Task.Run(()=>{
            cancellation.ThrowIfCancellationRequested();if(!File.Exists(path)||bytes.HasValue&&new FileInfo(path).Length!=bytes.Value)return false;
            using var stream=File.OpenRead(path);using var algorithm=SHA256.Create();string actual=BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","").ToLowerInvariant();cancellation.ThrowIfCancellationRequested();return actual==expected;
        },cancellation);
    }
}
