#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
namespace RerunXR.Presentation
{
    /// <summary>Reference-counted URP camera input override. A depth prepass/copy
    /// is requested only while a completed visible volume can actually draw.
    /// Restore the previous override when the last volume lease is released.</summary>
    public static class VolumeDepthRequirement
    {
        sealed class Lease
        {
            public UniversalAdditionalCameraData Data=null!;
            public CameraOverrideOption Previous;
            public readonly HashSet<object> Owners=new();
        }
        static readonly Dictionary<Camera,Lease> cameras=new();
        static readonly List<Camera> removeWork=new();
        public static int CameraCount=>cameras.Count;
        public static void Set(object owner,Camera camera,bool visible)
        {
            ReleaseOther(owner,visible?camera:null);
            if(!visible||camera==null)return;
            if(!cameras.TryGetValue(camera,out var lease))
            {
                var data=camera.GetUniversalAdditionalCameraData();
                lease=new Lease{Data=data,Previous=data.requiresDepthOption};cameras.Add(camera,lease);
            }
            lease.Owners.Add(owner);lease.Data.requiresDepthOption=CameraOverrideOption.On;
        }
        public static void Release(object owner)=>ReleaseOther(owner,null);
        static void ReleaseOther(object owner,Camera? keep)
        {
            removeWork.Clear();
            foreach(var pair in cameras)
            {
                if(object.ReferenceEquals(pair.Key,keep))continue;
                pair.Value.Owners.Remove(owner);
                if(pair.Value.Owners.Count==0)
                {
                    if(pair.Value.Data!=null)pair.Value.Data.requiresDepthOption=pair.Value.Previous;
                    removeWork.Add(pair.Key);
                }
            }
            foreach(var camera in removeWork)cameras.Remove(camera);removeWork.Clear();
        }
    }
}
