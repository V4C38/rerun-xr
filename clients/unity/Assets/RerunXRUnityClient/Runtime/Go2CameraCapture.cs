using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using ByteDance.PICO.XR;
namespace RerunXR.Presentation
{
    public sealed class Go2CameraFrame
    {
        public ulong CaptureId,CameraGeneration,CalibrationGeneration,TrackingGeneration;
        public long CaptureTimeNs;
        public double CapturedAt;
        public int Width,Height;
        public float[] Intrinsics;
        public Matrix4x4 RoomFromOptical;
        public byte[] Gray;
    }
    /// <summary>Owns calibrated PICO frames, and copies CPU bytes before releasing the native image.</summary>
    public sealed class Go2CameraCapture:MonoBehaviour
    {
        const XrCameraIdPICO CameraId=XrCameraIdPICO.XR_CAMERA_ID_RGB_LEFT_PICO;
        static long nextOwner;
        CancellationTokenSource cancellation;
        ulong owner,generation,captureId;
        bool playing,opening,permissionPending,paused;bool focused=true;
        long lastCapture;
        float nextCapture;
        int width,height;
        float[] intrinsics;
        Matrix4x4 viewFromOptical;
        CameraCaptureFeature feature;
        byte[] row;
        public event Action<Go2CameraFrame> FrameReady;
        public event Action<string> Unavailable;
        public bool IsPlaying=>playing;
        /// <summary>Suppress acquisition and CPU copies while retaining the owned camera session.</summary>
        public bool SamplingEnabled{get;set;}=true;
        public ulong TrackingGeneration=>feature!=null?feature.TrackingGeneration:0;
        public void Begin()
        {
            if(this==null||!isActiveAndEnabled||!gameObject.activeInHierarchy||paused||!focused||playing||opening||permissionPending)return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera))
            {
                permissionPending=true;var permissionGeneration=generation;
                var callbacks=new UnityEngine.Android.PermissionCallbacks();
                callbacks.PermissionGranted+=_=>{if(this==null||permissionGeneration!=generation)return;permissionPending=false;if(isActiveAndEnabled&&gameObject.activeInHierarchy&&!paused&&focused)Begin();};
                Action<string> denied=_=>{if(this==null||permissionGeneration!=generation)return;permissionPending=false;Unavailable?.Invoke("Allow camera access to find Go2.");};
                callbacks.PermissionDenied+=denied;callbacks.PermissionDeniedAndDontAskAgain+=denied;
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera,callbacks);return;
            }
            Open();
#else
            Unavailable?.Invoke("Go2 camera requires PICO Space Pro; use calibrated fixtures in software verification.");
