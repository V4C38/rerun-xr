#if UNITY_EDITOR
using System;
using System.Reflection;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Deterministic coverage of the shared admission owner for rendered 3D actions.</summary>
    public static class ButtonActivation3DVerification
    {
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException("3D button admission: "+reason);}
        public static void Verify()
        {
            var parent=new GameObject("3D admission ancestor");var owner=new GameObject("3D canonical action");owner.transform.SetParent(parent.transform,false);
            bool shown=true;var ray=new Ray(new Vector3(12345,0,0),Vector3.forward);
            try{
                var guard=ButtonActivationGuard.Bind3D(owner,()=>shown,r=>r.origin.x==12345?.2f:float.PositiveInfinity);
                EditModeLifecycle.Invoke(guard,"OnEnable");
                var ready=typeof(ButtonActivationGuard).GetMethod("Ready",BindingFlags.Instance|BindingFlags.NonPublic);
                var blocks=typeof(ButtonActivationGuard).GetMethod("BlocksAt",BindingFlags.Static|BindingFlags.NonPublic);
                bool At(double now)=>(bool)ready.Invoke(guard,new object[]{now});
                bool Blocks(double now,float nearest=.2f)=>(bool)blocks.Invoke(null,new object[]{ray,nearest,now});
                Need(!At(10)&&Blocks(10)&&!At(10.499)&&Blocks(10.499),"new action bypassed shared half-second gate");
                Need(At(10.5)&&!Blocks(10.5),"boundary was not admitted at exactly half a second");
                shown=false;Need(!At(11)&&!Blocks(11),"hidden 3D action blocked input behind it");
                shown=true;Need(!At(12)&&Blocks(12)&&!At(12.499)&&At(12.5),"visibility reopen reused old admission");
                ButtonActivationGuard.RearmAll();Need(Blocks(13)&&!Blocks(13,.1f),"farther 3D action blocked nearer UI");
                Need(!ButtonActivationGuard.Blocks(new Ray(Vector3.zero,Vector3.forward),.2f),"non-hit custom predicate blocked unrelated ray");
                typeof(ButtonActivationGuard).GetMethod("OnApplicationFocus",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{false});Need(!At(14)&&!Blocks(14),"focus loss retained a live 3D action");
                typeof(ButtonActivationGuard).GetMethod("OnApplicationFocus",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{true});Need(!At(15)&&!At(15.499)&&At(15.5),"focus resume reused old admission");
                typeof(ButtonActivationGuard).GetMethod("OnApplicationPause",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{true});typeof(ButtonActivationGuard).GetMethod("OnApplicationFocus",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{false});typeof(ButtonActivationGuard).GetMethod("OnApplicationFocus",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{true});
                Need(!At(16),"focus gain bypassed an ongoing pause");
                typeof(ButtonActivationGuard).GetMethod("OnApplicationPause",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(guard,new object[]{false});Need(!At(17)&&At(17.5),"pause resume reused old admission");
                parent.SetActive(false);Need(!At(18)&&!Blocks(18),"inactive ancestor retained a visible 3D action");
                parent.SetActive(true);EditModeLifecycle.Invoke(guard,"OnEnable");Need(!At(19)&&At(19.5),"ancestor reopen reused old admission");
                Debug.Log("RERUN_XR_3D_BUTTON_ACTIVATION_PASS boundary=.5 visibility=reset focus=reset pause=reset ancestor=reset hidden=no-block");
            }finally{UnityEngine.Object.DestroyImmediate(parent);}
        }
    }
}
#endif
