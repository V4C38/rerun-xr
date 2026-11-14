using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.XR.OpenXR.Features;
namespace RerunXR.Presentation
{
#if UNITY_EDITOR
    [UnityEditor.XR.OpenXR.Features.OpenXRFeature(UiName="Rerun XR Camera Capture",Desc="Calibrated camera capture with exposure-time OpenXR tracking.",Company="Rerun XR",Version="1.1.0",BuildTargetGroups=new[]{UnityEditor.BuildTargetGroup.Android},OpenxrExtensionStrings="XR_PICO_camera_image XR_EXT_future",FeatureId="com.rerunxr.camera")]
#endif
    public sealed class CameraCaptureFeature:OpenXRFeature
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetProc(ulong instance,[MarshalAs(UnmanagedType.LPStr)]string name,out IntPtr pointer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int WaitFrame(ulong session,IntPtr info,IntPtr state);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateSpace(ulong session,ref SpaceCreate info,out ulong space);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int LocateSpace(ulong space,ulong basis,long time,ref Location location);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DestroySpace(ulong space);
        [StructLayout(LayoutKind.Sequential)] struct XrQuaternion {public float x,y,z,w;}
        [StructLayout(LayoutKind.Sequential)] struct XrVector {public float x,y,z;}
        [StructLayout(LayoutKind.Sequential)] struct XrPose {public XrQuaternion orientation;public XrVector position;}
        [StructLayout(LayoutKind.Sequential)] struct SpaceCreate {public int type;public IntPtr next;public int referenceSpaceType;public XrPose pose;}
        [StructLayout(LayoutKind.Sequential)] struct Location {public int type;public IntPtr next;public ulong flags;public XrPose pose;}
        [StructLayout(LayoutKind.Sequential)] struct FrameState {public int type;public IntPtr next;public long displayTime,period;public uint shouldRender;}
        static readonly GetProc interceptProc=InterceptProc;
        static readonly WaitFrame interceptWait=InterceptWait;
        static GetProc originalProc;static WaitFrame originalWait;
        static long frameTime,frameTick;
        CreateSpace create;LocateSpace locate;DestroySpace destroy;
        ulong viewSpace,appSpace,referenceGeneration;bool trackingLive;
        public ulong TrackingGeneration=>referenceGeneration;
        public bool Available=>viewSpace!=0&&appSpace!=0&&locate!=null;
        protected override IntPtr HookGetInstanceProcAddr(IntPtr pointer)
        {originalProc=Marshal.GetDelegateForFunctionPointer<GetProc>(pointer);return Marshal.GetFunctionPointerForDelegate(interceptProc);}
        [AOT.MonoPInvokeCallback(typeof(GetProc))]
        static int InterceptProc(ulong instance,string name,out IntPtr pointer)
        {
            int result=originalProc(instance,name,out pointer);
            if(result>=0&&pointer!=IntPtr.Zero&&name=="xrWaitFrame")
            {originalWait=Marshal.GetDelegateForFunctionPointer<WaitFrame>(pointer);pointer=Marshal.GetFunctionPointerForDelegate(interceptWait);}
            return result;
        }
        [AOT.MonoPInvokeCallback(typeof(WaitFrame))]
        static int InterceptWait(ulong session,IntPtr info,IntPtr state)
        {
            int result=originalWait(session,info,state);
            if(result>=0&&state!=IntPtr.Zero)
            {var frame=Marshal.PtrToStructure<FrameState>(state);Interlocked.Exchange(ref frameTime,frame.displayTime);Interlocked.Exchange(ref frameTick,Stopwatch.GetTimestamp());}
            return result;
        }
        T Resolve<T>(IntPtr proc,ulong instance,string name) where T:Delegate
        {var get=Marshal.GetDelegateForFunctionPointer<GetProc>(proc);return get(instance,name,out var pointer)>=0&&pointer!=IntPtr.Zero?Marshal.GetDelegateForFunctionPointer<T>(pointer):null;}
        protected override bool OnInstanceCreate(ulong instance)
        {return BindFunctions(xrGetInstanceProcAddr,instance);}
        bool BindFunctions(IntPtr proc,ulong instance)
        {create=Resolve<CreateSpace>(proc,instance,"xrCreateReferenceSpace");locate=Resolve<LocateSpace>(proc,instance,"xrLocateSpace");destroy=Resolve<DestroySpace>(proc,instance,"xrDestroySpace");return create!=null&&locate!=null&&destroy!=null;}
        protected override void OnSessionCreate(ulong session)
        {var info=new SpaceCreate{type=37,referenceSpaceType=1,pose=new XrPose{orientation=new XrQuaternion{w=1}}};if(create!=null&&create(session,ref info,out var space)>=0)viewSpace=space;referenceGeneration++;}
        protected override void OnAppSpaceChange(ulong space){appSpace=space;referenceGeneration++;}
        protected override void OnSessionDestroy(ulong session)
        {if(viewSpace!=0&&destroy!=null)destroy(viewSpace);viewSpace=appSpace=0;trackingLive=false;referenceGeneration++;Interlocked.Exchange(ref frameTime,0);}
        protected override void OnInstanceDestroy(ulong instance){create=null;locate=null;destroy=null;}
        /// <summary>OpenXR XrTime domain, never PICO's millisecond sensor API.</summary>
        public bool TryCurrentTime(out long now)
        {
            long time=Interlocked.Read(ref frameTime),tick=Interlocked.Read(ref frameTick);
            double elapsed=(Stopwatch.GetTimestamp()-tick)/(double)Stopwatch.Frequency;
            now=time+(long)(elapsed*1e9);
            return time>0&&elapsed>=0&&elapsed<.5;
        }
        /// <summary>Cheap tracking validity, independent of image acquisition and camera permission.</summary>
        public bool TryPollTracking(out ulong generation)
        {
            generation=referenceGeneration;
            long time=Interlocked.Read(ref frameTime),tick=Interlocked.Read(ref frameTick);
            double elapsed=(Stopwatch.GetTimestamp()-tick)/(double)Stopwatch.Frequency;
            // Use the runtime's canonical most recent predicted display time for validity;
            // extrapolation is only useful for capture-age accounting, not a pose query.
            if(time<=0||elapsed<0||elapsed>=.5){InvalidateTracking();generation=referenceGeneration;return false;}
            return TryLocateView(time,out _,out generation);
        }
        /// <summary>Raw RH OpenXR VIEW pose in the exact Unity application space at exposure.</summary>
        public bool TryLocateView(long captureTime,out Matrix4x4 appFromView,out ulong generation)
        {
            appFromView=Matrix4x4.identity;generation=referenceGeneration;
            if(!Available||captureTime<=0){InvalidateTracking();generation=referenceGeneration;return false;}
            var value=new Location{type=42};
            if(locate(viewSpace,appSpace,captureTime,ref value)<0||!ValidTracking(value.flags)){InvalidateTracking();generation=referenceGeneration;return false;}
            var q=value.pose.orientation;var p=value.pose.position;
            var rotation=new Quaternion(q.x,q.y,q.z,q.w);
            if(!Finite(p.x)||!Finite(p.y)||!Finite(p.z)||!Finite(q.x)||!Finite(q.y)||!Finite(q.z)||!Finite(q.w)||Mathf.Abs(Quaternion.Dot(rotation,rotation)-1)>.01f){InvalidateTracking();generation=referenceGeneration;return false;}
            trackingLive=true;appFromView=Matrix4x4.TRS(new Vector3(p.x,p.y,p.z),rotation,Vector3.one);return true;
        }
        public void InvalidateTracking(){if(trackingLive){trackingLive=false;referenceGeneration++;}}
        public static bool ValidTracking(ulong flags)=>(flags&15)==15;
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
    }
}
