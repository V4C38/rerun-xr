#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor.Android;
using UnityEditor.Build;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Enables plain LAN connections and attaches the connect-code intent to Unity's activity.</summary>
    public sealed class ConnectivityAndroidBuild:IPostGenerateGradleAndroidProject
    {
        public int callbackOrder=>900;
        static readonly XNamespace Android="http://schemas.android.com/apk/res/android";
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var activitySource=Path.Combine(path,"src/main/java/io/rerun/xr/connectivity/RerunXRActivity.java");
            Directory.CreateDirectory(Path.GetDirectoryName(activitySource));
            File.Copy("Assets/RerunXRUnityClient/Editor/Android/RerunXRActivity.java.txt",activitySource,true);
            var candidates=new[]{Path.Combine(path,"src/main/AndroidManifest.xml"),Path.GetFullPath(Path.Combine(path,"../launcher/src/main/AndroidManifest.xml"))};
            foreach(var file in candidates.Where(File.Exists))
            {
                var xml=XDocument.Load(file);if(AddConnectIntent(xml)){xml.Save(file);return;}
            }
            throw new BuildFailedException("Cannot attach the RerunXR connect-code handler: generated Unity launcher activity was not found.");
        }
        public static bool AddConnectIntent(XDocument manifest)
        {
            var activities=manifest.Root?.Element("application")?.Elements("activity");if(activities==null)return false;
            var activity=activities.FirstOrDefault(item=>item.Elements("intent-filter").Any(filter=>filter.Elements("action").Any(action=>(string)action.Attribute(Android+"name")=="android.intent.action.MAIN")));
            if(activity==null)return false;
            manifest.Root.Element("application").SetAttributeValue(Android+"usesCleartextTraffic","true");
            activity.SetAttributeValue(Android+"name","io.rerun.xr.connectivity.RerunXRActivity");
            activity.SetAttributeValue(Android+"launchMode","singleTask");
            if(activity.Elements("intent-filter").Any(filter=>filter.Elements("data").Any(data=>(string)data.Attribute(Android+"scheme")=="rerun-xr")))return true;
            activity.Add(new XElement("intent-filter",new XElement("action",new XAttribute(Android+"name","android.intent.action.VIEW")),new XElement("category",new XAttribute(Android+"name","android.intent.category.DEFAULT")),new XElement("category",new XAttribute(Android+"name","android.intent.category.BROWSABLE")),new XElement("data",new XAttribute(Android+"scheme","rerun-xr"))));
            return true;
        }
    }
}
#endif
