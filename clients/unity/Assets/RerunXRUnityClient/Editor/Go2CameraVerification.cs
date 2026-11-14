#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using RerunXR.Presentation;
namespace RerunXR.Editor
{
    /// <summary>Exercises the production copy and OpenXR ABI against a native CPU-only shim, without an emulator.</summary>
    public static class Go2CameraVerification
    {
#if UNITY_EDITOR_OSX
        [DllImport("/usr/lib/libSystem.B.dylib")]static extern IntPtr dlopen(string path,int flags);
        [DllImport("/usr/lib/libSystem.B.dylib")]static extern IntPtr dlsym(IntPtr library,string name);
        [DllImport("/usr/lib/libSystem.B.dylib")]static extern int dlclose(IntPtr library);
#else
        [DllImport("libdl.so.2")]static extern IntPtr dlopen(string path,int flags);
        [DllImport("libdl.so.2")]static extern IntPtr dlsym(IntPtr library,string name);
        [DllImport("libdl.so.2")]static extern int dlclose(IntPtr library);
#endif
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int GetProc(ulong instance,[MarshalAs(UnmanagedType.LPStr)]string name,out IntPtr pointer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int WaitFrame(ulong session,IntPtr info,IntPtr state);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate long TimeRead();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate void FlagsWrite(ulong flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int CountRead();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int CallProc(IntPtr proc,[MarshalAs(UnmanagedType.LPStr)]string name,out IntPtr pointer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int CallWait(IntPtr proc,IntPtr state);
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        static object Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(target,args);
        public static void Run()
        {
            try{CopyOracle();SamplingOracle();ExposureFenceOracle();UploadPacingOracle();var path=Environment.GetEnvironmentVariable("RERUN_XR_CAMERA_SHIM");Need(!string.IsNullOrEmpty(path),"Set RERUN_XR_CAMERA_SHIM to the compiled tests/native/go2_camera_shim.c library");SpaceOracle(path);Debug.Log("GO2_CAMERA_VERIFICATION passed: independent head tracking poll, raw extrinsic handedness, exposure transition fences, suppressed native acquisition, poisoned buffers, padded stride, timestamp ABI, tracking loss and cleanup");EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void CopyOracle()
        {
            var memory=Marshal.AllocHGlobal(48);
            try
            {
                var bytes=new byte[48];bytes[0]=255;bytes[8+1]=255;bytes[24+2]=255;bytes[24+8]=255;bytes[24+8+1]=255;bytes[24+8+2]=255;
                Marshal.Copy(bytes,0,memory,bytes.Length);byte[] scratch=null;
                var copy=Go2CameraCapture.CopyGray(memory,2,2,24,8,4,48,ref scratch);
                // Native image release may immediately recycle/poison the original memory.
                Marshal.Copy(new byte[48],0,memory,48);
                Need(copy.Length==4&&copy[0]==77&&copy[1]==149&&copy[2]==29&&copy[3]==255,"RGBA padded stride grayscale copy survives native buffer recycling");
                bool rejected=false;try{Go2CameraCapture.CopyGray(memory,2,2,24,8,4,25,ref scratch);}catch(ArgumentException){rejected=true;}Need(rejected,"Truncated image must fail before dereference");
                Need(Go2CameraCapture.ValidIntrinsics(new[]{100f,101f,1f,1f},2,2),"valid native K");Need(!Go2CameraCapture.ValidIntrinsics(new[]{float.NaN,1f,1f,1f},2,2),"nonfinite K rejected");
            }
            finally{Marshal.FreeHGlobal(memory);}
        }
        static void SamplingOracle()
        {
            var root=new GameObject("Go2 camera sampling policy oracle");
            var capture=root.AddComponent<Go2CameraCapture>();
            var playing=typeof(Go2CameraCapture).GetField("playing",BindingFlags.Instance|BindingFlags.NonPublic);
            var cadence=typeof(Go2CameraCapture).GetField("nextCapture",BindingFlags.Instance|BindingFlags.NonPublic);
            int unavailable=0,frames=0;capture.Unavailable+=_=>unavailable++;capture.FrameReady+=_=>frames++;
            try
            {
                Need(capture.SamplingEnabled,"Standalone camera sampling defaults enabled");
                playing.SetValue(capture,true);capture.SamplingEnabled=false;
                // Invoke the real production Update. Any native acquisition in the Editor
                // would reach an unavailable platform API/error, instead of a clean no-op.
                for(int i=0;i<10;i++)Call(capture,"Update");
                Need(unavailable==0&&frames==0,"Motion suppression must skip native acquisition and grayscale conversion");
                Need(capture.IsPlaying&&(float)cadence.GetValue(capture)==0,"Suppression retains the camera session and does not queue capture cadence");
                capture.SamplingEnabled=true;Need(capture.IsPlaying,"Resuming sampling must reuse the owned session");
            }
            finally{playing.SetValue(capture,false);UnityEngine.Object.DestroyImmediate(root);}
        }
        static void ExposureFenceOracle()
        {
            const double boundary=100;
            var oldFrame=new Go2CameraFrame{CaptureId=1,CameraGeneration=999,CalibrationGeneration=999,TrackingGeneration=999,CapturedAt=99.95};
            Need(!Go2CameraClient.ExposureIsCurrent(oldFrame.CapturedAt,boundary,100.2),"A pre-transition exposure cannot become fresh by attaching new generation labels");
            Need(!Go2CameraClient.ExposureIsCurrent(boundary,boundary,100.2),"Exposure exactly at transition is retired");
            // The host's four-observation gate receives only strictly post-boundary
            // exposures; no former capture can contribute to that qualifying window.
            int admitted=0;
            foreach(double exposure in new[]{99.95,100.0,100.01,100.21,100.41,100.61})
                if(Go2CameraClient.ExposureIsCurrent(exposure,boundary,Math.Max(100.2,exposure+.1)))admitted++;
            Need(admitted==4,"Only the four new exposures may enter post-transition qualification");
            Need(!Go2CameraClient.ExposureIsCurrent(100.61,boundary,101.2),"Delayed post-transition exposure still expires");
            Need(!Go2CameraClient.ExposureIsCurrent(double.NaN,boundary,100.2),"Nonfinite exposure cannot establish a sighting");
            // A 100ms-old exposure starts processing at Unity100s, then copying
            // blocks600ms. Its original99.9s exposure must expire at delivery;
            // resampling the Unity clock after copying would incorrectly mint100.5s.
            double capturedExposureTime=Go2CameraCapture.ExposureTimeFromPairedClocks(100,1000000000L,900000000L);
            Need(Math.Abs(capturedExposureTime-99.9)<1e-9,"Paired clock conversion retains actual exposure time");
            Need(!Go2CameraClient.ExposureIsCurrent(capturedExposureTime,99,100.6),"Pose lookup/copy latency counts toward the500ms observation TTL");
            Need(Go2CameraClient.ExposureIsCurrent(capturedExposureTime,99,100.2),"The same exposure remains usable before its real deadline");
        }
        static void UploadPacingOracle()
        {
            var pacer=new Go2CameraUploadPacer();
            Need(pacer.TryBegin(0),"First camera capture admitted");
            Need(!pacer.CanSubmit(.2),"Even a fresh next capture waits for the prior response");
            // Delayed first uplink reaches the host at160ms; a naive200ms capture
            // period would deliver the next packet only40ms later and trip its180ms guard.
            pacer.ObserveReply(.18);Need(!pacer.CanSubmit(.2),"Capture cadence cannot bypass acknowledgement pacing");
            Need(pacer.CanSubmit(.38)&&.38-.16>=.18,"Next possible host arrival respects the180ms guard despite delayed writes");
            pacer.Reset();double send=1;var arrivals=new double[4];
            for(int i=0;i<4;i++)
            {
                Need(pacer.TryBegin(send),"Stationary camera admission "+i);arrivals[i]=send+.02;
                double acknowledged=send+.111; //Measured Unity111ms round trip, plus15ms owner-frame cadence below.
                pacer.ObserveReply(acknowledged);Need(!pacer.CanSubmit(acknowledged+.184),"No burst before the185ms acknowledgement cooldown");
                send=acknowledged+Go2CameraUploadPacer.ReplyCooldownSeconds+.015;
            }
            Need(arrivals[3]-arrivals[0]>=.59&&arrivals[3]-arrivals[0]<1,"Four actual sightings remain feasible in the native590ms–1s stability window");
            pacer.Reset();Need(pacer.TryBegin(0),"Fast local detector capture");pacer.ObserveReply(.001);
            Need(!pacer.CanSubmit(.199)&&pacer.CanSubmit(.2),"A near-instant reply still cannot exceed the5Hz capture bound");
        }
        static void ExtrinsicsOracle(IntPtr library)
        {
            var raw=Marshal.GetDelegateForFunctionPointer<Go2CameraCapture.RawCameraExtrinsicsReader>(dlsym(library,"go2_shim_raw_camera_extrinsic"));
            var converted=Marshal.GetDelegateForFunctionPointer<Go2CameraCapture.RawCameraExtrinsicsReader>(dlsym(library,"go2_shim_unity_camera_extrinsic"));
            var pose=Go2CameraCapture.ReadRawOpticalPose(1,raw);
            // Independent exact rotation: q=(1,2,3,4)/sqrt(30), then optical Rx(pi).
            // No production reflection/conversion helper is used to calculate this oracle.
            float[] expected={2f/15,2f/3,-11f/15,.031f,14f/15,-1f/3,-2f/15,-.022f,-1f/3,-2f/3,-2f/3,-.047f,0,0,0,1};
            for(int row=0;row<4;row++)for(int col=0;col<4;col++)Need(Mathf.Abs(pose[row,col]-expected[row*4+col])<.000002f,"Raw PICO extrinsic ABI/handedness at "+row+","+col);
            // This reproduces the formerly wrong managed-wrapper input. The independent
            // oracle must distinguish it, including the nonzero Z translation.
            var wrong=Go2CameraCapture.ReadRawOpticalPose(1,converted);
            Need(Mathf.Abs(wrong.m23-expected[11])>.09f&&Mathf.Abs(wrong.m02-expected[2])>.1f,"Oracle catches applying the SDK Unity reflection before raw OpenXR composition");
            var point=pose.MultiplyPoint3x4(new Vector3(.2f,-.3f,1.4f));
            Need(Vector3.Distance(point,new Vector3(-1.169f,.078f,-.847f))<.000003f,"Independent nonzero optical point projection preserves one basis conversion");
        }
        static void SpaceOracle(string path)
        {
            var library=dlopen(path,2);Need(library!=IntPtr.Zero,"Load native OpenXR camera shim");
            var feature=ScriptableObject.CreateInstance<CameraCaptureFeature>();
            try
            {
                ExtrinsicsOracle(library);
                var raw=dlsym(library,"go2_shim_get_proc");Need(raw!=IntPtr.Zero,"Native shim export");
                Need((bool)Call(feature,"BindFunctions",raw,1ul),"Resolve actual native ABI functions");
                Call(feature,"OnSessionCreate",10ul);Call(feature,"OnAppSpaceChange",99ul);
                const long timestamp=987654123456789L;
                Need(feature.TryLocateView(timestamp,out var pose,out var generation),"Tracked exposure pose");
                var read=Marshal.GetDelegateForFunctionPointer<TimeRead>(dlsym(library,"go2_shim_located_time"));
                Need(read()==timestamp,"Full64-bit nanosecond capture time arrives unchanged");Need(pose.GetColumn(3)==new Vector4(1,2,3,1),"Native quaternion/position layout and RH preservation");
                var flags=Marshal.GetDelegateForFunctionPointer<FlagsWrite>(dlsym(library,"go2_shim_set_flags"));flags(3);
                Need(!feature.TryLocateView(timestamp,out _,out var retired)&&retired!=generation,"Untracked pose retires generation");
                Need(!feature.TryLocateView(timestamp,out _,out var stillRetired)&&stillRetired==retired,"Persistent loss increments once");flags(15);
                Need(feature.TryLocateView(timestamp,out _,out var resumed)&&resumed==retired,"Recovered tracking cannot restore former generation");
                // Install exactly the production xrWaitFrame interceptor, then invoke it through native delegate ABI.
                var hooked=(IntPtr)Call(feature,"HookGetInstanceProcAddr",raw);var get=Marshal.GetDelegateForFunctionPointer<CallProc>(dlsym(library,"go2_shim_call_get_proc"));
                Need(get(hooked,"xrWaitFrame",out var waitPointer)>=0,"Resolve wrapped xrWaitFrame");
                var wait=Marshal.GetDelegateForFunctionPointer<CallWait>(dlsym(library,"go2_shim_call_wait_frame"));var state=Marshal.AllocHGlobal(64);
                try{for(int i=0;i<64;i++)Marshal.WriteByte(state,i,0);Need(wait(waitPointer,state)>=0,"Native frame wait");Need(feature.TryCurrentTime(out var now)&&now>=987654321098765L&&now<987654821098765L,"Predicted display XrTime retained in native ns domain");}finally{Marshal.FreeHGlobal(state);}
                Need(Go2CameraClient.ProbeHeadTracking(feature,out var polledGeneration),"Head tracking poll works independently of image capture/permission");
                Need(read()==987654321098765L,"Validity poll uses canonical cached xrWaitFrame time without future extrapolation");
                ulong lostGeneration=0;
                foreach(ulong incomplete in new ulong[]{0,1,2,3,7,11,13,14})
                {
                    flags(incomplete);Need(!Go2CameraClient.ProbeHeadTracking(feature,out var lost),"Incomplete tracked/valid flags cannot permit navigation: "+incomplete);
                    if(lostGeneration==0){lostGeneration=lost;Need(lost!=polledGeneration,"Independent head loss retires camera captures even while sampling is off");}
                    else Need(lost==lostGeneration,"Persistent head tracking loss retires once");
                }
                flags(15);Need(Go2CameraClient.ProbeHeadTracking(feature,out var restored)&&restored==lostGeneration,"Head tracking can recover without restoring pre-loss captures");
                Call(feature,"OnSessionDestroy",10ul);var count=Marshal.GetDelegateForFunctionPointer<CountRead>(dlsym(library,"go2_shim_destroyed"));Need(count()==1&&!feature.Available,"Owned VIEW destroyed exactly once");
            }
            finally{UnityEngine.Object.DestroyImmediate(feature);dlclose(library);}
        }
    }
}
#endif
