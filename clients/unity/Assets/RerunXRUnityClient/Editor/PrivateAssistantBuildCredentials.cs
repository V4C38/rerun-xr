#if UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Private local APK input, never a checked-in runtime setting or build-provenance value.</summary>
    public sealed class PrivateAssistantBuildCredentials:IDisposable
    {
        public const string AssetPath="Assets/Resources/RerunXRPrivate/OpenAI.json";
        readonly bool injected;
        PrivateAssistantBuildCredentials(bool injected){this.injected=injected;}
        [DllImport("libc",SetLastError=true)]static extern int chmod(string path,uint mode);
        static string FullPath=>Path.Combine(Application.dataPath,"Resources/RerunXRPrivate/OpenAI.json");
        static void Protect(string path,uint mode){if((Application.platform==RuntimePlatform.OSXEditor||Application.platform==RuntimePlatform.LinuxEditor)&&chmod(path,mode)!=0)throw new BuildFailedException("Cannot protect the transient private assistant resource");}
        public static PrivateAssistantBuildCredentials InjectForAndroidBuild()
        {
            CleanupGeneratedResource();
            // Forget a previous private TextAsset before a public build collects resources.
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            string policyPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../../../assistant/system-prompt.txt"));
            if(!File.Exists(policyPath)||File.ReadAllText(policyPath,Encoding.UTF8)!=AssistantModelPolicy.Instructions)throw new BuildFailedException("Assistant instructions differ from the canonical policy; run scripts/prepare-assistant-policy.py");
            string enabled=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI")??"0";
            if(enabled=="0")return new PrivateAssistantBuildCredentials(false);
            if(enabled!="1")throw new BuildFailedException("Invalid private assistant build mode");
            string keyPath=Environment.GetEnvironmentVariable("RERUN_XR_PRIVATE_OPENAI_KEY_FILE")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config/rerun-xr/pico-assistant/openai-api-key");
            if(!File.Exists(keyPath))throw new BuildFailedException("Private voice was requested but its credential file is missing");
            try
            {
                string key;using(var input=new FileStream(keyPath,FileMode.Open,FileAccess.Read,FileShare.Read)){if(input.Length<24||input.Length>1024)throw new InvalidDataException();using var reader=new StreamReader(input,new UTF8Encoding(false,true));key=reader.ReadToEnd().Trim();}
                var content=new JObject{["format"]="rerun-xr-private-openai/1",["api_key"]=key,["model"]="gpt-6.1-sol"}.ToString(Formatting.None);
                // Validate without retaining or logging a serializable credential object.
                using(var validation=OpenAiAssistantModelClient.FromPrivateConfiguration(content)){}
                string directory=Path.GetDirectoryName(FullPath);Directory.CreateDirectory(directory);Protect(directory,448);
                using(var file=new FileStream(FullPath,FileMode.CreateNew,FileAccess.Write,FileShare.None)){Protect(FullPath,384);var bytes=new UTF8Encoding(false).GetBytes(content);file.Write(bytes,0,bytes.Length);}
                AssetDatabase.ImportAsset(AssetPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                return new PrivateAssistantBuildCredentials(true);
            }
            catch{CleanupGeneratedResource();throw new BuildFailedException("Could not prepare the private OpenAI credential for this APK");}
        }
        public void VerifyPacked(BuildReport report)
        {
            if(!injected)return;
            foreach(var asset in report.packedAssets)foreach(var entry in asset.contents)
                if(entry.sourceAssetPath==AssetPath){Debug.Log("RERUN_XR_PRIVATE_ASSISTANT_PACKED "+AssetPath);return;}
            throw new BuildFailedException("Private voice credential resource is missing from the built player");
        }
        public static void CleanupGeneratedResource()
        {
            try
            {
                if(File.Exists(FullPath))File.Delete(FullPath);
                if(File.Exists(FullPath+".meta"))File.Delete(FullPath+".meta");
                string directory=Path.GetDirectoryName(FullPath);
                if(Directory.Exists(directory)&&Directory.GetFileSystemEntries(directory).Length==0){Directory.Delete(directory);if(File.Exists(directory+".meta"))File.Delete(directory+".meta");}
            }
            catch{throw new BuildFailedException("Could not remove the transient private assistant resource");}
        }
        public void Dispose(){CleanupGeneratedResource();if(injected)AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);}
        [InitializeOnLoadMethod]static void RecoverInterruptedBuild(){if(!BuildPipeline.isBuildingPlayer)CleanupGeneratedResource();}
    }
}
#endif
