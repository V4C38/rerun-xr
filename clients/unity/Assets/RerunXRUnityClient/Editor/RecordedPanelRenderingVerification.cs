using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Independent byte oracle -> actual production uGUI/TMP render path.</summary>
    public static class RecordedPanelRenderingVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Recorded panels GPU: "+message);}
        static byte[] Hex(string text){var bytes=new byte[text.Length/2];for(int i=0;i<bytes.Length;i++)bytes[i]=Convert.ToByte(text.Substring(i*2,2),16);return bytes;}
        static byte[] Frame(byte[] body){var bytes=new byte[24+body.Length];System.Text.Encoding.ASCII.GetBytes("SERS").CopyTo(bytes,0);bytes[4]=1;BitConverter.GetBytes(17UL).CopyTo(bytes,8);BitConverter.GetBytes((uint)body.Length).CopyTo(bytes,20);body.CopyTo(bytes,24);return bytes;}
        static JObject Channel(bool points=false,int marker=1)=>JObject.Parse("{\"series_idx\":37,\"entity_idx\":7,\"column\":0,\"entity_path\":\"/pressure\",\"style\":{\"name\":\"pressure\",\"unit\":\"Pa\",\"rgba\":[40,220,80,255],\"width\":3,\"marker_size\":16,\"visible\":true,\"points\":"+(points?"true":"false")+",\"interpolation\":1,\"marker\":"+marker+",\"aggregation\":2}}");
        public static int Verify(string output)
        {
            RecordedPanelFontAssets.Ensure();var root=new GameObject("Independent recorded panel GPU source");var cameraRoot=new GameObject("Recorded panel verification camera");var camera=cameraRoot.AddComponent<Camera>();
            camera.transform.position=new Vector3(0,0,-10);camera.orthographic=true;camera.orthographicSize=1.5f;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(720,336,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            Texture2D image=null;
            try {
                root.layer=29;root.AddComponent<Canvas>().renderMode=RenderMode.WorldSpace;root.AddComponent<CanvasGroup>();root.transform.localScale=Vector3.one*.01f;
                var plot=root.AddComponent<SeriesPanelRenderer>();var theme=AssetDatabase.LoadAssetAtPath<RerunTheme>("Assets/RerunXRUnityClient/Resources/RerunXR/RerunTheme.asset");
                if(theme==null)theme=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>()?.theme;
                Need(theme!=null,"theme asset missing");const long t=1_800_000_000_000_000_001;
                plot.Initialize(5,"Independent variance + trace","Pa",theme,t,t+1,(a,b)=>{});plot.SetChannels(PlotChannelStyle.Read(new JArray(Channel())));
                var repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../../.."));var golden=JObject.Parse(File.ReadAllText(Path.Combine(repo,"tests/fixtures/panels/golden.json")));
                plot.Apply(new SeriesTile(Frame(Hex((string)golden["valid"][7]["hex"]))));plot.SetCursor(t+1);
                foreach(var item in root.GetComponentsInChildren<Transform>(true))item.gameObject.layer=29;
                Canvas.ForceUpdateCanvases();camera.Render();image=Read(target);
                Color Sample(float x,float y){var pixel=camera.WorldToScreenPoint(root.transform.TransformPoint(new Vector3(x,y,0)));return image.GetPixel(Mathf.Clamp(Mathf.RoundToInt(pixel.x),0,image.width-1),Mathf.Clamp(Mathf.RoundToInt(pixel.y),0,image.height-1));}
                // Golden y extent[-1,15],5%padding gives[-1.8,15.8].
                float Y(float value)=>-90+(value+1.8f)/17.6f*164;
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllBytes(output,image.EncodeToPNG());
                var band=Sample(32.5f,Y(2));var trace=Sample(32.5f,Y(6));
                Need(band.g>band.r*1.5f&&band.g>.03f,"uncertainty band has no actual pixels");
                Need(trace.g>band.g*1.5f,"independent representative trace was replaced by envelope midpoint");
                Need(plot.AllTracesPopulated&&plot.TraceVertexCount>0,"production plot contains no vertices");
                Directory.CreateDirectory(Path.GetDirectoryName(output));File.WriteAllBytes(output,image.EncodeToPNG());
                // All authored marker shapes exercise production geometry, bounded
                // vertices and retained source count; replay capture checks UI pixels.
                int vertices=plot.TraceVertexCount;
                for(int marker=1;marker<=10;marker++){var channel=Channel(true,marker);plot.SetChannels(PlotChannelStyle.Read(new JArray(channel)));Canvas.ForceUpdateCanvases();Need(plot.TraceVertexCount>0&&plot.TraceVertexCount<65535,"marker geometry empty or exceeds uGUI limit");}
                var font=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(LabelFontAssets.FontPath);
                var cjk=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(RecordedPanelFontAssets.CjkPath);var emoji=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(RecordedPanelFontAssets.EmojiPath);
                Need(font.fallbackFontAssetTable.Contains(cjk)&&font.fallbackFontAssetTable.Contains(emoji)&&cjk.HasCharacter(0x4e2d)&&emoji.HasCharacter(0x1f600),"packaged multilingual fallback absent");
                Need(cjk.atlasTextureCount==1&&emoji.atlasTextureCount==1&&!cjk.isMultiAtlasTexturesEnabled&&!emoji.isMultiAtlasTexturesEnabled,"font atlas residency is unbounded");
                Debug.Log("Recorded panel GPU: two independent band/trace pixels and ten source marker shape meshes verified, vertices="+vertices);return 2;
            }finally{if(image!=null)UnityEngine.Object.DestroyImmediate(image);camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(root);}
        }
        static Texture2D Read(RenderTexture target){var before=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(target.width,target.height,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();RenderTexture.active=before;return image;}
    }
}
