#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Close-up screenshot of an actual production panel, preserving its state and materials.</summary>
    public static class ReviewPanelCapture
    {
        public static void Save(Transform panel,Vector2 size,string path){var layers=new Dictionary<GameObject,int>();foreach(var t in panel.GetComponentsInChildren<Transform>(true)){layers[t.gameObject]=t.gameObject.layer;t.gameObject.layer=29;}var go=new GameObject("Panel review camera",typeof(Camera));var camera=go.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<29;camera.orthographic=true;camera.aspect=1000f/1200;camera.orthographicSize=Mathf.Max(size.y*panel.lossyScale.y/2,size.x*panel.lossyScale.x/(2*camera.aspect))*1.06f;camera.transform.SetPositionAndRotation(panel.position-panel.forward*2,panel.rotation);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.14f,.16f);camera.nearClipPlane=.01f;camera.farClipPlane=10;var target=new RenderTexture(1000,1200,24);target.Create();var pixels=new Texture2D(1000,1200,TextureFormat.RGB24,false);var old=RenderTexture.active;
            try{camera.targetTexture=target;Canvas.ForceUpdateCanvases();camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,1000,1200),0,0);pixels.Apply();File.WriteAllBytes(path,pixels.EncodeToPNG());}
            finally{RenderTexture.active=old;camera.targetTexture=null;target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(pixels);Object.DestroyImmediate(go);foreach(var pair in layers)if(pair.Key!=null)pair.Key.layer=pair.Value;}
        }
    }
}
#endif
