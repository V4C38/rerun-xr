using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>At most two globally scheduled bakes can outlive their picking owner.
    /// Keep their meshes/private scenes alive until workers finish, even after cancellation.</summary>
    public sealed class MeshBakeRetirement:MonoBehaviour
    {
        static readonly List<MeshPickCache> owners=new List<MeshPickCache>(2);
        static MeshBakeRetirement runner;static bool quitting;
        internal static void Register(MeshPickCache owner)
        {
            if(quitting){owner.CompletePendingForVerification();return;}
            if(!owners.Contains(owner))owners.Add(owner);
            if(runner!=null)return;
            var go=new GameObject("Rerun XR pending collider retirement"){hideFlags=HideFlags.HideInHierarchy};
            DontDestroyOnLoad(go);runner=go.AddComponent<MeshBakeRetirement>();
        }
        void LateUpdate(){for(int i=owners.Count-1;i>=0;i--){owners[i].Poll();if(!owners[i].NeedsRetirement)owners.RemoveAt(i);}}
        void OnApplicationQuit(){quitting=true;CompleteRetired();}
        void OnDestroy(){CompleteRetired();if(runner==this)runner=null;}
        static void CompleteRetired(){foreach(var owner in owners)owner.CompletePendingForVerification();owners.Clear();}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]static void Reset(){CompleteRetired();quitting=false;runner=null;}
    }
}
