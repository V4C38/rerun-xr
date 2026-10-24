using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Bounded presentation-only PNG cache, separate from recording manifests.</summary>
    public static class RecordingThumbnailCache
    {
        const int MaximumEntries=16,MaximumFileBytes=1024*1024;
        static readonly Dictionary<string,Texture2D> textures=new Dictionary<string,Texture2D>();
        static readonly LinkedList<string> recent=new LinkedList<string>();
        static string DirectoryPath=>Path.Combine(Application.persistentDataPath,"RecordingThumbnails");
        static bool Valid(string identity)=>identity!=null&&identity.Length==64&&System.Text.RegularExpressions.Regex.IsMatch(identity,"\\A[0-9a-f]{64}\\z");
        public static Texture2D Load(string identity)
        {
            if(!Valid(identity))return null;
            if(textures.TryGetValue(identity,out var found)){recent.Remove(identity);recent.AddLast(identity);return found;}
            try
            {
                var path=Path.Combine(DirectoryPath,identity+".png");var file=new FileInfo(path);if(!file.Exists||file.Length<24||file.Length>MaximumFileBytes)return null;
                var bytes=File.ReadAllBytes(path);if(bytes[0]!=137||bytes[1]!=80||bytes[2]!=78||bytes[3]!=71)return null;
                uint width=U32(bytes,16),height=U32(bytes,20);if(width==0||height==0||width>512||height>512)return null;
                var texture=new Texture2D(2,2,TextureFormat.RGBA32,false);if(!texture.LoadImage(bytes,true)){UnityEngine.Object.Destroy(texture);return null;}
                while(textures.Count>=MaximumEntries){var old=recent.First.Value;recent.RemoveFirst();UnityEngine.Object.Destroy(textures[old]);textures.Remove(old);}
                textures[identity]=texture;recent.AddLast(identity);return texture;
            }
            catch(Exception error)when(error is IOException||error is UnauthorizedAccessException||error is ArgumentException){return null;}
        }
        static uint U32(byte[] bytes,int at)=>(uint)bytes[at]<<24|(uint)bytes[at+1]<<16|(uint)bytes[at+2]<<8|bytes[at+3];
        public static bool Exists(string identity)=>Valid(identity)&&File.Exists(Path.Combine(DirectoryPath,identity+".png"));
        public static void Save(string identity,Texture source)
        {
            if(!Valid(identity)||source==null||Exists(identity))return;
            RenderTexture temporary=null;Texture2D thumbnail=null;var previous=RenderTexture.active;
            try
            {
                temporary=RenderTexture.GetTemporary(256,144,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);Graphics.Blit(source,temporary);RenderTexture.active=temporary;
                thumbnail=new Texture2D(256,144,TextureFormat.RGB24,false);thumbnail.ReadPixels(new Rect(0,0,256,144),0,0);thumbnail.Apply();var bytes=thumbnail.EncodeToPNG();
                if(bytes.Length>MaximumFileBytes)return;Directory.CreateDirectory(DirectoryPath);var path=Path.Combine(DirectoryPath,identity+".png");File.WriteAllBytes(path+".tmp",bytes);File.Move(path+".tmp",path);
                // Cache is disposable; cap disk use independently of installed recordings.
                var files=new DirectoryInfo(DirectoryPath).GetFiles("*.png");Array.Sort(files,(a,b)=>b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));long retained=0;
                foreach(var file in files){retained+=file.Length;if(retained>16*1024*1024)file.Delete();}
            }
            catch(Exception error)when(error is IOException||error is UnauthorizedAccessException){Debug.LogWarning("Recording thumbnail was not cached: "+error.Message);}
            finally{RenderTexture.active=previous;if(temporary!=null)RenderTexture.ReleaseTemporary(temporary);if(thumbnail!=null)UnityEngine.Object.Destroy(thumbnail);}
        }
    }
}