#endif
        }
        async void Open()
        {
            opening=true;ulong version=++generation;
            ulong token=(ulong)Interlocked.Increment(ref nextOwner);owner=token;
            cancellation=new CancellationTokenSource();var cancel=cancellation;bool configured=false;
            try
            {
                feature=OpenXRSettings.Instance!=null?OpenXRSettings.Instance.GetFeature<CameraCaptureFeature>():null;
                if(feature==null||!feature.enabled||!feature.Available)throw new InvalidOperationException("Exposure-time camera tracking is unavailable.");
                Check(PXR_CameraImage.GetAvailableCameras(out var cameras),"enumerate cameras");
                if(cameras==null||!cameras.Contains(CameraId))throw new InvalidOperationException("Left headset RGB camera is unavailable.");
                Check(PXR_CameraImage.GetCameraImageResolutionCapability(CameraId,out var sizes),"camera resolutions");
                var supported=sizes?.Where(size=>size.width>0&&size.height>0&&size.width<=2048&&size.height<=2048&&(long)size.width*size.height<=4*1024*1024)
                    .OrderBy(size=>Math.Abs(Math.Max(size.width,size.height)-1280)).ThenByDescending(size=>Math.Max(size.width,size.height)).ToArray();
                if(supported==null||supported.Length==0)throw new InvalidOperationException("No bounded native camera resolution is available.");
                width=supported[0].width;height=supported[0].height;
                Check(PXR_CameraImage.GetCameraImageFpsCapability(CameraId,out var rates),"camera FPS");
                var fps=rates!=null&&rates.Contains(XrCameraImageFpsPICO.XR_CAMERA_IMAGE_FPS_30_PICO)?XrCameraImageFpsPICO.XR_CAMERA_IMAGE_FPS_30_PICO:XrCameraImageFpsPICO.XR_CAMERA_IMAGE_FPS_60_PICO;
                if(rates==null||!rates.Contains(fps))throw new InvalidOperationException("No supported camera FPS.");
                Check(PXR_CameraImage.GetCameraImageFormatCapability(CameraId,out var formats),"camera formats");
                Check(PXR_CameraImage.GetCameraDataTransferTypeCapability(CameraId,out var transfers),"camera transfer");
                Check(PXR_CameraImage.GetCameraCameraModelCapability(CameraId,out var models),"camera model");
                if(formats==null||!formats.Contains(XrCameraImageFormatPICO.XR_CAMERA_IMAGE_FORMAT_RGBA_8888_PICO)||transfers==null||!transfers.Contains(XrCameraDataTransferTypePICO.XR_CAMERA_DATA_TRANSFER_TYPE_RAW_BUFFER_PICO)||models==null||!models.Contains(XrCameraModelPICO.XR_CAMERA_MODEL_PINHOLE_PICO))throw new InvalidOperationException("Calibrated pinhole RGBA camera mode is unavailable.");
                Check(await PXR_CameraImage.CreateCameraDeviceAsync(CameraId,token,cancel.Token),"open camera");
                if(version!=generation)return;
                Check(await PXR_CameraImage.CreateCameraCaptureSessionAsync(CameraId,token,width,height,fps,
                    XrCameraImageFormatPICO.XR_CAMERA_IMAGE_FORMAT_RGBA_8888_PICO,XrCameraDataTransferTypePICO.XR_CAMERA_DATA_TRANSFER_TYPE_RAW_BUFFER_PICO,XrCameraModelPICO.XR_CAMERA_MODEL_PINHOLE_PICO,cancel.Token),"configure camera");
                if(version!=generation)return;
                // Match CameraPack StartPreview: begin the configured stream before reading its calibration.
                Check(PXR_CameraImage.BeginCameraCapture(CameraId),"start camera capture");playing=true;
                Check(PXR_CameraImage.GetCameraIntrinsics(CameraId,out var k),"camera intrinsics");
                intrinsics=new[]{k.focalLength.X,k.focalLength.Y,k.principalPoint.X,k.principalPoint.Y};
                if(!ValidIntrinsics(intrinsics,width,height))throw new InvalidOperationException("Camera calibration is invalid.");
                // The public PXR_CameraImage.GetCameraExtrinsics wrapper ALREADY reflects into Unity.
                // Use the SDK's public raw plugin entry, keeping this chain entirely right-handed.
                viewFromOptical=ReadRawOpticalPose((int)CameraId,PXR_CameraImagePlugin.UPxr_GetCameraExtrinsic);
                lastCapture=0;nextCapture=0;configured=true;
            }
            catch(Exception error){if(version==generation)Unavailable?.Invoke(error.Message);}
            finally
            {
                if(version==generation)opening=false;
                if(!configured||version!=generation)Release(token);
            }
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate PxrResult RawCameraExtrinsicsReader(int cameraId,out XrCameraExtrinsics extrinsics);
        /// <summary>Read raw RH head-from-camera extrinsics. The higher SDK wrapper is already Unity-reflected.</summary>
        public static Matrix4x4 ReadRawOpticalPose(int cameraId,RawCameraExtrinsicsReader read)
        {
            Check(read(cameraId,out var extrinsics),"raw camera extrinsics");
            var p=extrinsics.pose.Position;var q=extrinsics.pose.Orientation;var rotation=new Quaternion(q.X,q.Y,q.Z,q.W);
            if(!Finite(p.X)||!Finite(p.Y)||!Finite(p.Z)||!Finite(q.X)||!Finite(q.Y)||!Finite(q.Z)||!Finite(q.W)||Mathf.Abs(Quaternion.Dot(rotation,rotation)-1)>.01f)throw new InvalidOperationException("Camera extrinsics are invalid.");
            // Raw RH OpenXR camera -> OpenCV optical right/down/forward, exactly once.
            return Matrix4x4.TRS(new Vector3(p.X,p.Y,p.Z),rotation,Vector3.one)*Matrix4x4.Rotate(Quaternion.Euler(180,0,0));
        }
        static void Check(PxrResult result,string operation){if(result!=PxrResult.SUCCESS)throw new InvalidOperationException("Could not "+operation+" ("+result+").");}
        public void End()
        {
            generation++;opening=permissionPending=false;cancellation?.Cancel();cancellation?.Dispose();cancellation=null;
            if(owner!=0){Release(owner);owner=0;}lastCapture=0;
        }
        void Release(ulong token)
        {
            if(token==owner&&playing){PXR_CameraImage.EndCameraCapture(CameraId);playing=false;}
            // Owner-token destruction cannot close a QR scanner or a successor camera.
            PXR_CameraImage.DestroyCameraCaptureSession(CameraId,token);
            PXR_CameraImage.DestroyCameraDevice(CameraId,token);
        }
        void Update()
        {
            if(!playing||!SamplingEnabled||Time.unscaledTime<nextCapture)return;nextCapture=Time.unscaledTime+.2f;
            ulong imageId=0;
            try
            {
                var result=PXR_CameraImage.AcquireCameraImage(CameraId,lastCapture,out imageId,out var timestamp);
                // Positive OpenXR success codes include CAMERA_IMAGE_NO_UPDATE; no image means no new sighting.
                if((int)result<0)Check(result,"acquire camera frame");
                if(imageId==0||timestamp<=lastCapture)return;
                lastCapture=timestamp;
                Check(PXR_CameraImage.GetCameraImageData(CameraId,imageId,out var image),"read camera frame");
                if(image.width!=width||image.height!=height)throw new InvalidOperationException("Camera dimensions changed without new calibration.");
                // Pair clocks BEFORE pose lookup and CPU copying. Sampling Unity time
                // after those operations would falsely make a delayed exposure fresh.
                double monotonicSample=Time.realtimeSinceStartupAsDouble;
                if(!feature.TryCurrentTime(out var now)||now-timestamp>500000000L||timestamp-now>50000000L)
                {feature.InvalidateTracking();Unavailable?.Invoke("Fresh exposure-time tracking is unavailable.");return;}
                double capturedAt=ExposureTimeFromPairedClocks(monotonicSample,now,timestamp);
                if(!feature.TryLocateView(timestamp,out var roomFromView,out var tracking))
                {feature.InvalidateTracking();Unavailable?.Invoke("Fresh exposure-time tracking is unavailable.");return;}
                var gray=CopyGray(image.buffer,(int)image.width,(int)image.height,image.stride,image.pixelStride,image.bytesPerPixel,image.bufferSize,ref row);
                // Delivery after release is mandatory: subscribers may await network IO or change lifecycle.
                var frame=new Go2CameraFrame{CaptureId=++captureId,CameraGeneration=generation,CalibrationGeneration=generation,
                    TrackingGeneration=tracking,CaptureTimeNs=timestamp,CapturedAt=capturedAt,
                    Width=width,Height=height,Intrinsics=(float[])intrinsics.Clone(),RoomFromOptical=roomFromView*viewFromOptical,Gray=gray};
                PXR_CameraImage.ReleaseCameraImage(CameraId,imageId);imageId=0;
                FrameReady?.Invoke(frame);
            }
            catch(Exception error){Unavailable?.Invoke(error.Message);End();}
            finally{if(imageId!=0)PXR_CameraImage.ReleaseCameraImage(CameraId,imageId);}
        }
        /// <summary>Translate exposure XrTime using the Unity clock sampled just before the paired XrTime read.</summary>
        public static double ExposureTimeFromPairedClocks(double monotonicSample,long xrNow,long exposureXrTime)
        {
            if(double.IsNaN(monotonicSample)||double.IsInfinity(monotonicSample)||xrNow<=0||exposureXrTime<=0)throw new ArgumentException("Invalid paired exposure clock sample");
            return monotonicSample-Math.Max(0,(xrNow-exposureXrTime)*1e-9);
        }
        public static byte[] CopyGray(IntPtr buffer,int width,int height,uint stride,uint pixelStride,uint bytesPerPixel,uint bufferSize,ref byte[] scratch)
        {
            if(width<1||height<1||width>2048||height>2048||(long)width*height>4*1024*1024||buffer==IntPtr.Zero||bytesPerPixel!=4||pixelStride<4||pixelStride>64||stride>32*1024*1024)throw new ArgumentException("Invalid native camera buffer.");
            long rowBytes=(long)(width-1)*pixelStride+bytesPerPixel;
            long required=(long)(height-1)*stride+rowBytes;
            if(stride<rowBytes||required>bufferSize||required>32*1024*1024)throw new ArgumentException("Native camera buffer is truncated.");
            if(scratch==null||scratch.Length<(int)rowBytes)scratch=new byte[(int)rowBytes];
            var gray=new byte[checked(width*height)];
            for(int y=0;y<height;y++)
            {
                Marshal.Copy(IntPtr.Add(buffer,checked((int)(y*stride))),scratch,0,(int)rowBytes);
                for(int x=0;x<width;x++){int i=checked((int)(x*pixelStride));gray[y*width+x]=(byte)((77*scratch[i]+150*scratch[i+1]+29*scratch[i+2]+128)>>8);}
            }
            return gray;
        }
        public static bool ValidIntrinsics(float[] k,int width,int height)=>k!=null&&k.Length==4&&k.All(Finite)&&k[0]>0&&k[1]>0&&k[2]>=0&&k[2]<width&&k[3]>=0&&k[3]<height;
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        void OnApplicationPause(bool pause){paused=pause;if(pause)End();}
        void OnApplicationFocus(bool focus){focused=focus;if(!focus)End();}
        void OnDisable()=>End();
        void OnDestroy()=>End();
    }
}
