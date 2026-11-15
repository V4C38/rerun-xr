#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Run the intended production lifecycle method in edit-mode fixtures without Unity's Play Mode SendMessage dispatcher.</summary>
    internal static class EditModeLifecycle
    {
        internal static void Invoke(Component target,string name)
        {
            if(target==null)throw new ArgumentNullException(nameof(target));
            MethodInfo method=null;
            for(var type=target.GetType();type!=null&&method==null;type=type.BaseType)
                method=type.GetMethod(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly,null,Type.EmptyTypes,null);
            if(method==null)throw new MissingMethodException(target.GetType().FullName,name);
            try{method.Invoke(target,null);}
            catch(TargetInvocationException error)when(error.InnerException!=null){ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
    }
}
#endif
