#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual production submissions before manual camera renders; isolated captures suppress annotations only.</summary>
    public static class AssistantRenderCapture
    {
        static RenderTexture pumpTarget;
        static int Height(Camera camera)=>Mathf.Max(1,Mathf.RoundToInt(1600/Mathf.Max(.1f,camera.aspect)));
        public static void Release(){if(pumpTarget!=null){pumpTarget.Release();UnityEngine.Object.DestroyImmediate(pumpTarget);pumpTarget=null;}}
        /// <summary>Batch mode has no automatic game camera render. Complete a real frame before inspecting receipts.</summary>
        public static void Pump(WorkspacePresenter owner)
        {
            var camera=owner.view;int height=Height(camera);if(pumpTarget==null||pumpTarget.height!=height){Release();pumpTarget=new RenderTexture(1600,height,24);pumpTarget.Create();}
            var previous=camera.targetTexture;var active=RenderTexture.active;float aspect=camera.aspect;
            try{camera.targetTexture=pumpTarget;camera.aspect=aspect;Canvas.ForceUpdateCanvases();SubmitNative(owner);SubmitAssistant(owner,camera);camera.Render();}
            finally{camera.targetTexture=previous;camera.aspect=aspect;RenderTexture.active=active;}
        }
        static void SubmitNative(WorkspacePresenter owner)
        {
            owner.points.SendMessage("LateUpdate");owner.lines.SendMessage("LateUpdate");owner.meshes.SendMessage("LateUpdate");owner.instances.SendMessage("LateUpdate");owner.volumes?.RenderPass();
        }
        static void SettleAnnotations(WorkspacePresenter owner)
        {for(int i=0;i<60;i++)foreach(var annotation in owner.GetComponentsInChildren<FeatureAnnotation>())annotation.Advance(.02f);Canvas.ForceUpdateCanvases();}
        static void SubmitAssistant(WorkspacePresenter owner,Camera camera)
        {foreach(var region in owner.GetComponentsInChildren<AssistantRegionRenderer>())region.RenderPass(camera);foreach(var path in owner.GetComponentsInChildren<AssistantPathRenderer>())path.RenderPass(camera);}
        public static void Capture(WorkspacePresenter owner,string path,bool closeup=false)
        {
            var camera=owner.view;var rotation=camera.transform.rotation;float fov=camera.fieldOfView;
            try
            {
                if(closeup){camera.transform.LookAt(owner.motion.transform.position);camera.fieldOfView=45;}
                SettleAnnotations(owner);SubmitNative(owner);SubmitAssistant(owner,camera);Save(camera,path);
            }
            finally{camera.transform.rotation=rotation;camera.fieldOfView=fov;SettleAnnotations(owner);}
        }
        public static int IsolateRegions(WorkspacePresenter owner,string path)
        {
            var regions=owner.GetComponentsInChildren<AssistantRegionRenderer>();return Isolate(owner,path,regions.Select(region=>region.gameObject).ToArray(),camera=>{foreach(var region in regions)region.RenderPass(camera);});
        }
        public static int IsolatePath(WorkspacePresenter owner,string path)
        {
            var paths=owner.GetComponentsInChildren<AssistantPathRenderer>();return Isolate(owner,path,paths.Select(item=>item.gameObject).ToArray(),camera=>{foreach(var item in paths)item.RenderPass(camera);});
        }
        static int Isolate(WorkspacePresenter owner,string path,GameObject[] roots,Action<Camera> submit)
        {
            var layers=roots.Select(root=>root.layer).ToArray();var lines=roots.SelectMany(root=>root.GetComponentsInChildren<LineRenderer>()).ToArray();var lineStates=lines.Select(line=>line.enabled).ToArray();var canvases=roots.SelectMany(root=>root.GetComponentsInChildren<Canvas>()).ToArray();var canvasStates=canvases.Select(canvas=>canvas.enabled).ToArray();
            var node=new GameObject("Actual assistant mesh diagnostic camera",typeof(Camera));var camera=node.GetComponent<Camera>();camera.CopyFrom(owner.view);camera.enabled=false;camera.stereoTargetEye=StereoTargetEyeMask.None;camera.cullingMask=1<<29;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.transform.SetPositionAndRotation(owner.view.transform.position,owner.view.transform.rotation);
            try
            {
                foreach(var root in roots)root.layer=29;foreach(var line in lines)line.enabled=false;foreach(var canvas in canvases)canvas.enabled=false;submit(camera);return Save(camera,path);
            }
            finally
            {
                for(int i=0;i<roots.Length;i++)roots[i].layer=layers[i];for(int i=0;i<lines.Length;i++)lines[i].enabled=lineStates[i];for(int i=0;i<canvases.Length;i++)canvases[i].enabled=canvasStates[i];UnityEngine.Object.DestroyImmediate(node);SubmitAssistant(owner,owner.view);
            }
        }
        static int Save(Camera camera,string path)
        {
            int height=Height(camera);var target=new RenderTexture(1600,height,24);target.Create();var previous=camera.targetTexture;var active=RenderTexture.active;float aspect=camera.aspect;var pixels=new Texture2D(1600,height,TextureFormat.RGB24,false);
            try
            {
                camera.targetTexture=target;camera.aspect=aspect;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0);pixels.Apply();File.WriteAllBytes(path,pixels.EncodeToPNG());return pixels.GetPixels32().Count(pixel=>pixel.r+pixel.g+pixel.b>30);
            }
            finally{camera.targetTexture=previous;camera.aspect=aspect;RenderTexture.active=active;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);}
        }
    }
}
#endif
